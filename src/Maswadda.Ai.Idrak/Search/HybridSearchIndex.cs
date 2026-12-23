using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>One indexed card.</summary>
public sealed record SearchDocument(Guid ItemId, Guid BoardId, CanvasItemType ItemType, string Title, string Text);

/// <summary>
/// The card index behind <see cref="IHybridSearchPort"/>: Idrak's <see cref="RetrievalIndex"/> with BM25 keywords and, when
/// an embedder is given, embedding vectors merged by reciprocal rank fusion (k = 60). Cards are added, changed and
/// removed one at a time; the retrieval index is rebuilt lazily before the next search, and each card's vector is cached by
/// its text, so a change re-embeds only that card. Vector-only hits below a similarity floor are dropped, so a query
/// unrelated to every card returns nothing rather than the nearest noise. Not thread-safe: the service serializes calls.
/// </summary>
public sealed class HybridSearchIndex
{
    /// <summary>Reciprocal rank fusion's k.</summary>
    public const int FusionK = 60;

    /// <summary>Cosine similarity a vector-only hit needs (a paraphrase MiniLM puts unrelated text well below it).</summary>
    public const double VectorOnlyFloor = 0.25;

    private const int MaxChunkChars = 4000;

    private readonly Dictionary<Guid, SearchDocument> _documents = [];
    private readonly Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);
    private List<SearchDocument> _order = [];
    private RetrievalIndex? _index;
    private string? _indexEmbedder;
    private bool _dirty = true;

    public int Count => _documents.Count;

    /// <summary>Adds or replaces a card; a card without text is removed.</summary>
    public void Upsert(SearchDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(document.Text))
        {
            Remove(document.ItemId);
            return;
        }

        if (_documents.TryGetValue(document.ItemId, out SearchDocument? existing) && existing == document)
        {
            return;
        }

        _documents[document.ItemId] = document;
        _dirty = true;
    }

    public bool Remove(Guid itemId)
    {
        bool removed = _documents.Remove(itemId);
        _dirty |= removed;
        return removed;
    }

    public int RemoveBoard(Guid boardId)
    {
        List<Guid> ids = [.. _documents.Values.Where(d => d.BoardId == boardId).Select(d => d.ItemId)];
        foreach (Guid id in ids)
        {
            _documents.Remove(id);
        }

        _dirty |= ids.Count > 0;
        return ids.Count;
    }

    /// <summary>The boards that have indexed cards.</summary>
    public IReadOnlyCollection<Guid> Boards => [.. _documents.Values.Select(d => d.BoardId).Distinct()];

    public bool Contains(Guid itemId) => _documents.ContainsKey(itemId);

    /// <summary>Cards embedded so far (vectors cached by text).</summary>
    public int CachedVectors => _vectors.Count;

    /// <summary>
    /// The best <paramref name="top"/> cards for <paramref name="query"/> (in <paramref name="boardId"/> when given):
    /// hybrid with <paramref name="embedder"/>, keyword-only without it.
    /// </summary>
    /// <param name="embedderId">Identifies the embedder's model (vectors of another model are not reused).</param>
    public async Task<HybridSearchResult> SearchAsync(
        string query,
        int top,
        Guid? boardId,
        IEmbedder? embedder,
        string? embedderId,
        string? notice,
        CancellationToken ct)
    {
        HybridSearchMode mode = embedder is null ? HybridSearchMode.KeywordOnly : HybridSearchMode.Hybrid;
        if (string.IsNullOrWhiteSpace(query) || top <= 0 || _documents.Count == 0)
        {
            return new HybridSearchResult([], mode, notice);
        }

        string? id = embedder is null ? null : embedderId ?? "embedder";
        if (_dirty || _index is null || !string.Equals(_indexEmbedder, id, StringComparison.Ordinal))
        {
            await RebuildAsync(embedder, id, ct).ConfigureAwait(false);
        }

        int depth = Math.Min(_order.Count, Math.Max(top * 4, 50));
        query = WithoutStopWords(query);
        IReadOnlyList<RetrievedChunk> hits = await _index!.SearchAsync(query, depth, ct).ConfigureAwait(false);
        float[]? queryVector = null;
        if (embedder is not null && hits.Any(h => h.KeywordRank is null))
        {
            // The index embedded the query through the cache a moment ago: reuse that vector.
            queryVector = _vectors.TryGetValue(VectorKey(id!, query), out float[]? cached)
                ? cached
                : (await embedder.EmbedAsync([query], ct).ConfigureAwait(false))[0];
        }

        var results = new List<HybridSearchHit>();
        foreach (RetrievedChunk hit in hits)
        {
            SearchDocument doc = _order[hit.Chunk.Id];
            if (boardId is { } board && doc.BoardId != board)
            {
                continue;
            }

            if (hit.KeywordRank is null)
            {
                if (hit.VectorRank is null || queryVector is null || !_vectors.TryGetValue(VectorKey(id!, hit.Chunk.Text), out float[]? vector)
                    || Cosine(queryVector, vector) < VectorOnlyFloor)
                {
                    continue;
                }
            }
            else if (embedder is null && hit.Score <= 0)
            {
                continue;
            }

            results.Add(new HybridSearchHit(doc.BoardId, doc.ItemId, doc.ItemType, doc.Title, Snippet(doc.Text, query), hit.Score,
                hit.KeywordRank, hit.VectorRank));
            if (results.Count >= top)
            {
                break;
            }
        }

        return new HybridSearchResult(results, mode, notice);
    }

    private async Task RebuildAsync(IEmbedder? embedder, string? id, CancellationToken ct)
    {
        _order = [.. _documents.Values.OrderBy(d => d.BoardId).ThenBy(d => d.ItemId)];
        RetrievalIndexBuilder builder = RetrievalIndex.Create()
            .Add(_order.Select((d, i) => new Chunk(i, d.ItemId.ToString("D"), 0, ChunkText(d))))
            .Bm25();
        if (embedder is not null)
        {
            builder = builder.Embeddings(new CachingEmbedder(embedder, id!, _vectors), batchSize: 32).Fusion(FusionK, Math.Max(50, Math.Min(_order.Count, 200)));
        }

        _index = await builder.BuildAsync(ct).ConfigureAwait(false);
        _indexEmbedder = id;
        _dirty = false;

        // Drop vectors of texts no card has any more.
        if (id is not null)
        {
            HashSet<string> live = [.. _order.Select(d => VectorKey(id, ChunkText(d)))];
            foreach (string stale in _vectors.Keys.Where(k => !live.Contains(k)).ToList())
            {
                _vectors.Remove(stale);
            }
        }
    }

    private static string ChunkText(SearchDocument d)
    {
        string text = string.IsNullOrWhiteSpace(d.Title) || d.Text.StartsWith(d.Title, StringComparison.Ordinal) ? d.Text : d.Title + "\n" + d.Text;
        return text.Length <= MaxChunkChars ? text : text[..MaxChunkChars];
    }

    private static string VectorKey(string embedderId, string text) => embedderId + "\u0001" + text;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "for", "from", "in", "into", "is", "it", "of", "on", "or", "the", "to", "with",
        "في", "من", "على", "إلى", "الى", "عن", "و", "أو", "ثم", "هذا", "هذه", "التي", "الذي", "مع"
    };

    /// <summary>
    /// The query without common English and Arabic stop-words (they would rank a card for "in" or "في" alone in the BM25
    /// half); the query itself when it is only stop-words.
    /// </summary>
    public static string WithoutStopWords(string query)
    {
        string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string[] kept = [.. words.Where(w => !StopWords.Contains(w))];
        return kept.Length == 0 ? query : string.Join(' ', kept);
    }

    /// <summary>A short excerpt around the first query word found in <paramref name="text"/>, or its start.</summary>
    public static string Snippet(string text, string query)
    {
        string flat = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= 140)
        {
            return flat;
        }

        int at = -1;
        foreach (string word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2))
        {
            at = flat.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                break;
            }
        }

        if (at < 0)
        {
            return flat[..137] + "…";
        }

        int start = Math.Max(0, at - 50);
        int length = Math.Min(140, flat.Length - start);
        return (start > 0 ? "…" : string.Empty) + flat.Substring(start, length) + (start + length < flat.Length ? "…" : string.Empty);
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na <= 0 || nb <= 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    // Returns cached vectors for texts already embedded by the same model and embeds only the rest.
    private sealed class CachingEmbedder(IEmbedder inner, string embedderId, Dictionary<string, float[]> cache) : IEmbedder
    {
        public async ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            var result = new float[texts.Count][];
            var missing = new List<int>();
            for (int i = 0; i < texts.Count; i++)
            {
                if (cache.TryGetValue(VectorKey(embedderId, texts[i]), out float[]? vector))
                {
                    result[i] = vector;
                }
                else
                {
                    missing.Add(i);
                }
            }

            if (missing.Count > 0)
            {
                float[][] fresh = await inner.EmbedAsync([.. missing.Select(i => texts[i])], cancellationToken).ConfigureAwait(false);
                for (int k = 0; k < missing.Count; k++)
                {
                    result[missing[k]] = fresh[k];
                    cache[VectorKey(embedderId, texts[missing[k]])] = fresh[k];
                }
            }

            return result;
        }
    }
}
