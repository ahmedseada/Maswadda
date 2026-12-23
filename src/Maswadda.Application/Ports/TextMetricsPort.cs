using Maswadda.Application.Arena;

namespace Maswadda.Application.Ports;

/// <summary>
/// Scores generated text against a reference: Idrak's evaluation metrics (exact match, word F1, word and character error
/// rate) plus the few Idrak lacks (code fill-in-the-middle matches). The ONE shared metrics helper: the model arena
/// (L4.10) uses it, and so can any other grader (e.g. the oral flashcard quiz, L4.13).
/// </summary>
public interface ITextMetricsPort
{
    /// <summary>Whether <paramref name="metric"/> is known.</summary>
    bool IsAvailable(string metric);

    /// <summary>
    /// The score of <paramref name="answer"/> against <paramref name="reference"/> by <paramref name="metric"/>
    /// (<see cref="ArenaMetricNames"/>); null when the metric is unknown or unavailable.
    /// </summary>
    MetricScore? Score(string metric, string answer, string reference);
}
