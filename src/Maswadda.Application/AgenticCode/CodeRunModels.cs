using System.Globalization;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;

namespace Maswadda.Application.AgenticCode;

/// <summary>What a worker did in one step.</summary>
public enum CodeStepKind
{
    Note = 0,
    Read = 1,
    Search = 2,
    Edit = 3,
    Command = 4,
    Test = 5
}

/// <summary>One line of the list of steps.</summary>
public sealed record CodeStep(CodeStepKind Kind, string Text)
{
    /// <summary>Longer text is cut: a step is one line, not a file.</summary>
    public const int MaxText = 200;

    public static CodeStep Of(CodeStepKind kind, string text)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return new CodeStep(kind, line.Length > MaxText ? line[..(MaxText - 1)] + "…" : line);
    }
}

public enum CodeRunPhase
{
    /// <summary>The safe copy is being made.</summary>
    Preparing = 0,

    /// <summary>The worker works.</summary>
    Working = 1,

    /// <summary>Maswadda reads the changes and runs the tests.</summary>
    Checking = 2,

    /// <summary>The changes wait for Apply or Discard.</summary>
    Ready = 3,

    /// <summary>Everything is in the user's folder and the safe copy is gone.</summary>
    Applied = 4,

    /// <summary>The safe copy is gone and the user's folder is as it was.</summary>
    Discarded = 5
}

/// <summary>A changed file, without its content.</summary>
public sealed record CodeFileSummary(string Path, StagedChangeKind Kind, int Added, int Removed)
{
    public string Counts => Kind switch
    {
        StagedChangeKind.Added => string.Create(CultureInfo.InvariantCulture, $"new, +{Added}"),
        StagedChangeKind.Deleted => "deleted",
        _ => string.Create(CultureInfo.InvariantCulture, $"+{Added} −{Removed}")
    };
}

/// <summary>What is stored of a run.</summary>
public sealed record CodeRunSummary
{
    /// <summary>Files named in a stored summary; <see cref="FileCount"/> has them all.</summary>
    public const int MaxFiles = 50;

    public CodeRunPhase Phase { get; init; }

    public string Worker { get; init; } = string.Empty;

    public int FileCount { get; init; }

    public IReadOnlyList<CodeFileSummary> Files { get; init; } = [];

    /// <summary>What the tests that Maswadda ran said, for example "Tests: 12 passing".</summary>
    public string Tests { get; init; } = string.Empty;

    public bool TestsFailed { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>For example "3 files changed · Tests: 12 passing · applied".</summary>
    public string Line => string.Join(" · ", new[]
    {
        FileCount switch { 0 => "Nothing changed", 1 => "1 file changed", _ => $"{FileCount.ToString("N0", CultureInfo.InvariantCulture)} files changed" },
        Tests,
        Phase switch { CodeRunPhase.Applied => "applied", CodeRunPhase.Discarded when FileCount > 0 => "discarded", CodeRunPhase.Ready when FileCount > 0 => "not applied", _ => string.Empty }
    }.Where(p => !string.IsNullOrEmpty(p)));

    public static CodeRunSummary Of(CodeRunPhase phase, string worker, IReadOnlyList<StagedFileDiff> files, ValidationResult? tests, IReadOnlyList<string> warnings) => new()
    {
        Phase = phase,
        Worker = worker,
        FileCount = files.Count,
        Files = [.. files.Take(MaxFiles).Select(f => new CodeFileSummary(f.RelativePath, f.Kind, f.Added, f.Removed))],
        Tests = TestLine(tests),
        TestsFailed = tests is { Status: ValidationStatus.Failed or ValidationStatus.TimedOut },
        Warnings = warnings
    };

    private static string TestLine(ValidationResult? tests) => tests switch
    {
        null => string.Empty,
        { Status: ValidationStatus.Cancelled } => "Tests stopped",
        { Status: ValidationStatus.CouldNotRun } => "Tests did not run: " + (tests.Reason ?? "no project was found"),
        { Status: ValidationStatus.TimedOut } => "Tests took too long",
        { Status: ValidationStatus.Passed, BuildOnly: true } => "It builds; there are no tests",
        { BuildFailed: true } => "It does not build",
        _ => "Tests: " + ValidationBadge.From(tests).Text
    };
}

/// <summary>What a run shows now.</summary>
/// <param name="Steps">The last steps, the newest last.</param>
/// <param name="TotalSteps">How many there were.</param>
/// <param name="Status">What happens now, or null.</param>
public sealed record CodeRunView(CodeRunPhase Phase, IReadOnlyList<CodeStep> Steps, long TotalSteps, string? Status, IReadOnlyList<StagedFileDiff> Files, CodeRunSummary? Summary, IReadOnlyList<string> TestFailures);

/// <summary>A run could not start or go on; the message says why, for the user.</summary>
public sealed class CodeRunException(string message) : Exception(message);

/// <summary>Who does the work in the safe copy. One is made for each run and lives until the run is applied, discarded or stopped.</summary>
public interface ICodeWorker : IDisposable
{
    /// <summary>For example "Claude Code".</summary>
    string Name { get; }

    /// <summary>The user says when its work is done; Maswadda cannot tell.</summary>
    bool EndsByUser { get; }

    /// <summary>It gets ready and has nothing to show yet, for example while a model loads.</summary>
    bool IsLoading => false;

    /// <summary>Why the last turn ended before the worker said that it is done, or null. It stands beside the result, where the steps no longer show.</summary>
    string? Unfinished => null;

    /// <summary>Works on <paramref name="prompt"/> in <paramref name="folder"/> until this turn is over. Another call goes on in the same conversation.</summary>
    /// <param name="step">Takes each step, on any thread.</param>
    /// <param name="status">Takes what the user should know now.</param>
    /// <exception cref="CodeRunException">It could not start.</exception>
    Task WorkAsync(string folder, string prompt, Action<CodeStep> step, Action<string> status, CancellationToken ct);

    /// <summary>Hands it a note while it works.</summary>
    /// <exception cref="CodeRunException">It cannot take one now.</exception>
    void Note(string text);

    /// <summary>The user says that the work is done.</summary>
    void Finish();
}
