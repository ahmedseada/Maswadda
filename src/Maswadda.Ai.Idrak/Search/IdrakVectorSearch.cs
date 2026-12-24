using Idrak.Abstraction.Retrieval;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Search;

/// <summary><see cref="IVectorSearchPort"/> on Idrak's exact <see cref="VectorIndex"/> (cosine).</summary>
public sealed class IdrakVectorSearch : IVectorSearchPort
{
    public Func<float[], int, IReadOnlyList<ScoredIndex>> Index(IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        if (vectors.Count == 0)
        {
            return (_, _) => [];
        }

        var index = new VectorIndex(vectors[0].Length, VectorMetric.Cosine);
        index.AddRange(vectors);
        return (query, top) => [.. index.Search(query, top).Select(h => new ScoredIndex(h.Id, h.Score))];
    }
}
