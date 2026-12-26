using System.Collections.Concurrent;
using System.IO;
using Maswadda.App.Terminal;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>Makes the workers of the Agentic Code card that are programs of the user (Claude Code, agy, codex…).</summary>
public sealed class TerminalAgentWorkers(ClaudeCodeReviewLauncher launcher, TerminalSessionService terminals)
{
    /// <param name="agent">The command name (<see cref="CliAgent.Parse"/>).</param>
    public ICodeWorker Create(string agent) => new TerminalAgentWorker(launcher, terminals, agent);
}

/// <summary>
/// The user's own agent in a terminal tab, started in the safe copy as "Send to Agent" starts it: Maswadda types the job and the
/// user presses Enter. It has its own sign-in, its own questions and its own permissions; Maswadda sees only which files change.
/// The turn is over when the user says so, or when the agent or its tab ends.
/// </summary>
internal sealed class TerminalAgentWorker(ClaudeCodeReviewLauncher launcher, TerminalSessionService terminals, string agent) : ICodeWorker
{
    private const int MostNamed = 20;

    private static readonly TimeSpan StepsEvery = TimeSpan.FromMilliseconds(400);

    private TaskCompletionSource? _over;
    private TerminalSession? _session;
    private bool _hasEnded;

    public string Name => CliAgent.Label(agent);

    public bool EndsByUser => true;

    private ClaudeLaunchUse Use => new(
        "safe copy",
        "safe copy",
        "Copy Job for the Agent",
        "use \"Copy Job for the Agent\" in the card's right-click menu and paste it there",
        $"The job is typed into {Name} in the terminal. Read it there and press Enter to send it.",
        IsCardText: true) { Agent = agent };

    /// <summary>The agent is in its tab, and what is typed there goes to it and not to a shell.</summary>
    private bool IsThere => _session is { IsRunning: true, Buffer.BracketedPasteMode: true } session && !_hasEnded && terminals.Sessions.Contains(session);

    public async Task WorkAsync(string folder, string prompt, Action<CodeStep> step, Action<string> status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(status);
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _over = over;
        using var watcher = new StagingFolderWatcher(folder, StepsEvery);
        var known = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        watcher.Changed += (_, paths) => Report(folder, paths, known, step);
        await Task.Run(watcher.Start, ct);
        terminals.Changed += OnTerminals;
        terminals.SessionStateChanged += OnSession;
        try
        {
            if (IsThere)
            {
                Type(prompt);
                status(Use.Typed);
            }
            else
            {
                await StartAsync(folder, prompt, status, ct);
            }

            await over.Task.WaitAsync(ct);
            await Task.Delay(StepsEvery + StepsEvery, ct); // the last changes are named too
        }
        catch (OperationCanceledException)
        {
            CloseTab();
            throw;
        }
        finally
        {
            terminals.Changed -= OnTerminals;
            terminals.SessionStateChanged -= OnSession;
            _over = null;
        }

        void OnTerminals(object? sender, EventArgs e) => EndWhenGone();

        void OnSession(object? sender, TerminalSession session) => EndWhenGone();
    }

    public void Note(string text) => Type(text);

    public void Finish() => _over?.TrySetResult();

    public void Dispose()
    {
        Finish();
        CloseTab();
    }

    private async Task StartAsync(string folder, string prompt, Action<string> status, CancellationToken ct)
    {
        CloseTab();
        _hasEnded = false;
        Task<ClaudeLaunchResult> launch = launcher.LaunchAsync(folder, prompt, new Progress<string>(status), ct, Use);
        if (terminals.ActiveSession is { } opened && string.Equals(opened.StartDirectory, TerminalSessionService.ResolveWorkingDirectory(folder), StringComparison.OrdinalIgnoreCase))
        {
            _session = opened; // Stop closes it, also while the agent still starts
        }

        ClaudeLaunchResult result = await launch;
        if (result.Outcome is not (ClaudeLaunchOutcome.PromptTyped or ClaudeLaunchOutcome.TimedOut) || result.Session is not { } session)
        {
            throw new CodeRunException(result.Message);
        }

        _session = session;
        session.Buffer.WorkingDirectoryReported += OnShellPrompt;
        status(result.Message);
        EndWhenGone();
    }

    /// <summary>Types without Enter, and only where the agent takes text: in a question of the agent, a letter can be an answer.</summary>
    private void Type(string text)
    {
        if (!IsThere)
        {
            throw new CodeRunException($"{Name} does not run any more.");
        }

        string screen = _session!.Buffer.GetScreenText();
        if (agent == CliAgent.Default ? ClaudeScreenDetector.Detect(screen) != ClaudeScreenState.Ready : CliAgentScreen.AsksFirst(screen))
        {
            throw new CodeRunException($"{Name} asks something in the terminal. Answer it there first.");
        }

        ClaudeCodeReviewLauncher.TypeCardPrompt(_session, text);
        terminals.Activate(_session);
    }

    // The shell reports its folder with every prompt, so this is the shell after the agent.
    private void OnShellPrompt(string folder)
    {
        _hasEnded = true;
        _over?.TrySetResult();
    }

    private void EndWhenGone()
    {
        if (_session is { } session && (!session.IsRunning || !terminals.Sessions.Contains(session)))
        {
            _over?.TrySetResult();
        }
    }

    private void CloseTab()
    {
        if (_session is { } session)
        {
            _session = null;
            session.Buffer.WorkingDirectoryReported -= OnShellPrompt;
            terminals.Close(session);
        }
    }

    private static void Report(string folder, IReadOnlyCollection<string> paths, ConcurrentDictionary<string, bool> known, Action<CodeStep> step)
    {
        if (paths.Count == 0)
        {
            step(CodeStep.Of(CodeStepKind.Edit, "Changed many files"));
            return;
        }

        List<string> files = [.. paths.Where(p => !Directory.Exists(Path.Combine(folder, p))).Order(StringComparer.OrdinalIgnoreCase)];
        foreach (string path in files.Take(MostNamed))
        {
            bool exists = File.Exists(Path.Combine(folder, path));
            if (exists || known.ContainsKey(path) || !Path.GetFileName(path).Contains(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                known[path] = exists;
                step(CodeStep.Of(CodeStepKind.Edit, (exists ? "Changed " : "Removed ") + path));
            }
        }

        if (files.Count > MostNamed)
        {
            step(CodeStep.Of(CodeStepKind.Edit, $"Changed {files.Count - MostNamed} more files"));
        }
    }
}
