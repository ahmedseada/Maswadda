using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ports;

/// <summary>How a hybrid search ran.</summary>
public enum HybridSearchMode
{
    /// <summary>BM25 keywords only (no embedding model, or AI / search by meaning turned off).</summary>
    KeywordOnly = 0,

    /// <summary>BM25 keywords and embedding vectors merged with reciprocal rank fusion.</summary>
    Hybrid = 1
}

/// <summary>One card found by <see cref="IHybridSearchPort"/>.</summary>
/// <param name="KeywordRank">1-based rank in the keyword results, or null when the keywords did not find it.</param>
/// <param name="VectorRank">1-based rank in the meaning (vector) results, or null.</param>
/// <param name="Snippet">A short excerpt around the first query word found, or the start of the text.</param>
public sealed record HybridSearchHit(
    Guid BoardId,
    Guid ItemId,
    CanvasItemType ItemType,
    string Title,
    string Snippet,
    double Score,
    int? KeywordRank,
    int? VectorRank)
{
    /// <summary>The whole passage that was found, when the search keeps passages.</summary>
    public string Passage { get; init; } = string.Empty;
    /// <summary>Where in the card the match is ("page 3" of a PDF), or null.</summary>
    public string? Place { get; init; }
}

/// <summary>The hits, how the search ran, and a notice for the UI (e.g. "keyword search only: …"), or null.</summary>
public sealed record HybridSearchResult(IReadOnlyList<HybridSearchHit> Hits, HybridSearchMode Mode, string? Notice);

/// <summary>The index's state for status displays.</summary>
public sealed record HybridSearchStatus(int IndexedCards, HybridSearchMode Mode, string? EmbeddingModel, string? Notice, bool IsBuilding)
{
    /// <summary>Whether index updates are paused (by the user or the "keep the search index up to date" setting).</summary>
    public bool IsPaused { get; init; }

    /// <summary>Card changes waiting while paused.</summary>
    public int PendingChanges { get; init; }
}

/// <summary>
/// Search across every pad's cards: BM25 keywords plus a small multilingual embedder, merged with reciprocal rank fusion
/// (L3.08). The index follows card creation, edits and deletion incrementally; without an embedder it falls back to
/// keyword-only search and says so in <see cref="HybridSearchResult.Notice"/>.
/// </summary>
public interface IHybridSearchPort
{
    HybridSearchStatus Status { get; }

    /// <param name="boardId">Limit to one pad, or null for all pads.</param>
    Task<HybridSearchResult> SearchAsync(string query, int top = 20, Guid? boardId = null, CancellationToken ct = default);

    /// <summary>Rebuilds the whole index from the database (normally not needed: it follows card changes).</summary>
    Task RebuildAsync(CancellationToken ct = default);

    /// <summary>Stops applying card changes to the index (they wait) until <see cref="ResumeIndexing"/>.</summary>
    void PauseIndexing()
    {
    }

    /// <summary>Applies the waiting changes and follows card changes again.</summary>
    void ResumeIndexing()
    {
    }

    event Action<HybridSearchStatus>? StatusChanged;
}

/// <summary>A vector found by <see cref="IVectorSearchPort"/>: its position in the searched list and its cosine similarity.</summary>
public readonly record struct ScoredIndex(int Index, double Score);

/// <summary>Nearest-neighbour search over vectors made by one embedding model.</summary>
public interface IVectorSearchPort
{
    /// <summary>
    /// Indexes <paramref name="vectors"/> and returns their search: the vectors most similar to a query (at most the given
    /// number), best first (ties by position), each by its position in <paramref name="vectors"/>.
    /// </summary>
    Func<float[], int, IReadOnlyList<ScoredIndex>> Index(IReadOnlyList<float[]> vectors);
}

/// <summary>Keyword ranking of texts (BM25).</summary>
public interface IKeywordSearchPort
{
    /// <summary>
    /// Indexes <paramref name="texts"/> and returns their search: the best texts for a query (at most the given number), best
    /// first, each by its position in <paramref name="texts"/>; texts sharing no word with the query are left out.
    /// </summary>
    Func<string, int, IReadOnlyList<ScoredIndex>> Index(IReadOnlyList<string> texts);
}

/// <summary>Where the search index is kept between runs.</summary>
public sealed record SearchIndexLocation(string FilePath);
