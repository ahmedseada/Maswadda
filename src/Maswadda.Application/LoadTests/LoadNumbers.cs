namespace Maswadda.Application.LoadTests;

/// <summary>Why requests failed: a word of Maswadda's own, never what a server or a program said.</summary>
public sealed record LoadFailure(string Reason, int Count);

/// <summary>The numbers of one measurement. The times are those of the requests that did not fail.</summary>
/// <param name="Count">All that got an answer or failed; those that were cut off by Stop or the time limit do not count.</param>
/// <param name="Typical">The median in milliseconds: half were faster.</param>
/// <param name="High">95 of 100 were at least this fast.</param>
/// <param name="Seconds">From the first request to the last answer.</param>
public sealed record LoadNumbers(int Count, int Failed, double Typical, double High, double Slowest, double PerSecond, double Seconds, IReadOnlyList<LoadFailure> Reasons)
{
    public const int MaxReasons = 8;

    public static readonly LoadNumbers None = new(0, 0, 0, 0, 0, 0, 0, []);

    public int Good => Count - Failed;

    /// <param name="times">Milliseconds of those that did not fail, in any order.</param>
    public static LoadNumbers From(IEnumerable<double> times, IEnumerable<string> failures, double seconds)
    {
        double[] sorted = [.. times.Order()];
        List<LoadFailure> reasons = [.. failures.GroupBy(f => f).Select(g => new LoadFailure(g.Key, g.Count())).OrderByDescending(f => f.Count).ThenBy(f => f.Reason, StringComparer.Ordinal)];
        int failed = reasons.Sum(r => r.Count);
        if (reasons.Count > MaxReasons)
        {
            reasons = [.. reasons.Take(MaxReasons - 1), new LoadFailure("Other", reasons.Skip(MaxReasons - 1).Sum(r => r.Count))];
        }

        int count = sorted.Length + failed;
        return new LoadNumbers(count, failed, Median(sorted), Percentile(sorted, 95), sorted.Length == 0 ? 0 : sorted[^1], seconds > 0 ? count / seconds : 0, seconds, reasons);
    }

    /// <summary>The middle value, or the mean of the two in the middle; 0 without values.</summary>
    public static double Median(IReadOnlyList<double> sorted)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        int middle = sorted.Count / 2;
        return sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The smallest measured value that at least <paramref name="percent"/> of 100 do not exceed (nearest rank).</summary>
    public static double Percentile(IReadOnlyList<double> sorted, int percent)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        return sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)(((long)sorted.Count * percent + 99) / 100), 1, sorted.Count) - 1];
    }

    /// <summary>Stored numbers can come from anywhere: this gives them values that can be shown.</summary>
    public static LoadNumbers Clean(LoadNumbers? stored)
    {
        if (stored is null)
        {
            return None;
        }

        int count = Math.Clamp(stored.Count, 0, LoadPlan.MaxRequests);
        return new LoadNumbers(count, Math.Clamp(stored.Failed, 0, count), Number(stored.Typical), Number(stored.High), Number(stored.Slowest), Number(stored.PerSecond), Number(stored.Seconds),
            [.. (stored.Reasons ?? []).Where(r => r is not null).Take(MaxReasons).Select(r => new LoadFailure(Calendar.OutsideText.Clean(r.Reason, 60), Math.Clamp(r.Count, 0, count)))]);
    }

    public static double Number(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1e9) : 0;
}

/// <summary>One step of a stress test.</summary>
public sealed record LoadStep(int AtOnce, LoadNumbers Numbers);

/// <summary>Why a stress test went no further.</summary>
public enum LoadBreak
{
    /// <summary>It held up to the last step, or the test was ended before.</summary>
    None = 0,

    /// <summary>More than <see cref="LoadStress.MaxFailed"/> failed, or there was no answer at all.</summary>
    Failed = 1,

    /// <summary>The typical time was <see cref="LoadStress.Slower"/> times that of the first step.</summary>
    Slow = 2
}

/// <summary>When a stress test has found the end.</summary>
public static class LoadStress
{
    public const double Slower = 3;

    /// <summary>A thirtieth of a millisecond more is three times slower too, and nobody feels it.</summary>
    public const double SlowerByAtLeast = 5;

    public const double MaxFailed = 0.05;

    public static LoadBreak Judge(LoadStep first, LoadStep step)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(step);
        LoadNumbers n = step.Numbers;
        return n.Good == 0 || n.Failed > n.Count * MaxFailed ? LoadBreak.Failed
            : n.Typical >= first.Numbers.Typical * Slower && n.Typical >= first.Numbers.Typical + SlowerByAtLeast ? LoadBreak.Slow
            : LoadBreak.None;
    }

    /// <summary>What ended the steps, and the most at the same time that was still good; 0 when none was.</summary>
    public static (LoadBreak Break, int GoodUpTo) Judge(IReadOnlyList<LoadStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        int good = 0;
        foreach (LoadStep step in steps)
        {
            if (Judge(steps[0], step) is not LoadBreak.None and var why)
            {
                return (why, good);
            }

            good = step.AtOnce;
        }

        return (LoadBreak.None, good);
    }
}
