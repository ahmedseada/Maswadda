using Maswadda.App.Terminal;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>How "Send to Claude Code" ended.</summary>
public enum ClaudeLaunchOutcome
{
    /// <summary>The prompt is in Claude Code's input box; nothing was sent.</summary>
    PromptTyped = 0,

    /// <summary>The <c>claude</c> command was not found on this machine.</summary>
    NotInstalled = 1,

    /// <summary>No PowerShell or Command Prompt to open a tab with.</summary>
    NoShell = 2,

    /// <summary>The shell could not run <c>claude</c>.</summary>
    CommandNotFound = 3,

    /// <summary>Claude Code's input box did not appear in time (the tab stays open; the user can type the prompt later).</summary>
    TimedOut = 4,

    /// <summary>The tab was closed while waiting.</summary>
    TabClosed = 5
}

/// <summary>Result of <see cref="ClaudeCodeReviewLauncher.LaunchAsync"/>.</summary>
public sealed record ClaudeLaunchResult(ClaudeLaunchOutcome Outcome, string Message, TerminalSession? Session = null);

/// <summary>Timings for the launcher (shorter in tests).</summary>
public sealed record ClaudeLaunchOptions(TimeSpan ShellStartTimeout, TimeSpan ReadyTimeout, TimeSpan PollInterval)
{
    public static ClaudeLaunchOptions Default { get; } = new(TimeSpan.FromSeconds(6), TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(250));
}

/// <summary>
/// "Send to Claude Code": opens a NEW integrated-terminal tab in the staging copy, starts <c>claude</c> there and, once its
/// input box is ready (after the user answers any trust question), types the review prompt WITHOUT pressing Enter. The user
/// reads it, presses Enter and drives the session. Reuses the terminal's session service (no other process launcher).
/// </summary>
public sealed class ClaudeCodeReviewLauncher
{
    private readonly TerminalSessionService _terminals;
    private readonly Func<ClaudeCliLocation?> _locate;
    private readonly ClaudeLaunchOptions _options;

    public ClaudeCodeReviewLauncher(TerminalSessionService terminals, Func<ClaudeCliLocation?>? locate = null, ClaudeLaunchOptions? options = null)
    {
        _terminals = terminals ?? throw new ArgumentNullException(nameof(terminals));
        _locate = locate ?? ClaudeCliLocator.FindOnThisMachine;
        _options = options ?? ClaudeLaunchOptions.Default;
    }

    public const string NotInstalledMessage =
        "Claude Code (the \"claude\" command) is not installed or not on PATH. Install it from https://claude.com/claude-code, " +
        "or use \"Copy review prompt\" and paste it into Claude Code yourself in the staging folder.";

    /// <summary>Where <c>claude</c> is, or null when it is not installed.</summary>
    public ClaudeCliLocation? Locate() => _locate();

    /// <summary>The shell for the review tab: the default shell when it is PowerShell or CMD, otherwise the first of those.</summary>
    public ShellProfile? PickProfile()
    {
        static bool Suitable(ShellProfile p) => p.Kind is TerminalShellKind.WindowsPowerShell or TerminalShellKind.PowerShellCore or TerminalShellKind.Cmd;
        ShellProfile? fallback = _terminals.DefaultProfile;
        return fallback is not null && Suitable(fallback) ? fallback : _terminals.Profiles.FirstOrDefault(Suitable);
    }

    /// <summary>Opens the tab, starts Claude Code and types <paramref name="prompt"/> (never a line break). Call on the UI thread.</summary>
    public async Task<ClaudeLaunchResult> LaunchAsync(string stagingFolder, string prompt, IProgress<string>? status = null, CancellationToken ct = default)
    {
        ClaudeCliLocation? location = _locate();
        if (location is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NotInstalled, NotInstalledMessage);
        }

        ShellProfile? profile = PickProfile();
        if (profile is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NoShell, "No PowerShell or Command Prompt was found to open Claude Code in.");
        }

        status?.Report("Opening a terminal tab in the staging copy…");
        TerminalSession? session = _terminals.CreateSession(profile, stagingFolder);
        if (session is null)
        {
            return new ClaudeLaunchResult(ClaudeLaunchOutcome.NoShell, "The terminal tab could not be opened.");
        }

        await WaitForShellAsync(session, ct);
        session.Write(StartCommand(profile, location) + "\r");
        status?.Report("Starting Claude Code in the staging copy…");

        DateTime deadline = DateTime.UtcNow + _options.ReadyTimeout;
        bool readyOnce = false;
        bool trustReported = false;
        ClaudeScreenState lastState = ClaudeScreenState.Starting;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(_options.PollInterval, ct);
            if (!_terminals.Sessions.Contains(session))
            {
                return new ClaudeLaunchResult(ClaudeLaunchOutcome.TabClosed, "The Claude Code tab was closed before the prompt was typed.");
            }

            ClaudeScreenState state = ClaudeScreenDetector.Detect(session.Buffer.GetScreenText());
            lastState = state;
            switch (state)
            {
                case ClaudeScreenState.TrustPrompt:
                    readyOnce = false;
                    if (!trustReported)
                    {
                        trustReported = true;
                        status?.Report("Claude Code asks whether to trust the staging folder. Answer it in the terminal; the prompt is typed once Claude Code is ready.");
                    }

                    break;

                case ClaudeScreenState.CommandNotFound:
                    return new ClaudeLaunchResult(ClaudeLaunchOutcome.CommandNotFound,
                        "The terminal could not start \"claude\". Check the Claude Code installation, or use \"Copy review prompt\".", session);

                case ClaudeScreenState.Ready when readyOnce:
                    TypePrompt(session, prompt);
                    return new ClaudeLaunchResult(ClaudeLaunchOutcome.PromptTyped,
                        "The review prompt is typed into Claude Code (not sent). Read it, then press Enter in the terminal to start the review.", session);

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
                ? "Claude Code is still asking whether to trust the staging copy. Answer it in the terminal, then click \"Type prompt into terminal\"."
                : "Claude Code's input box did not appear in time. When it is ready, click \"Type prompt into terminal\".",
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

    /// <summary>The command that starts Claude Code in <paramref name="profile"/>'s shell.</summary>
    public static string StartCommand(ShellProfile profile, ClaudeCliLocation location)
    {
        if (location.OnPath)
        {
            return "claude";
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
