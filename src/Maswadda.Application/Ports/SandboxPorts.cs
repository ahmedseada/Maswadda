namespace Maswadda.Application.Ports;

/// <summary>Where a sandboxed command runs.</summary>
public enum SandboxIsolation
{
    /// <summary>In the folder itself (read-only commands such as git status).</summary>
    InPlace = 0,

    /// <summary>In a fresh temporary copy of the allowed root (build output and test results never touch the original).</summary>
    IsolatedCopy = 1
}

/// <summary>One command for <see cref="ISandboxedCommandRunner"/>: a program and its arguments, never a shell line.</summary>
public sealed record SandboxedCommandRequest
{
    /// <summary>The program, by name (resolved to an .exe on PATH) or full path; must be in <see cref="AllowedExecutables"/>.</summary>
    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The folder to run in; must be inside one of <see cref="AllowedRoots"/>.</summary>
    public required string WorkingDirectory { get; init; }

    public required IReadOnlyList<string> AllowedRoots { get; init; }

    /// <summary>Program names without extension (case-insensitive), e.g. dotnet, git.</summary>
    public required IReadOnlyList<string> AllowedExecutables { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Characters of output kept (the start and the end; the middle is cut).</summary>
    public int MaxOutputCharacters { get; init; } = 12_000;

    public SandboxIsolation Isolation { get; init; } = SandboxIsolation.InPlace;

    /// <summary>Keep the isolated copy after the run (the caller reads test results from it and deletes it).</summary>
    public bool KeepIsolatedCopy { get; init; }

    /// <summary>Variables added over the scrubbed environment (only a small allowlist of the user's variables is passed on).</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Receives each output line while the command runs (must be quick and must not throw); null for none.</summary>
    public Action<string>? OutputLine { get; init; }

    /// <summary>Who asks, for logs ("MCP repo command", "validation badge").</summary>
    public string Requester { get; init; } = "Maswadda";
}

/// <summary>How a sandboxed command ended.</summary>
public sealed record SandboxedCommandResult(
    int? ExitCode,
    bool TimedOut,
    bool Refused,
    string Output,
    TimeSpan Duration,
    string RanIn,
    string? IsolatedCopy)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Refused;
}

/// <summary>
/// The one execution component for commands Maswadda runs on the user's behalf (MCP repo command, validation badges):
/// allowlisted executable + arguments without a shell, working folder restricted to allowed roots (optionally an
/// isolated temporary copy), timeout, output cap, scrubbed environment, and a job object that ends the whole process tree.
/// </summary>
public interface ISandboxedCommandRunner
{
    Task<SandboxedCommandResult> RunAsync(SandboxedCommandRequest request, CancellationToken ct = default);
}
