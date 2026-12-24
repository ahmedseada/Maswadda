using System.Text.RegularExpressions;

namespace Maswadda.Application.ClaudeCode;

/// <summary>
/// The command name of an AI agent that runs in a terminal (claude, agy, codex, …). Maswadda only starts it there and types
/// the prompt; the agent is the user's own program.
/// </summary>
public static partial class CliAgent
{
    /// <summary>Claude Code: chosen until the user names another agent.</summary>
    public const string Default = "claude";

    private const int MaxRemembered = 10;

    /// <summary>Commands looked for on this PC, to offer the installed ones. Any other name can be typed.</summary>
    public static IReadOnlyList<string> Known { get; } =
        [Default, "agy", "codex", "gemini", "opencode", "copilot", "aider", "cursor-agent", "qwen", "amp", "goose", "crush", "droid", "kiro-cli"];

    /// <summary>
    /// The command name in what the user typed, or null when it is not one. It is written into a shell, so only a bare name
    /// passes: no folder, no space, no argument and no character a shell acts on.
    /// </summary>
    public static string? Parse(string? typed)
    {
        string name = (typed ?? string.Empty).Trim().ToLowerInvariant();
        foreach (string extension in (string[])[".exe", ".cmd", ".bat", ".com"])
        {
            if (name.EndsWith(extension, StringComparison.Ordinal))
            {
                name = name[..^extension.Length];
                break;
            }
        }

        return NamePattern().IsMatch(name) ? name : null;
    }

    /// <summary>The name in messages: "Claude Code" for <c>claude</c>, otherwise the command.</summary>
    public static string Label(string agent) => agent == Default ? "Claude Code" : agent;

    /// <summary>The names saved by <see cref="Remember"/>, the last used first. Anything that is no command name is dropped.</summary>
    public static IReadOnlyList<string> Remembered(string? saved) =>
        [.. (saved ?? string.Empty).Split(',').Select(Parse).OfType<string>().Where(n => n != Default).Distinct().Take(MaxRemembered)];

    /// <summary>Puts <paramref name="agent"/> first in the saved names.</summary>
    public static string? Remember(string? saved, string agent) =>
        agent == Default ? saved : string.Join(',', Remembered($"{agent},{saved}"));

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>Reads the terminal screen of an agent whose screens Maswadda does not know, by general words only.</summary>
public static partial class CliAgentScreen
{
    /// <summary>The agent seems to ask whether to trust the folder, or how to sign in: the user must answer before anything is typed.</summary>
    public static bool AsksFirst(string? screen) => screen is not null && (TrustPattern().IsMatch(screen) || SignInPattern().IsMatch(screen));

    /// <summary>The shell says that it does not know the command.</summary>
    public static bool IsNotFound(string? screen, string agent) =>
        screen is not null &&
        (screen.Contains($"'{agent}' is not recognized", StringComparison.OrdinalIgnoreCase) ||
         screen.Contains($"{agent}: command not found", StringComparison.OrdinalIgnoreCase) ||
         screen.Contains($"{agent} : The term", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\btrust\w*\b[^.?!]{0,80}\b(folder|directory|project|workspace|repository|files|contents)\b|\b(folder|directory|project|workspace|repository|files|contents)\b[^.?!]{0,80}\btrust", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrustPattern();

    [GeneratedRegex(@"\b(select|choose|pick)\b[^.?!]{0,40}\b(log-?in|sign-?in|auth\w*)\b|\bhow would you like to (log|sign|auth)|\b(sign|log) in (with|to continue)\b|\b(enter|paste)\b[^.?!]{0,30}\b(api key|code)\b|\bwaiting for (auth|log|sign)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignInPattern();
}
