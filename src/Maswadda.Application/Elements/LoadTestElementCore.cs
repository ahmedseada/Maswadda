using Maswadda.Application.Calendar;
using Maswadda.Application.LoadTests;

namespace Maswadda.Application.Elements;

/// <summary>What is measured: an address as written, or a card of the same pad.</summary>
public sealed record LoadTargetData
{
    /// <summary>With the names of variables and never their values.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>An API Request, Request Chain or Command card; it wins over the address.</summary>
    public Guid? Card { get; init; }

    public bool IsEmpty => Card is null && string.IsNullOrWhiteSpace(Address);
}

/// <summary>The numbers of a finished test.</summary>
/// <param name="Mark">Names what was measured and how, so that only the same is compared.</param>
/// <param name="Runs">Of a benchmark: the typical time of each run.</param>
/// <param name="Other">Of a comparison: the runs of the second target.</param>
public sealed record LoadResult(DateTimeOffset At, string Mark, LoadEnd End, LoadNumbers Numbers)
{
    public IReadOnlyList<LoadStep> Steps { get; init; } = [];

    public IReadOnlyList<double> Runs { get; init; } = [];

    public LoadNumbers? OtherNumbers { get; init; }

    public IReadOnlyList<double> OtherRuns { get; init; } = [];
}

/// <summary>Stored data of a Load Test card: numbers only, never an answer, a header or a value of a variable.</summary>
public sealed record LoadTestElementData
{
    public LoadMode Mode { get; init; }

    public LoadTargetData Target { get; init; } = new();

    /// <summary>The second target of a benchmark; null to compare with the last run.</summary>
    public LoadTargetData? Other { get; init; }

    public int Requests { get; init; } = 100;

    public int AtOnce { get; init; } = 10;

    /// <summary>Where a stress test ends at the latest.</summary>
    public int UpTo { get; init; } = LoadPlan.MaxAtOnce;

    public int Seconds { get; init; } = 60;

    public int Runs { get; init; } = LoadComparison.MinRuns;

    public LoadResult? Load { get; init; }

    public LoadResult? Stress { get; init; }

    public LoadResult? Benchmark { get; init; }

    /// <summary>The benchmark before <see cref="Benchmark"/>.</summary>
    public LoadResult? Before { get; init; }
}

/// <summary>What a Load Test card measures, its limits and its last numbers. Everything stored is brought into its limits when it is read.</summary>
public sealed class LoadTestElementCore : ElementCoreBase<LoadTestElementData>
{
    public const int MaxAddress = 4_000;

    private const int MaxSteps = 20;

    public LoadTestElementCore(LoadTestElementData? data = null)
        : base(Clean(data ?? new LoadTestElementData()))
    {
    }

    public static LoadTestElementCore Load(string? stored) => new(LoadData(stored, () => new LoadTestElementData()));

    public LoadResult? LastResult => Data.Mode switch
    {
        LoadMode.Load => Data.Load,
        LoadMode.Stress => Data.Stress,
        _ => Data.Benchmark
    };

    /// <summary>The last benchmark against the second target, or against the benchmark before when that measured the same.</summary>
    public LoadComparison? Comparison => Data.Benchmark is not { } last ? null
        : last.OtherNumbers is not null ? LoadComparison.Of(last.Runs, last.OtherRuns)
        : Data.Before is { } before && before.Mark == last.Mark ? LoadComparison.Of(before.Runs, last.Runs)
        : null;

    public void Set(LoadTestElementData data) => Data = Clean(data);

    /// <summary>Keeps the numbers of a test. A benchmark that did not finish does not take the place of one that did.</summary>
    public void Keep(LoadMode mode, LoadResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Set(mode switch
        {
            LoadMode.Load => Data with { Load = result },
            LoadMode.Stress => Data with { Stress = result },
            _ => Data with { Benchmark = result, Before = Data.Benchmark is { End: LoadEnd.Finished } finished ? finished : Data.Before }
        });
    }

    /// <summary>Nothing: addresses of servers are not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;

    private static LoadTestElementData Clean(LoadTestElementData data) => data with
    {
        Mode = Enum.IsDefined(data.Mode) ? data.Mode : LoadMode.Load,
        Target = Clean(data.Target) ?? new LoadTargetData(),
        Other = Clean(data.Other) is { IsEmpty: false } other ? other : null,
        Requests = Math.Clamp(data.Requests, 1, LoadPlan.MaxRequests),
        AtOnce = Math.Clamp(data.AtOnce, 1, LoadPlan.MaxAtOnce),
        UpTo = Math.Clamp(data.UpTo, 2, LoadPlan.MaxAtOnce),
        Seconds = Math.Clamp(data.Seconds, 1, LoadPlan.MaxSeconds),
        Runs = Math.Clamp(data.Runs, LoadComparison.MinRuns, LoadComparison.MaxRuns),
        Load = Clean(data.Load),
        Stress = Clean(data.Stress),
        Benchmark = Clean(data.Benchmark),
        Before = Clean(data.Before)
    };

    private static LoadTargetData? Clean(LoadTargetData? target) =>
        target is null ? null : target with { Address = (target.Address ?? string.Empty) is { Length: > MaxAddress } text ? text[..MaxAddress] : target.Address ?? string.Empty };

    private static LoadResult? Clean(LoadResult? result) => result is null ? null : result with
    {
        Mark = OutsideText.Clean(result.Mark, 64),
        End = Enum.IsDefined(result.End) ? result.End : LoadEnd.Finished,
        Numbers = LoadNumbers.Clean(result.Numbers),
        Steps = [.. (result.Steps ?? []).Where(s => s is not null).Take(MaxSteps).Select(s => new LoadStep(Math.Clamp(s.AtOnce, 1, LoadPlan.MaxAtOnce), LoadNumbers.Clean(s.Numbers)))],
        Runs = Times(result.Runs),
        OtherNumbers = result.OtherNumbers is null ? null : LoadNumbers.Clean(result.OtherNumbers),
        OtherRuns = Times(result.OtherRuns)
    };

    private static IReadOnlyList<double> Times(IReadOnlyList<double>? times) => [.. (times ?? []).Take(LoadComparison.MaxRuns).Select(LoadNumbers.Number)];
}
