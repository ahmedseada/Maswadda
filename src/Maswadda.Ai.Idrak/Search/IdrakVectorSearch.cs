using Idrak.Abstraction.Retrieval;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Search;

/// <summary><see cref="IVectorSearchPort"/> on Idrak's exact <see cref="VectorIndex"/> (cosine).</summary>
public sealed class IdrakVectorSearch : IVectorSearchPort
{
    public IReadOnlyList<ScoredIndex> Search(float[] query, IReadOnlyList<float[]> vectors, int top)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(vectors);
        if (vectors.Count == 0)
        {
            return [];
        }

        var index = new VectorIndex(query.Length, VectorMetric.Cosine);
        index.AddRange(vectors);
        return [.. index.Search(query, top).Select(h => new ScoredIndex(h.Id, h.Score))];
    }
}
