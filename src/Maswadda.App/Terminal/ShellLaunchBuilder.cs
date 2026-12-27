using System.Text;

namespace Maswadda.App.Terminal;

/// <summary>
/// Builds the command line for a shell, adding light shell integration so the tab's working-directory badge
/// follows <c>cd</c>: each prompt reports its folder with the OSC 9;9 sequence (the one Windows Terminal uses).
/// PowerShell also reports the exit code of the last program (OSC 133;D); the other shells do not.
/// PowerShell wraps the existing prompt (profiles and oh-my-posh keep working), CMD extends PROMPT, and Git Bash
/// gets a PROMPT_COMMAND. WSL is started as is.
/// </summary>
public static class ShellLaunchBuilder
{
    /// <summary>Runs after the user's profile; wraps whatever prompt is defined then.</summary>
    public const string PowerShellIntegrationScript =
        "$global:__maswaddaPrompt = $function:prompt\n" +
        "function global:prompt {\n" +
        "    $code = $global:LASTEXITCODE\n" +
        "    $loc = $executionContext.SessionState.Path.CurrentLocation\n" +
        "    $osc = ''\n" +
        "    if ($loc.Provider.Name -eq 'FileSystem') { $osc = \"$([char]27)]9;9;`\"$($loc.ProviderPath)`\"$([char]27)\\\" }\n" +
        "    $inner = if ($global:__maswaddaPrompt) { & $global:__maswaddaPrompt } else { \"PS $loc> \" }\n" +
        "    \"$([char]27)]133;D;$code$([char]27)\\\" + $osc + $inner\n" +
        "}\n";

    /// <summary>CMD prompt prefix that reports the current folder.</summary>
    public const string CmdPromptPrefix = "$e]9;9;$P$e\\";

    /// <summary>Bash command that reports $PWD (an MSYS path such as /c/Users/me) on every prompt.</summary>
    public const string BashPromptCommand = "printf '\\033]9;9;%s\\033\\\\' \"$PWD\"";

    public static TerminalLaunchSpec Build(
        ShellProfile profile,
        string workingDirectory,
        Func<string, string?> getEnvironmentVariable,
        bool shellIntegration = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!shellIntegration)
        {
            return new TerminalLaunchSpec(profile.BaseCommandLine, workingDirectory);
        }

        switch (profile.Kind)
        {
            case TerminalShellKind.WindowsPowerShell:
            case TerminalShellKind.PowerShellCore:
                return new TerminalLaunchSpec(
                    profile.BaseCommandLine + " -NoExit -EncodedCommand " + EncodePowerShellCommand(PowerShellIntegrationScript),
                    workingDirectory);

            case TerminalShellKind.Cmd:
                string existingPrompt = getEnvironmentVariable("PROMPT") is { Length: > 0 } custom ? custom : "$P$G";
                return new TerminalLaunchSpec(
                    profile.BaseCommandLine + " /K prompt " + CmdPromptPrefix + existingPrompt,
                    workingDirectory);

            case TerminalShellKind.GitBash:
                string? existingCommand = getEnvironmentVariable("PROMPT_COMMAND");
                string promptCommand = string.IsNullOrWhiteSpace(existingCommand)
                    ? BashPromptCommand
                    : BashPromptCommand + "; " + existingCommand;
                return new TerminalLaunchSpec(
                    profile.BaseCommandLine,
                    workingDirectory,
                    new Dictionary<string, string> { ["PROMPT_COMMAND"] = promptCommand });

            default:
                return new TerminalLaunchSpec(profile.BaseCommandLine, workingDirectory);
        }
    }

    /// <summary>Base64 of the UTF-16LE script, as <c>-EncodedCommand</c> expects (no quoting pitfalls).</summary>
    public static string EncodePowerShellCommand(string script) =>
        Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
}
