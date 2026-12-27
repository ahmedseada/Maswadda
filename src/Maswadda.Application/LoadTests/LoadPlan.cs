namespace Maswadda.Application.LoadTests;

public enum LoadMode
{
    /// <summary>A fixed number of requests, some at the same time.</summary>
    Load = 0,

    /// <summary>More and more at the same time, until it slows down or fails.</summary>
    Stress = 1,

    /// <summary>The same several times, to compare.</summary>
    Benchmark = 2
}

/// <summary>What a test may do at most. Every way to make one keeps the limits.</summary>
public sealed record LoadPlan
{
    public const int MaxRequests = 10_000;
    public const int MaxAtOnce = 200;
    public const int MaxSeconds = 300;

    /// <summary>Each start of a command is a program or more on the user's own PC.</summary>
    public const int MaxCommands = 1_000;
    public const int MaxCommandsAtOnce = 32;

    private readonly IReadOnlyList<int>? _each;

    private static readonly int[] StressSteps = [1, 2, 5, 10, 20, 50, 100, 200];

    private LoadPlan(LoadMode mode, bool isCommand, int targets, int seconds, IReadOnlyList<int>? each)
    {
        _each = each;
        Mode = mode;
        IsCommand = isCommand;
        Targets = targets;
        Limit = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, MaxSeconds));
    }

    public LoadMode Mode { get; }

    public bool IsCommand { get; }

    /// <summary>A target is a chain: the numbers here are whole runs of it, and one run sends several requests.</summary>
    public bool IsChain => _each is not null;

    /// <summary>Two in a comparison, else one.</summary>
    public int Targets { get; }

    public TimeSpan Limit { get; }

    /// <summary>Of one run.</summary>
    public int Requests { get; private init; }

    public int AtOnce { get; private init; }

    public int Runs { get; private init; } = 1;

    /// <summary>Sent before measuring, for each target: the first requests are slower than all later ones.</summary>
    public int WarmUp { get; private init; }

    /// <summary>How many at the same time, step by step.</summary>
    public IReadOnlyList<int> Steps { get; private init; } = [];

    /// <summary>The most requests that this test measures and warms up with; of a chain, the most runs.</summary>
    public int Total => Mode == LoadMode.Stress ? WarmUp + Steps.Sum(StepRequests) : Targets * (WarmUp + (Runs * Requests));

    /// <summary>The most requests that go out, for all targets.</summary>
    public int MostSent => Enumerable.Range(0, Targets).Sum(MostSentTo);

    /// <summary>
    /// The most requests that go out to one target: its runs with every step, row and try. It never passes <see cref="MaxRequests"/>;
    /// a chain that needs more is ended there.
    /// </summary>
    public int MostSentTo(int target) => (int)Math.Min((long)Total / Targets * Each(target), MaxRequests / Targets);

    /// <param name="each">With a chain among the targets: the most requests of one run for each target, 1 for one that is no chain.</param>
    public static LoadPlan Load(int requests, int atOnce, int seconds, bool isCommand = false, IReadOnlyList<int>? each = null)
    {
        int count = Math.Clamp(requests, 1, Most(isCommand, 1, each));
        return new LoadPlan(LoadMode.Load, isCommand, 1, seconds, each) { Requests = count, AtOnce = Math.Clamp(atOnce, 1, Math.Min(count, MostAtOnce(isCommand))) };
    }

    public static LoadPlan Stress(int upTo, int seconds, bool isCommand = false, IReadOnlyList<int>? each = null)
    {
        int most = Math.Clamp(upTo, 1, MostAtOnce(isCommand));
        var plan = new LoadPlan(LoadMode.Stress, isCommand, 1, seconds, each) { WarmUp = 2, AtOnce = most, Steps = [.. StressSteps.Where(s => s < most), most] };
        while (plan.Steps.Count > 1 && plan.Total > Most(isCommand, 1, each))
        {
            plan = plan with { AtOnce = plan.Steps[^2], Steps = [.. plan.Steps.SkipLast(1)] };
        }

        return plan;
    }

    public static LoadPlan Benchmark(int requests, int atOnce, int runs, int seconds, bool isCommand = false, bool isComparison = false, IReadOnlyList<int>? each = null)
    {
        int targets = isComparison ? 2 : 1;
        int times = Math.Clamp(runs, LoadComparison.MinRuns, LoadComparison.MaxRuns);
        int room = Math.Max(times + 1, Most(isCommand, targets, each)); // of a chain that sends too much, the last runs are cut off
        int together = Math.Clamp(atOnce, 1, Math.Min(MostAtOnce(isCommand), room / (times + 1)));
        int count = Math.Clamp(requests, together, (room - together) / times);
        int warmUp = Math.Clamp(count / 10, together, Math.Max(together, room - (times * count)));
        return new LoadPlan(LoadMode.Benchmark, isCommand, targets, seconds, each) { Requests = count, AtOnce = together, Runs = times, WarmUp = warmUp };
    }

    /// <summary>Ten rounds of a step, so that its typical time is not chance.</summary>
    public int StepRequests(int atOnce) => IsCommand ? Math.Max(10, atOnce * 3) : Math.Max(20, atOnce * 10);

    private int Each(int target) => _each is null ? 1 : Math.Max(1, _each[target]);

    /// <summary>For each target. A chain gets so few runs that all their requests fit in the limit.</summary>
    private static int Most(bool isCommand, int targets, IReadOnlyList<int>? each) =>
        Math.Min((isCommand ? MaxCommands : MaxRequests) / targets, Math.Max(1, MaxRequests / targets / Math.Max(1, each?.Max() ?? 1)));

    private static int MostAtOnce(bool isCommand) => isCommand ? MaxCommandsAtOnce : MaxAtOnce;
}
