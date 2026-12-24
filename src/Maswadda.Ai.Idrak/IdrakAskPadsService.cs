using Idrak.Text.Retrieval;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="IAskPadsPort"/>: the passages of the one card index (Idrak's <see cref="RetrievalIndex"/>, see
/// <see cref="HybridSearchIndex"/>) answered by Idrak's <see cref="Rag"/> pipeline, as in <see cref="IdrakCitedAnswerService"/>.
/// </summary>
public sealed class IdrakAskPadsService(IdrakAiContext ai, IdrakHybridSearchService search) : IdrakAiServiceBase(ai), IAskPadsPort
{
    private const int Passages = 6;

    /// <inheritdoc />
    public Task<AiResult<PadsAnswer>> AskAsync(string question, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return Task.FromResult(AiResult<PadsAnswer>.Fail("Type a question first."));
        }

        return RunAsync(AiFeatureId.AskPads, question, async run =>
        {
            run.Report(5, "Searching your pads");
            HybridSearchResult found = await search.SearchPassagesAsync(question, Passages, run.Token).ConfigureAwait(false);
            if (found.Hits.Count == 0)
            {
                return AiResult<PadsAnswer>.Ok(new PadsAnswer(null, [], [], found.Notice));
            }

            AnswerSource[] sources = [.. found.Hits.Select(h => new AnswerSource(string.IsNullOrWhiteSpace(h.Title) ? "Untitled" : h.Title, h.Passage))];
            return ToAnswer(await IdrakCitedAnswerService.AnswerAsync(this, run, question, sources, preview).ConfigureAwait(false), found);
        }, ct);
    }

    /// <summary>The pipeline's answer with its citations turned back into cards; an empty one is a failure.</summary>
    public static AiResult<PadsAnswer> ToAnswer(RagAnswer answer, HybridSearchResult found)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(found);
        if (string.IsNullOrWhiteSpace(answer.Text))
        {
            return AiResult<PadsAnswer>.Fail("The model returned an empty answer.");
        }

        PadsAnswerSource Card(int number)
        {
            HybridSearchHit hit = found.Hits[number - 1];
            return new PadsAnswerSource(number, hit.BoardId, hit.ItemId, hit.Title, hit.Passage);
        }

        return AiResult<PadsAnswer>.Ok(new PadsAnswer(
            answer.Text, [.. answer.Cited.Select(c => Card(c.Number))], [.. answer.Passages.Select(c => Card(c.Number))], found.Notice));
    }
}
