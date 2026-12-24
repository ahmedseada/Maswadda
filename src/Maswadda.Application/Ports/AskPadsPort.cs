namespace Maswadda.Application.Ports;

/// <summary>One passage the answer was made from. <paramref name="Number"/> is its [n] in the answer.</summary>
public sealed record PadsAnswerSource(int Number, Guid BoardId, Guid ItemId, string Title, string Passage);

/// <summary>The answer to a question over every pad.</summary>
/// <param name="Text">The answer, or null when no card fits the question (no model was asked then).</param>
/// <param name="Cited">The sources the answer names, in the order it names them.</param>
/// <param name="Read">Every source the model was given.</param>
/// <param name="Notice">Why the search ran by keywords only, or null.</param>
public sealed record PadsAnswer(string? Text, IReadOnlyList<PadsAnswerSource> Cited, IReadOnlyList<PadsAnswerSource> Read, string? Notice);

/// <summary>Answers a question from the user's own cards, on every pad, and names the cards.</summary>
public interface IAskPadsPort
{
    /// <param name="preview">Gets the answer so far while it is written (empty: starting again).</param>
    Task<AiResult<PadsAnswer>> AskAsync(string question, IProgress<string>? preview = null, CancellationToken ct = default);
}
