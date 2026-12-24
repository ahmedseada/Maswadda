using Maswadda.Application.ClaudeCode;

namespace Maswadda.Application.StagedWriting;

/// <summary>Where the command line of Claude Code, or of another agent, was found.</summary>
/// <param name="FullPath">The executable or script found.</param>
/// <param name="OnPath">True when a shell can start it by its plain name.</param>
public sealed record ClaudeCliLocation(string FullPath, bool OnPath);

/// <summary>Finds the <c>claude</c> command (Claude Code), or that of another agent, on PATH or in the usual install folders.</summary>
public static class ClaudeCliLocator
{
    private static readonly string[] DefaultExtensions = [".exe", ".cmd", ".bat", ".com"];

    /// <param name="getEnvironmentVariable">Environment lookup (PATH, PATHEXT, USERPROFILE, APPDATA, LOCALAPPDATA).</param>
    /// <param name="fileExists">File existence check.</param>
    /// <param name="agent">The command name (<see cref="CliAgent.Parse"/>).</param>
    public static ClaudeCliLocation? Find(Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists, string agent = CliAgent.Default)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(fileExists);

        string[] extensions = (getEnvironmentVariable("PATHEXT") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.ToLowerInvariant())
            .Where(e => DefaultExtensions.Contains(e))
            .ToArray();
        if (extensions.Length == 0)
        {
            extensions = DefaultExtensions;
        }

        foreach (string directory in (getEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string folder = directory.Trim('"');
            if (folder.Length == 0)
            {
                continue;
            }

            foreach (string extension in extensions)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(folder, agent + extension);
                }
                catch (ArgumentException)
                {
                    break;
                }

                if (fileExists(candidate))
                {
                    return new ClaudeCliLocation(candidate, OnPath: true);
                }
            }
        }

        foreach (string candidate in KnownInstallPaths(getEnvironmentVariable, agent))
        {
            if (fileExists(candidate))
            {
                return new ClaudeCliLocation(candidate, OnPath: false);
            }
        }

        return null;
    }

    /// <summary>Uses the real environment and file system.</summary>
    public static ClaudeCliLocation? FindOnThisMachine(string agent = CliAgent.Default) => Find(Environment.GetEnvironmentVariable, File.Exists, agent);

    private static IEnumerable<string> KnownInstallPaths(Func<string, string?> env, string agent)
    {
        if (env("USERPROFILE") is { Length: > 0 } profile)
        {
            yield return Path.Combine(profile, ".local", "bin", agent + ".exe");
            yield return Path.Combine(profile, "." + agent, agent == CliAgent.Default ? "local" : "bin", agent + ".exe");
        }

        if (env("APPDATA") is { Length: > 0 } appData)
        {
            yield return Path.Combine(appData, "npm", agent + ".cmd");
        }

        if (env("LOCALAPPDATA") is { Length: > 0 } localAppData)
        {
            yield return Path.Combine(localAppData, "Programs", agent, agent + ".exe");
        }
    }
}

/// <summary>What a terminal screen shows after <c>claude</c> was started.</summary>
public enum ClaudeScreenState
{
    /// <summary>Still starting (or something else is on screen).</summary>
    Starting = 0,

    /// <summary>Claude Code asks whether to trust the folder: the user must answer before anything is typed.</summary>
    TrustPrompt = 1,

    /// <summary>Claude Code's input box is ready.</summary>
    Ready = 2,

    /// <summary>The shell could not find the <c>claude</c> command.</summary>
    CommandNotFound = 3
}

/// <summary>Reads a terminal screen to tell when Claude Code is ready for the pre-filled prompt.</summary>
public static class ClaudeScreenDetector
{
    private static readonly string[] TrustMarkers =
    [
        "Trust this folder?",
        "Trust this repository?",
        "Trust this project?",
        "Yes, I trust this",
        "Do you trust the files in this folder",
        "Yes, proceed"
    ];

    private static readonly string[] NotFoundMarkers =
    [
        "'claude' is not recognized",
        "The term 'claude' is not recognized",
        "claude: command not found",
        "claude : The term"
    ];

    public static ClaudeScreenState Detect(string? screenText)
    {
        if (string.IsNullOrEmpty(screenText))
        {
            return ClaudeScreenState.Starting;
        }

        if (TrustMarkers.Any(m => screenText.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            return ClaudeScreenState.TrustPrompt;
        }

        string[] lines = screenText.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        if (HasInputBox(lines) || screenText.Contains("? for shortcuts", StringComparison.Ordinal))
        {
            return ClaudeScreenState.Ready;
        }

        return NotFoundMarkers.Any(m => screenText.Contains(m, StringComparison.OrdinalIgnoreCase))
            ? ClaudeScreenState.CommandNotFound
            : ClaudeScreenState.Starting;
    }

    /// <summary>A line starting with the prompt mark (❯ or &gt;) right under a horizontal rule: Claude Code's input box.</summary>
    private static bool HasInputBox(string[] lines)
    {
        for (int i = 1; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart(' ', '│', '|');
            if (!(trimmed.StartsWith('❯') || trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">"))
            {
                continue;
            }

            for (int j = i - 1; j >= 0; j--)
            {
                string above = lines[j].Trim();
                if (above.Length == 0)
                {
                    continue;
                }

                if (IsRule(above))
                {
                    return true;
                }

                break;
            }
        }

        return false;
    }

    private static bool IsRule(string line)
    {
        int rule = line.Count(ch => ch is '─' or '━' or '╌' or '╭' or '╮' or '┌' or '┐');
        return rule >= 20 && rule >= line.Length * 0.8;
    }
}
