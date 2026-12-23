namespace Maswadda.App.Terminal;

/// <summary>The kinds of shell the integrated terminal can open.</summary>
public enum TerminalShellKind
{
    WindowsPowerShell,
    PowerShellCore,
    Cmd,
    GitBash,
    Wsl
}

/// <summary>A shell installed on this machine that a terminal tab can run.</summary>
/// <param name="Kind">Which shell this is.</param>
/// <param name="DisplayName">Menu caption, e.g. "Windows PowerShell".</param>
/// <param name="ShortName">Tab caption prefix, e.g. "PowerShell".</param>
/// <param name="ExecutablePath">Full path of the executable.</param>
/// <param name="Arguments">Base arguments, before any shell-integration additions.</param>
public sealed record ShellProfile(
    TerminalShellKind Kind,
    string DisplayName,
    string ShortName,
    string ExecutablePath,
    string Arguments)
{
    public string Id => Kind.ToString();

    /// <summary>Quotes a program path for a Windows command line when it contains spaces.</summary>
    public static string QuoteProgram(string program) =>
        program.Contains(' ') && !program.StartsWith('"') ? "\"" + program + "\"" : program;

    /// <summary>The command line without shell integration.</summary>
    public string BaseCommandLine =>
        string.IsNullOrWhiteSpace(Arguments)
            ? QuoteProgram(ExecutablePath)
            : QuoteProgram(ExecutablePath) + " " + Arguments;
}
