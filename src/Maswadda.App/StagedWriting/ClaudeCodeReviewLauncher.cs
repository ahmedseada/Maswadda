using Maswadda.App.Terminal;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>How a launch of Claude Code, or of another agent, ended.</summary>
public enum ClaudeLaunchOutcome
{
    /// <summary>The prompt is in the agent's input box; nothing was sent.</summary>
    PromptTyped = 0,

    /// <summary>The agent's command was not found on this machine.</summary>
    NotInstalled = 1,

    /// <summary>No PowerShell or Command Prompt to open a tab with.</summary>
    NoShell = 2,

    /// <summary>The shell could not run the command.</summary>
    CommandNotFound = 3,

    /// <summary>The input box did not appear in time (the tab stays open; the user can type the prompt later).</summary>
    TimedOut = 4,

    /// <summary>The tab was closed while waiting.</summary>
    TabClosed = 5,

    /// <summary>The agent ended again before it was ready: the shell's prompt is back.</summary>
    Ended = 6
}

/// <summary>Result of <see cref="ClaudeCodeReviewLauncher.LaunchAsync"/>.</summary>
public sealed record ClaudeLaunchResult(ClaudeLaunchOutcome Outcome, string Message, TerminalSession? Session = null);

/// <summary>Timings for the launcher (shorter in tests).</summary>
public sealed record ClaudeLaunchOptions(TimeSpan ShellStartTimeout, TimeSpan ReadyTimeout, TimeSpan PollInterval)
{
    public static ClaudeLaunchOptions Default { get; } = new(TimeSpan.FromSeconds(6), TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(250));

    /// <summary>How long the screen of an agent Maswadda does not know must stay the same before anything is typed.</summary>
    public TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>What the launcher is used for: the words its messages use, and how the prompt is typed.</summary>
/// <param name="Place">The folder Claude Code starts in, e.g. "staging copy".</param>
/// <param name="FolderName">The same folder where a message says to paste the prompt yourself.</param>
/// <param name="CopyButton">The button that copies the prompt.</param>
/// <param name="Retry">What to do once Claude Code is ready after a time-out.</param>
/// <param name="Typed">The message after the prompt was typed.</param>
/// <param name="IsCardText">
/// The prompt is untrusted card text: line breaks are kept when the terminal reports paste mode, and nothing is typed when
/// Claude Code has ended again (its last screen can still look ready).
/// </param>
public sealed record ClaudeLaunchUse(string Place, string FolderName, string CopyButton, string Retry, string Typed, bool IsCardText)
{
    /// <summary>The command to start (<see cref="CliAgent.Parse"/>).</summary>
    public string Agent { get; init; } = CliAgent.Default;

    /// <summary>The staged writer's review step.</summary>
    public static ClaudeLaunchUse Review { get; } = new(
        "staging copy",
        "staging folder",
        "Copy review prompt",
        "click \"Type prompt into terminal\"",
        "The review prompt is typed into Claude Code (not sent). Read it, then press Enter in the terminal to start the review.",
        IsCardText: false);

    /// <summary>"Send to Agent…" on cards.</summary>
    /// <param name="agent">The command name (<see cref="CliAgent.Parse"/>).</param>
    public static ClaudeLaunchUse Cards(string agent) => new(
        "project folder",
        "project folder",
        "Copy prompt",
        "use \"Copy prompt\" and paste it there",
        $"The prompt is typed into {CliAgent.Label(agent)} (not sent). It may show there as [Pasted text]. Press Enter in the terminal to send it.",
        IsCardText: true) { Agent = agent };
}

/// <summary>
/// "Send to Agent" and the staged writer's review: opens a NEW integrated-terminal tab in a folder (the staging copy, or the project folder chosen
/// for cards), starts <c>claude</c> or the agent the user named there and, once its input box is ready (after the user answers any trust question),
/// types the prompt WITHOUT pressing Enter. The user
/// reads it, presses Enter and drives the session. Reuses the terminal's session service (no other process launcher).
/// </summary>
public sealed class ClaudeCodeReviewLauncher
{
    private readonly TerminalSessionService _terminals;
    private readonly Func<string, ClaudeCliLocation?> _locate;
    private readonly ClaudeLaunchOptions _options;

    public ClaudeCodeReviewLauncher(TerminalSessionService terminals, Func<string, ClaudeCliLocation?>? locate = null, ClaudeLaunchOptions? options = null)
    {
        _terminals = terminals ?? throw new ArgumentNullException(nameof(terminals));
        _locate = locate ?? ClaudeCliLocator.FindOnThisMachine;
        _options = options ?? ClaudeLaunchOptions.Default;
    }

    private static string NotInstalledMessage(ClaudeLaunchUse use) => use.Agent != CliAgent.Default
        ? $"\"{use.Agent}\" is not installed, or its command is not on PATH. Check the name, or use \"{use.CopyButton}\" and paste it into the agent yourself in the {use.FolderName}."
        : "Claude Code (the \"claude\" command) is not installed or not on PATH. Install it from https://claude.com/claude-code, " +
        $"or use \"{use.CopyButton}\" and paste it into Claude Code yourself in the {use.FolderName}.";

    /// <summary>Where the command is, or null when it is not installed.</summary>
    public ClaudeCliLocation? Locate(string agent = CliAgent.Default) => _locate(agent);

    /// <summary>The shell for the agent's tab: the default shell when it is PowerShell or CMD, otherwise the first of those.</summary>
    public ShellProfile? PickProfile()
    {
        static bool Suitable(ShellProfile p) => p.Kind is TerminalShellKind.WindowsPowerShell or TerminalShellKind.PowerShellCore or TerminalShellKind.Cmd;
        ShellProfile? fallback = _terminals.DefaultProfile;
        return fallback is not null && Suitable(fallback) ? fallback : _terminals.Profiles.FirstOrDefault(Suitable);
    }

    /// <summary>Opens the tab, starts the agent and types <paramref name="prompt"/> (never Enter). Call on the UI thread.</summary>
    /// <param name="folder">The folder the agent works in.</param>
    /// <param name="prompt">The text to type.</param>
    /// <param name="status">Progress for the user.</param>
    /// <param name="use">What the launch is for, and which agent; the review step with Claude Code when null.</param>
    /// <param name="ct">Stops waiting; the tab stays open and nothing is typed.</param>
    public async Task<ClaudeLaunchResult> LaunchAsync(string folder, string prompt, IProgress<string>? status = null, CancellationToken ct = default, ClaudeLaunchUse? use = null)
    {
        use ??= ClaudeLaunchUse.Review;
        string name = CliAgent.Label(use.Agent);
        ClaudeCliLocation? location = _locate(use.Agent);
        if (location is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NotInstalled, NotInstalledMessage(use));
        }

        ShellProfile? profile = PickProfile();
        if (profile is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NoShell, $"No PowerShell or Command Prompt was found to open {name} in.");
        }

        status?.Report($"Opening a terminal tab in the {use.Place}…");
        TerminalSession? session = _terminals.CreateSession(profile, folder);
        if (session is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NoShell, "The terminal tab could not be opened.");
        }

        using var screen = new AgentScreenWatch(session, use.Agent, _options.SettleTime);
        await WaitForShellAsync(session, ct);
        ct.ThrowIfCancellationRequested();
        screen.AgentStarts();
        session.Write(StartCommand(profile, location, use.Agent) + "\r");
        status?.Report($"Starting {name} in the {use.Place}…");

        DateTime deadline = DateTime.UtcNow + _options.ReadyTimeout;
        bool readyOnce = false;
        bool trustReported = false;
        ClaudeScreenState lastState = ClaudeScreenState.Starting;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(_options.PollInterval, ct);
            ct.ThrowIfCancellationRequested();
            if (!_terminals.Sessions.Contains(session))
            {
                return new ClaudeLaunchResult(ClaudeLaunchOutcome.TabClosed, $"The {name} tab was closed before the prompt was typed.");
            }

            ClaudeScreenState state = use.Agent == CliAgent.Default ? ClaudeScreenDetector.Detect(session.Buffer.GetScreenText()) : screen.Read();
            if (use.IsCardText && state == ClaudeScreenState.Ready && (!session.IsRunning || (session.Buffer.BracketedPasteModeSeen && !session.Buffer.BracketedPasteMode)))
            {
                state = ClaudeScreenState.Starting; // Claude Code turned paste mode off again: it ended, and this is the bare shell
            }

            if (use.Agent != CliAgent.Default && state != ClaudeScreenState.CommandNotFound && screen.HasEnded)
            {
                return new ClaudeLaunchResult(ClaudeLaunchOutcome.Ended,
                    $"{name} ended before the prompt was typed. The terminal tab shows why. You can still use \"{use.CopyButton}\".", session);
            }

            lastState = state;
            switch (state)
            {
                case ClaudeScreenState.TrustPrompt:
                    readyOnce = false;
                    if (!trustReported)
                    {
                        trustReported = true;
                        status?.Report(use.Agent == CliAgent.Default
                            ? $"Claude Code asks whether to trust the {use.FolderName}. Answer it in the terminal; the prompt is typed once Claude Code is ready."
                            : $"{name} asks about trust or signing in. Answer it in the terminal; the prompt is typed once {name} is ready.");
                    }

                    break;

                case ClaudeScreenState.CommandNotFound:
                    return new ClaudeLaunchResult(ClaudeLaunchOutcome.CommandNotFound,
                        $"The terminal could not start \"{use.Agent}\". Check the {name} installation, or use \"{use.CopyButton}\".", session);

                case ClaudeScreenState.Ready when readyOnce:
                    if (use.IsCardText)
                    {
                        TypeCardPrompt(session, prompt);
                    }
                    else
                    {
                        TypePrompt(session, prompt);
                    }

                    return new ClaudeLaunchResult(ClaudeLaunchOutcome.PromptTyped, use.Typed, session);

                case ClaudeScreenState.Ready:
                    readyOnce = true; // wait one more poll so the input box has settled
                    break;

                default:
                    readyOnce = false;
                    break;
            }
        }

        return new ClaudeLaunchResult(ClaudeLaunchOutcome.TimedOut,
            lastState == ClaudeScreenState.TrustPrompt
                ? $"{name} is still asking {(use.Agent == CliAgent.Default ? $"whether to trust the {use.Place}" : "about trust or signing in")}. Answer it in the terminal, then {use.Retry}."
                : use.Agent != CliAgent.Default ? $"Maswadda could not tell that {name} is ready for text, so nothing was typed. When it is ready, {use.Retry}."
                : $"Claude Code's input box did not appear in time. When it is ready, {use.Retry}.",
            session);
    }

    /// <summary>Types the prompt as one line: every line break is removed, so it can never be submitted by this call.</summary>
    public static void TypePrompt(TerminalSession session, string prompt)
    {
        ArgumentNullException.ThrowIfNull(session);
        string line = ClaudeReviewPrompt.ToSingleLine(prompt);
        if (line.Length > 0)
        {
            session.Write(line);
        }
    }

    /// <summary>
    /// Types untrusted card text. While the program reports paste mode the text goes in as one paste that keeps its line
    /// breaks (sent as LF: never the CR that Enter sends); otherwise as one line. Escape sequences, the paste end marker
    /// included, are removed first.
    /// </summary>
    public static void TypeCardPrompt(TerminalSession session, string prompt)
    {
        ArgumentNullException.ThrowIfNull(session);
        string text = ClaudeReviewPrompt.ToPasteText(prompt);
        if (text.Length == 0)
        {
            return;
        }

        session.Write(session.Buffer.BracketedPasteMode ? "\x1b[200~" + text + "\x1b[201~" : ClaudeReviewPrompt.ToSingleLine(text));
    }

    /// <summary>The command that starts the agent in <paramref name="profile"/>'s shell.</summary>
    public static string StartCommand(ShellProfile profile, ClaudeCliLocation location, string agent = CliAgent.Default)
    {
        if (location.OnPath)
        {
            return agent;
        }

        return profile.Kind is TerminalShellKind.Cmd
            ? "\"" + location.FullPath + "\""
            : "& '" + location.FullPath.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private async Task WaitForShellAsync(TerminalSession session, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + _options.ShellStartTimeout;
        while (DateTime.UtcNow < deadline && string.IsNullOrWhiteSpace(session.Buffer.GetScreenText()))
        {
            await Task.Delay(_options.PollInterval, ct);
        }

        // Let the prompt finish drawing so the command is not typed into the shell's start-up.
        await Task.Delay(_options.PollInterval * 2, ct);
    }
}
