namespace Maswadda.Application.Validation;

/// <summary>
/// The ONE sandboxed command execution core: runs a single allowlisted program (never a shell string) in a folder
/// with a time limit, an output cap, a scrubbed environment, below-normal CPU priority and a kill-everything job.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: unify with E2's sandbox (maswadda_repo_command). Whichever implementation survives the merge
/// implements this interface; project detection, result parsing and the badge logic in this folder only talk to it
/// and must not be duplicated on the MCP side. Implementations must validate every command with
/// <see cref="CommandAllowlist"/> themselves (defence in depth) before starting anything.
/// </remarks>
public interface ISandboxedCommandRunner
{
    /// <summary>Runs <paramref name="command"/>; each output line goes to <paramref name="output"/> as it is written.</summary>
    Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default);
}

/// <summary>One program with its argument list, started without a shell.</summary>
/// <param name="Executable">A bare allowlisted program name (found on PATH, never in the working folder) or an absolute path to one.</param>
/// <param name="Arguments">Arguments passed as a list (each one quoted by the runtime), never parsed by a shell.</param>
/// <param name="WorkingDirectory">Folder the program runs in (inside a sandbox for anything that builds or tests).</param>
public sealed record SandboxCommand(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    /// <summary>Hard time limit; the whole process tree is killed when it passes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Most characters of output kept (the newest are kept; the result says when output was cut).</summary>
    public int MaxOutputChars { get; init; } = 1_000_000;

    /// <summary>Folder used as TEMP/TMP for the program (defaults to the system temp folder).</summary>
    public string? TempDirectory { get; init; }

    /// <summary>Extra variables added after the secret scrub (e.g. reporter output paths).</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnvironment { get; init; }

    /// <summary>Human readable command line for panels and logs (not executed).</summary>
    public string Display => CommandLineText.Join(Executable, Arguments);
}

/// <summary>What happened when a <see cref="SandboxCommand"/> ran (or why it was refused).</summary>
public sealed record SandboxRunResult(
    int? ExitCode,
    bool TimedOut,
    bool Cancelled,
    string Output,
    bool OutputTruncated,
    TimeSpan Duration,
    string? Refusal = null)
{
    /// <summary>The command was refused (not allowlisted, program missing) and nothing ran.</summary>
    public bool WasRefused => Refusal is not null;

    /// <summary>The program ended, but its output was not read to the end in time. An empty output then says nothing.</summary>
    public bool OutputIsPartial { get; init; }

    public bool Succeeded => Refusal is null && !TimedOut && !Cancelled && ExitCode == 0;

    public static SandboxRunResult Refused(string reason) => new(null, false, false, string.Empty, false, TimeSpan.Zero, reason);
}

/// <summary>Formats and splits command lines for display and for the per-folder override box (no shell semantics).</summary>
public static class CommandLineText
{
    public static string Join(string executable, IEnumerable<string> arguments) =>
        string.Join(' ', new[] { Quote(executable) }.Concat(arguments.Select(Quote)));

    public static string Quote(string value) =>
        value.Length == 0 ? "\"\"" : value.IndexOfAny([' ', '\t', '"']) >= 0 ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;

    /// <summary>Splits user-typed arguments on whitespace, keeping "double quoted" parts together.</summary>
    public static IReadOnlyList<string> Split(string? text)
    {
        var parts = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return parts;
        }

        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        foreach (char ch in text)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (hasToken)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(ch);
                hasToken = true;
            }
        }

        if (hasToken)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }
}
