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

    private static readonly int[] StressSteps = [1, 2, 5, 10, 20, 50, 100, 200];

    private LoadPlan(LoadMode mode, bool isCommand, int targets, int seconds)
    {
        Mode = mode;
        IsCommand = isCommand;
        Targets = targets;
        Limit = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, MaxSeconds));
    }

    public LoadMode Mode { get; }

    public bool IsCommand { get; }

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

    /// <summary>The most requests that this test sends.</summary>
    public int Total => Mode == LoadMode.Stress ? WarmUp + Steps.Sum(StepRequests) : Targets * (WarmUp + (Runs * Requests));

    public static LoadPlan Load(int requests, int atOnce, int seconds, bool isCommand = false)
    {
        int count = Math.Clamp(requests, 1, Most(isCommand));
        return new LoadPlan(LoadMode.Load, isCommand, 1, seconds) { Requests = count, AtOnce = Math.Clamp(atOnce, 1, Math.Min(count, MostAtOnce(isCommand))) };
    }

    public static LoadPlan Stress(int upTo, int seconds, bool isCommand = false)
    {
        int most = Math.Clamp(upTo, 1, MostAtOnce(isCommand));
        return new LoadPlan(LoadMode.Stress, isCommand, 1, seconds) { WarmUp = 2, AtOnce = most, Steps = [.. StressSteps.Where(s => s < most), most] };
    }

    public static LoadPlan Benchmark(int requests, int atOnce, int runs, int seconds, bool isCommand = false, bool isComparison = false)
    {
        int targets = isComparison ? 2 : 1;
        int times = Math.Clamp(runs, LoadComparison.MinRuns, LoadComparison.MaxRuns);
        int room = Most(isCommand) / targets;
        int together = Math.Clamp(atOnce, 1, Math.Min(MostAtOnce(isCommand), room / (times + 1)));
        int each = Math.Clamp(requests, together, (room - together) / times);
        int warmUp = Math.Clamp(each / 10, together, Math.Max(together, room - (times * each)));
        return new LoadPlan(LoadMode.Benchmark, isCommand, targets, seconds) { Requests = each, AtOnce = together, Runs = times, WarmUp = warmUp };
    }

    /// <summary>Ten rounds of a step, so that its typical time is not chance.</summary>
    public int StepRequests(int atOnce) => IsCommand ? Math.Max(10, atOnce * 3) : Math.Max(20, atOnce * 10);

    private static int Most(bool isCommand) => isCommand ? MaxCommands : MaxRequests;

    private static int MostAtOnce(bool isCommand) => isCommand ? MaxCommandsAtOnce : MaxAtOnce;
}
