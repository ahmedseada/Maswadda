using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Idrak.Text.Plugins.CSharp;
using Idrak.Text.Plugins.Python;
using Idrak.Text.Plugins.TypeScript;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Ai.Idrak.AgenticCode;

/// <summary>
/// A model on this computer does the job: Idrak's <see cref="CodingAgent"/> asks it and runs the tools it calls
/// (<see cref="CodingTools"/>), which cannot leave the safe copy. This class turns what the agent reports into steps.
/// </summary>
/// <remarks>
/// It gets no commands. Idrak's process sandbox, and Maswadda's own, start a program with the rights of the user, and a build or a
/// test runs code that the model wrote: neither keeps it inside the copy. Maswadda runs the tests itself after the turn.
/// </remarks>
public sealed class IdrakCodeWorker(string name, CodeModelLoan lend) : ICodeWorker
{
    public const string NoCommands = "Commands are not available here. Maswadda builds the project and runs its tests when you are done: finish the changes, then answer.";

    private static readonly ICodingLanguage[] Languages =
        [CSharpLanguagePlugin.Language, TypeScriptLanguagePlugin.TypeScript, TypeScriptLanguagePlugin.Angular, PythonLanguagePlugin.Language];

    private CodingTools? _tools;
    private CodingAgentRun? _earlier;
    private string? _unanswered;
    private volatile CodingAgent? _agent;
    private volatile bool _isLoading;
    private int _changes;

    public string Name { get; } = name;

    public bool EndsByUser => false;

    public bool IsLoading => _isLoading;

    public string? Unfinished { get; private set; }

    public async Task WorkAsync(string folder, string prompt, Action<CodeStep> step, Action<string> status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(status);
        int before = _changes;
        Unfinished = null;

        // A request whose turn was stopped or failed is not in the conversation: it comes along with the next one.
        prompt = _unanswered is null ? $"{prompt}\n\n{NoCommands}" : $"{_unanswered}\n\n{prompt}";
        _unanswered = prompt;
        var said = new SaidLines(Name, step, status);
        CodingAgentRun? run = null;
        _isLoading = true;
        status($"Loading {Name}…");
        try
        {
            await Task.Run(() => lend(TurnAsync, status, ct), CancellationToken.None).ConfigureAwait(false);
        }
        catch (CodeRunException ex) when (_changes > before)
        {
            Unfinished = ex.Message;
            step(CodeStep.Of(CodeStepKind.Note, ex.Message)); // what it changed is still there to look at
            return;
        }
        finally
        {
            _agent = null;
            _isLoading = false;
        }

        ct.ThrowIfCancellationRequested();
        (_earlier, _unanswered) = (run, null);
        string? why = run!.End switch
        {
            CodingAgentEnd.Answered when string.IsNullOrWhiteSpace(run.Messages[^1].Content) => $"{Name} stopped without an answer",
            CodingAgentEnd.Answered => null,
            CodingAgentEnd.Error => $"{Name} failed: {run.Note}",
            _ => $"{Name} did not finish: {(run.Note.Length > 0 ? run.Note : "its last reply was too long")}"
        };
        if (run.End == CodingAgentEnd.Error && _changes == before)
        {
            throw new CodeRunException(why!);
        }

        if (why is not null)
        {
            Unfinished = why;
            step(CodeStep.Of(CodeStepKind.Note, why));
        }

        async Task TurnAsync(IChatModel model, GenerationOptions sampling)
        {
            _tools ??= Tools(folder);
            var agent = new CodingAgent(new Replies(model, said.End), new AgentOptions { Sampling = sampling, Template = (model as ChatGenerator)?.Template })
            {
                OnDelta = said.Add,
                OnToolResult = result =>
                {
                    said.End();
                    step(StepOf(result));
                    status($"{Name} works…");
                }
            };
            _agent = agent;
            _isLoading = false;
            status($"{Name} reads the job…");
            run = await (_earlier is null ? agent.RunAsync(prompt, _tools, ct) : agent.ContinueAsync(_earlier, prompt, _tools, ct)).ConfigureAwait(false);
            said.End();
        }
    }

    public void Note(string text)
    {
        if (_agent is not { } agent)
        {
            throw new CodeRunException($"{Name} is still loading. Send the note when it works.");
        }

        agent.Steer(text);
    }

    public void Finish()
    {
        // It says itself when it is done.
    }

    public void Dispose()
    {
        // The run cancels the turn and waits for it first; the model goes back at its end.
    }

    // Everything is said here, so that no environment variable of Idrak changes what a model may do.
    private static CodingTools Tools(string folder) => new(folder, new CodingToolOptions
    {
        Languages = CodingLanguages.None, // their programs and examples are for commands; their folders are named below
        IgnoredDirectories = CodingLanguages.Merge([CodingToolOptions.LanguageFreeIgnoredDirectories, .. Languages.Select(l => l.IgnoredDirectories), .. Languages.Select(l => l.LinkedDirectories)], StringComparer.OrdinalIgnoreCase),
        LeftOut = ["run_command"],
        Commands = [],
        Network = false,
        WritePolicy = WritePolicies.Ask,
        AvailableWritePolicies = [new AskingWritePolicy((write, _) => ValueTask.FromResult(CredentialFileDetector.Detect(write.Path) is null)) { Refusal = "files for keys and passwords are not written here" }]
    }, new NoCommandSandbox());

    private CodeStep StepOf(ToolResult result)
    {
        string What(string argument) => result.Call.Arguments[argument]?.ToString() ?? string.Empty;
        bool failed = !result.Succeeded || result.Content.StartsWith("Error:", StringComparison.Ordinal);
        (CodeStepKind kind, string text) = result.Call.Name switch
        {
            "list_files" => (CodeStepKind.Read, What("path") is { Length: > 0 } path and not "." ? $"List {path}" : "List the files"),
            "read_file" => (CodeStepKind.Read, $"Read {What("path")}"),
            "search" => (CodeStepKind.Search, $"Search {What("pattern")}"),
            "edit_file" => (CodeStepKind.Edit, $"Change {What("path")}"),
            "write_file" => (CodeStepKind.Edit, $"Write {What("path")}"),
            "run_command" => (CodeStepKind.Command, $"Not run: {What("command")}"),
            string other => (CodeStepKind.Note, other)
        };
        if (kind == CodeStepKind.Edit && !failed)
        {
            _changes++;
        }

        return CodeStep.Of(kind, failed && kind != CodeStepKind.Command ? $"{text}: it did not work. {result.Error ?? result.Content}" : text);
    }

    /// <summary>Starts nothing. The command tool is left out already; this is the second lock.</summary>
    private sealed class NoCommandSandbox : ICommandSandbox
    {
        public string Name => "none";

        public string Summary => "Runs no command.";

        public string? Check(CommandLimits limits) => null;

        public ValueTask<CommandResult> RunAsync(IReadOnlyList<string> command, string directory, CommandLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new CommandResult(null, false, NoCommands, TimeSpan.Zero, true));
    }

    /// <summary>The model, and word of each new reply: the agent tells what is written, not where a reply ends.</summary>
    private sealed class Replies(IChatModel model, Action starts) : IChatModel
    {
        public IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default)
        {
            starts();
            return model.StreamAsync(request, cancellationToken);
        }
    }

    /// <summary>What the model writes: each finished line of prose is a step, the line it writes now is the status. Code is only counted: the differences show it.</summary>
    private sealed class SaidLines(string name, Action<CodeStep> step, Action<string> status)
    {
        private const int Shown = 160;

        private readonly System.Text.StringBuilder _line = new();
        private string _thought = string.Empty;
        private bool _isCode;
        private int _codeLines;

        public void Add(ChatDelta piece)
        {
            if (piece.Thinking.Length > 0)
            {
                _thought = Tail(_thought + piece.Thinking);
                status("Thinking: " + _thought);
            }

            foreach (char c in piece.Content)
            {
                if (c == '\n')
                {
                    EndLine();
                }
                else
                {
                    _line.Append(c);
                }
            }

            if (piece.Content.Length > 0 && _isCode)
            {
                status($"{name} writes code… {_codeLines} {(_codeLines == 1 ? "line" : "lines")}"); // a model can write it for minutes
            }
            else if (piece.Content.Length > 0 && _line.Length > 0)
            {
                status(Tail(_line.ToString(Math.Max(0, _line.Length - Shown), Math.Min(Shown, _line.Length))));
            }
        }

        /// <summary>The reply is over.</summary>
        public void End()
        {
            EndLine();
            (_thought, _isCode) = (string.Empty, false);
        }

        private void EndLine()
        {
            string line = _line.ToString().Trim();
            _line.Clear();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                (_isCode, _codeLines) = (!_isCode, 0);
            }
            else if (_isCode)
            {
                _codeLines++;
            }
            else if (line.Length > 0)
            {
                step(CodeStep.Of(CodeStepKind.Note, "It says: " + line));
            }
        }

        private static string Tail(string text) => (text.Length > Shown ? text[^Shown..] : text).ReplaceLineEndings(" ");
    }
}
