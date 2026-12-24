using Idrak.Text.Retrieval;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Search;

/// <summary><see cref="IKeywordSearchPort"/> on Idrak's <see cref="Bm25Index"/>.</summary>
public sealed class IdrakKeywordSearch : IKeywordSearchPort
{
    public Func<string, int, IReadOnlyList<ScoredIndex>> Index(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var index = new Bm25Index(texts);
        return (query, top) => [.. index.Search(query, top).Select(h => new ScoredIndex(h.Id, h.Score))];
    }
}
