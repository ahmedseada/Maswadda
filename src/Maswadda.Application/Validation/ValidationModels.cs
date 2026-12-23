using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Validation;

/// <summary>Build/test ecosystems the validator knows how to detect and run.</summary>
public enum ValidationEcosystem
{
    Unknown = 0,
    DotNet = 1,
    Python = 2,
    Node = 3,
    Rust = 4,
    Go = 5
}

/// <summary>Outcome of a validation run (persisted as an integer: never renumber).</summary>
public enum ValidationStatus
{
    NotRun = 0,
    Passed = 1,
    Failed = 2,
    TimedOut = 3,
    CouldNotRun = 4,
    Cancelled = 5
}

/// <summary>How a step's results are read.</summary>
public enum ValidationResultFormat
{
    /// <summary>Exit code plus diagnostics parsed from the output.</summary>
    Output = 0,
    Trx = 1,
    JUnit = 2
}

/// <summary>One failing test or build error, with an optional source location in the user's folder.</summary>
public sealed record TestFailure(string Name, string Message, string? FilePath = null, int? Line = null, string? Details = null)
{
    /// <summary>"File.cs:12" for links; null when there is no location.</summary>
    [JsonIgnore]
    public string? LocationText => FilePath is null && Line is null
        ? null
        : FilePath is null ? $"line {Line}" : Line is null ? Path.GetFileName(FilePath) : $"{Path.GetFileName(FilePath)}:{Line}";
}

/// <summary>Test counts of a run.</summary>
public sealed record TestTotals(int Total, int Passed, int Failed, int Skipped)
{
    public static TestTotals Empty { get; } = new(0, 0, 0, 0);

    public TestTotals Add(TestTotals other) =>
        new(Total + other.Total, Passed + other.Passed, Failed + other.Failed, Skipped + other.Skipped);
}

/// <summary>Parsed results of a step (TRX, JUnit or output).</summary>
public sealed record TestReport(TestTotals Totals, IReadOnlyList<TestFailure> Failures, TimeSpan? Duration = null)
{
    public static TestReport Empty { get; } = new(TestTotals.Empty, []);

    public TestReport Merge(TestReport other) =>
        new(Totals.Add(other.Totals), [.. Failures, .. other.Failures],
            Duration is null && other.Duration is null ? null : (Duration ?? TimeSpan.Zero) + (other.Duration ?? TimeSpan.Zero));
}

/// <summary>The stored outcome of one validation run (badge + panel + failure card).</summary>
public sealed record ValidationResult
{
    public ValidationStatus Status { get; init; }
    public ValidationEcosystem Ecosystem { get; init; }

    /// <summary>The folder (or "C# snippet") that was validated.</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>Commands as shown to the user, e.g. "dotnet build App.slnx → dotnet test App.slnx".</summary>
    public string Command { get; init; } = string.Empty;

    public TestTotals Totals { get; init; } = TestTotals.Empty;
    public IReadOnlyList<TestFailure> Failures { get; init; } = [];

    /// <summary>True when the failures are build/compile errors rather than failing tests.</summary>
    public bool BuildFailed { get; init; }

    /// <summary>True when the project built but had no tests (badge reads "builds").</summary>
    public bool BuildOnly { get; init; }

    /// <summary>Why the run could not start or finish (⚠ / ⏱ / cancelled).</summary>
    public string? Reason { get; init; }

    public int? ExitCode { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>The newest part of the output (capped) for the panel after a restart.</summary>
    public string OutputTail { get; init; } = string.Empty;

    /// <summary>Notes such as "uncommitted changes could not be applied".</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public static ValidationResult CouldNotRun(string target, string reason, DateTimeOffset startedAt) => new()
    {
        Status = ValidationStatus.CouldNotRun,
        Target = target,
        Reason = reason,
        StartedAt = startedAt
    };
}

/// <summary>Severity of a badge, mapped to theme colours by the view.</summary>
public enum ValidationBadgeTone
{
    Neutral = 0,
    Success = 1,
    Danger = 2,
    Warning = 3,
    Running = 4
}

/// <summary>Text of the card badge and its tooltip, derived from a result.</summary>
public sealed record ValidationBadge(string Glyph, string Text, string ToolTip, ValidationBadgeTone Tone)
{
    public static ValidationBadge Running(string? command) =>
        new("◌", "testing…", $"Running in a sandbox: {command}", ValidationBadgeTone.Running);

    public static ValidationBadge From(ValidationResult result)
    {
        string when = result.StartedAt == default ? string.Empty : $" · {result.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
        string duration = result.Duration > TimeSpan.Zero ? $" · {FormatDuration(result.Duration)}" : string.Empty;
        string context = $"{result.Command}{duration}{when}".Trim(' ', '·');
        string Tip(string head) => string.IsNullOrWhiteSpace(context) ? head : $"{head}\n{context}\nClick to open the Validation panel.";

        switch (result.Status)
        {
            case ValidationStatus.Passed when result.BuildOnly:
                return new("✔", "builds", Tip("✔ Builds (no tests found)"), ValidationBadgeTone.Success);
            case ValidationStatus.Passed:
                return new("✔", $"{result.Totals.Passed} passing", Tip($"✔ {result.Totals.Passed} passing" + (result.Totals.Skipped > 0 ? $", {result.Totals.Skipped} skipped" : string.Empty)), ValidationBadgeTone.Success);
            case ValidationStatus.Failed when result.BuildFailed:
                int errors = Math.Max(1, result.Failures.Count);
                return new("✖", $"build: {errors} error{(errors == 1 ? string.Empty : "s")}", Tip($"✖ Build failed with {errors} error{(errors == 1 ? string.Empty : "s")}"), ValidationBadgeTone.Danger);
            case ValidationStatus.Failed:
                int failing = Math.Max(result.Totals.Failed, result.Failures.Count);
                return failing == 0
                    ? new("✖", "failed", Tip($"✖ Failed (exit code {result.ExitCode})"), ValidationBadgeTone.Danger)
                    : new("✖", $"{failing} failing", Tip($"✖ {failing} failing, {result.Totals.Passed} passing"), ValidationBadgeTone.Danger);
            case ValidationStatus.TimedOut:
                return new("⏱", "timed out", Tip($"⏱ Timed out{(result.Reason is null ? string.Empty : ": " + result.Reason)}"), ValidationBadgeTone.Warning);
            case ValidationStatus.Cancelled:
                return new("■", "cancelled", Tip("■ Cancelled"), ValidationBadgeTone.Neutral);
            case ValidationStatus.CouldNotRun:
                return new("⚠", "couldn't run", Tip($"⚠ Couldn't run: {result.Reason}"), ValidationBadgeTone.Warning);
            default:
                return new("·", "not run", "Not validated yet", ValidationBadgeTone.Neutral);
        }
    }

    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalSeconds < 60 ? $"{duration.TotalSeconds:0.0} s" : $"{(int)duration.TotalMinutes} min {duration.Seconds} s";
}

/// <summary>JSON settings for stored results and overrides (enums as names so old rows stay readable).</summary>
public static class ValidationJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json) =>
        string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}
