using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Ai.Idrak.CodeHelp;

/// <summary>
/// <see cref="ICodeHelpPort"/> on the model chosen for code help (Idrak's <c>ChatGenerator.StreamAsync</c>). The pad persona is
/// left out: it must not change code.
/// </summary>
public partial class IdrakCodeHelpService(IdrakAiContext ai) : IdrakAiServiceBase(ai), ICodeHelpPort
{
    // The template's markers.
    private const int Reserve = 64;

    private const string TryAnother = "Try again, or choose another model in Settings → AI & Models → Code help.";

    private const string OnlyCode = "Return ONLY the code, whole, in one Markdown code block, without an explanation.";

    private const string DiagramForms = """
        For classes, write their members without code, and an arrow for each parent and each class that is used:
        ```mermaid
        classDiagram
            class Animal {
                +string Name
                +Speak() string
            }
            class Dog {
                -Collar collar
            }
            Animal <|-- Dog
            Dog --> Collar
        ```
        For a function or a script without classes, write its steps, decisions and loops, every label in double quotes:
        ```mermaid
        flowchart TD
            A["Start: open(path)"] --> B{"Is the file empty?"}
            B -->|yes| C["Return nothing"]
            B -->|no| D["Read the next line"]
            D --> B
        ```

        """;

    /// <inheritdoc />
    public Task<AiResult<CodeHelpAnswer>> TranslateAsync(string code, string from, string to, IProgress<string>? preview = null, CancellationToken ct = default) =>
        AskAboutCodeAsync(
            AiFeatureId.TranslateCode,
            $"You translate {from} code to {to}. Write the same program in correct, idiomatic {to} with its standard library: "
            + "every function and every branch, the same behavior and the same results. Add no features and leave nothing out. "
            + $"Use {to} naming style. Keep the comments and the texts in quotes in the language they are written in. {OnlyCode}",
            code,
            $"Write this whole code in {to}.",
            replyShare: 1.5,
            preview,
            ct);

    /// <inheritdoc />
    public Task<AiResult<CodeHelpAnswer>> DrawDiagramAsync(string code, string language, IProgress<string>? preview = null, CancellationToken ct = default) =>
        AskAboutCodeAsync(
            AiFeatureId.DiagramFromCode,
            $"You draw a Mermaid diagram of {language} code. Use only names, steps and decisions that are in the code. {DiagramForms}"
            + "Return ONLY the diagram in one ```mermaid code block, without an explanation.",
            code,
            "Draw the Mermaid diagram of this code.",
            replyShare: 0.5,
            preview,
            ct);

    /// <inheritdoc />
    public Task<AiResult<CodeHelpAnswer>> ImproveAsync(string code, string language, bool docComments, IProgress<string>? preview = null, CancellationToken ct = default) =>
        AskAboutCodeAsync(
            AiFeatureId.ImproveCode,
            $"You improve {language} code so that it is easier to read: clearer local names, no repetition, simpler conditions, the language's own idioms. "
            + "It must do exactly the same and print exactly the same: keep every public name and signature, every text in quotes, the order of the output, and how errors are handled. "
            + "Add no features. Keep the comments in the language they are written in. "
            + (docComments
                ? $"Add a short doc comment in the usual {language} style to every public type and function, or to every function when none is marked public. "
                : "Add no new comments. ")
            + $"Stay in {language}. {OnlyCode}",
            code,
            docComments ? "Improve this whole code and add the doc comments." : "Improve this whole code.",
            replyShare: docComments ? 1.5 : 1.1,
            preview,
            ct);

    /// <summary>Loads the model for the run; tests answer from a script instead.</summary>
    protected virtual async Task<CodeHelpChat> OpenAsync(AiRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new LeasedCodeHelpChat(await run.LeaseTextAsync().ConfigureAwait(false), Ai, run.Token);
    }

    /// <summary>One question about a whole piece of code whose answer is code.</summary>
    /// <param name="task">The request once more, after the code: small models follow what they read last.</param>
    /// <param name="replyShare">The room the answer needs at least, as a share of the code's own length.</param>
    private Task<AiResult<CodeHelpAnswer>> AskAboutCodeAsync(AiFeatureId feature, string system, string code, string task, double replyShare, IProgress<string>? preview, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return Task.FromResult(AiResult<CodeHelpAnswer>.Fail("The card has no code yet."));
        }

        return RunAsync(feature, null, async run =>
        {
            using CodeHelpChat chat = await OpenAsync(run).ConfigureAwait(false);
            string fence = StagedWriterPrompts.Fence(code);
            string user = $"{fence}\n{code}\n{fence}\n\n{task}";
            int tokens = chat.CountTokens(code);
            int room = Math.Min(chat.Context / 2, chat.Context - chat.CountTokens(system) - chat.CountTokens(user) - Reserve);
            if (room < (tokens * replyShare) + 32)
            {
                return AiResult<CodeHelpAnswer>.Fail(
                    $"This code is too long to do in one go ({tokens:N0} tokens; {chat.Name} reads and writes {chat.Context:N0} together here). Split it into smaller cards first.");
            }

            run.Report(50, "Writing");
            (string reply, string? reason) = await chat.AskAsync(system, user, room, preview).ConfigureAwait(false);
            string? notice = chat.HasChatTemplate ? null : NoTemplate(chat.Name);
            if (reason == "length")
            {
                return Fail("The model's answer did not end in the room it had, so it is not whole and was thrown away. " + TryAnother);
            }

            string answer = StagedWriterPrompts.ExtractCode(reply).TrimEnd();
            return answer.Length == 0
                ? Fail("The model returned no code. " + TryAnother)
                : AiResult<CodeHelpAnswer>.Ok(new CodeHelpAnswer(answer, chat.Name, notice));

            AiResult<CodeHelpAnswer> Fail(string message) => AiResult<CodeHelpAnswer>.Fail(notice is null ? message : $"{message} {notice}");
        }, ct);
    }

    private static string NoTemplate(string model) =>
        $"{model} has no chat template, so it may not follow instructions. A model with \"Instruct\" in its name usually does.";
}
