using Idrak.Abstraction.Generation;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Arena;

/// <summary>
/// The ONE shared metrics helper (<see cref="ITextMetricsPort"/>): exact match, word F1, WER and CER are Idrak's own
/// evaluation metrics (<see cref="TuningMetrics"/>: NFC-aware edit distances, SQuAD F1), never reimplemented here. Only
/// the code fill-in-the-middle matches, which Idrak lacks, are written here.
/// </summary>
public sealed class IdrakTextMetrics : ITextMetricsPort
{
    private static readonly IReadOnlySet<string> IdrakMetrics = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ArenaMetricNames.ExactMatch,
        ArenaMetricNames.WordF1,
        ArenaMetricNames.WordErrorRate,
        ArenaMetricNames.CharacterErrorRate
    };

    /// <inheritdoc />
    public bool IsAvailable(string metric) =>
        !string.IsNullOrWhiteSpace(metric)
        && (IdrakMetrics.Contains(metric) && TuningMetrics.Names.Contains(metric, StringComparer.OrdinalIgnoreCase)
            || string.Equals(metric, ArenaMetricNames.FimExact, StringComparison.OrdinalIgnoreCase)
            || string.Equals(metric, ArenaMetricNames.FimLinePrefix, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public MetricScore? Score(string metric, string answer, string reference)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            return null;
        }

        answer ??= string.Empty;
        reference ??= string.Empty;

        if (string.Equals(metric, ArenaMetricNames.FimExact, StringComparison.OrdinalIgnoreCase))
        {
            return new MetricScore(FimExact(answer, reference) ? 1 : 0, 1);
        }

        if (string.Equals(metric, ArenaMetricNames.FimLinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return FimLinePrefix(answer, reference);
        }

        if (!IdrakMetrics.Contains(metric))
        {
            return null;
        }

        TuningScore score = TuningMetrics.Of(metric).Score(answer, reference);
        return new MetricScore(score.Numerator, score.Denominator);
    }

    /// <summary>Whether Idrak scores <paramref name="metric"/> lower-is-better (null when Idrak has no such metric).</summary>
    public static bool? IdrakLowerIsBetter(string metric) =>
        TuningMetrics.Names.Contains(metric, StringComparer.OrdinalIgnoreCase) ? TuningMetrics.Of(metric).LowerIsBetter : null;

    /// <summary>The completion equals the held-out lines, comparing line by line with each line's outer white space ignored.</summary>
    internal static bool FimExact(string completion, string heldOut)
    {
        List<string> expected = CodeLines(heldOut);
        List<string> actual = CodeLines(completion);
        return expected.Count == actual.Count && expected.SequenceEqual(actual, StringComparer.Ordinal);
    }

    /// <summary>
    /// The held-out lines reproduced, in order, from the start of the completion, out of the held-out lines (a completion
    /// that goes on past them still scores 1).
    /// </summary>
    internal static MetricScore FimLinePrefix(string completion, string heldOut)
    {
        List<string> expected = CodeLines(heldOut);
        List<string> actual = CodeLines(completion);
        int matched = 0;
        while (matched < expected.Count && matched < actual.Count && string.Equals(expected[matched], actual[matched], StringComparison.Ordinal))
        {
            matched++;
        }

        return new MetricScore(matched, expected.Count);
    }

    // Lines with outer white space trimmed, blank lines at either end dropped.
    private static List<string> CodeLines(string text)
    {
        List<string> lines = [.. text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim())];
        while (lines.Count > 0 && lines[0].Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }
}
