namespace Maswadda.Application.LoadTests;

public enum LoadVerdict
{
    /// <summary>Too close to tell apart.</summary>
    Same = 0,
    Faster = 1,
    Slower = 2
}

/// <summary>
/// Compares the typical times of two sets of runs with the rank test of Mann and Whitney, which asks only how often a run of one is
/// faster than a run of the other: a single slow run does not decide. Two sets differ when chance alone would order them like this
/// in less than 5 of 100 cases, and by at least <see cref="MinDifference"/>.
/// </summary>
/// <param name="Factor">The typical time of the second, divided by that of the first.</param>
public sealed record LoadComparison(LoadVerdict Verdict, double Factor, double Chance)
{
    /// <summary>Of fewer runs even a clear difference can be chance.</summary>
    public const int MinRuns = 5;
    public const int MaxRuns = 20;
    public const double MaxChance = 0.05;
    public const double MinDifference = 0.02;

    /// <summary>How <paramref name="second"/> is against <paramref name="first"/>; null when there are too few runs.</summary>
    public static LoadComparison? Of(IReadOnlyList<double> first, IReadOnlyList<double> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        (double a, double b) = (LoadNumbers.Median([.. first.Order()]), LoadNumbers.Median([.. second.Order()]));
        if (first.Count < MinRuns || second.Count < MinRuns || first.Count > MaxRuns || second.Count > MaxRuns || a <= 0 || b <= 0)
        {
            return null;
        }

        double factor = b / a;
        double chance = ChanceOf(first, second);
        LoadVerdict verdict = chance >= MaxChance || Math.Abs(factor - 1) < MinDifference ? LoadVerdict.Same : factor < 1 ? LoadVerdict.Faster : LoadVerdict.Slower;
        return new LoadComparison(verdict, factor, chance);
    }

    /// <summary>The exact two-sided p of the rank test. Equal values count as half a win each and are rounded towards "the same".</summary>
    public static double ChanceOf(IReadOnlyList<double> first, IReadOnlyList<double> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        double wins = first.Sum(a => second.Sum(b => b < a ? 1 : b > a ? 0 : 0.5));
        int pairs = first.Count * second.Count;
        int fewest = (int)Math.Ceiling(Math.Min(wins, pairs - wins));

        // ways[m, n][u]: in how many orders of m and n values exactly u pairs are won. The largest value is one of the m and wins
        // against all n, or it is one of the n and wins nothing.
        var ways = new double[first.Count + 1, second.Count + 1][];
        for (int m = 0; m <= first.Count; m++)
        {
            for (int n = 0; n <= second.Count; n++)
            {
                ways[m, n] = new double[pairs + 1];
                for (int u = 0; u <= pairs; u++)
                {
                    ways[m, n][u] = m == 0 || n == 0 ? (u == 0 ? 1 : 0) : (u >= n ? ways[m - 1, n][u - n] : 0) + ways[m, n - 1][u];
                }
            }
        }

        double[] orders = ways[first.Count, second.Count];
        return Math.Min(1, 2 * orders.Take(fewest + 1).Sum() / orders.Sum());
    }
}
