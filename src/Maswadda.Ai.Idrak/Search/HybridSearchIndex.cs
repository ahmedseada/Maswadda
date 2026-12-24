using System.Globalization;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>One indexed card.</summary>
public sealed record SearchDocument(Guid ItemId, Guid BoardId, CanvasItemType ItemType, string Title, string Text);

/// <summary>
/// The card index behind <see cref="IHybridSearchPort"/>: cards split into overlapping passages by Idrak's
/// <see cref="Chunker"/>, in Idrak's <see cref="RetrievalIndex"/> with BM25 keywords and, when an embedder is given, embedding
/// vectors merged by reciprocal rank fusion (k = 60). A card is returned once, for its best passage. Cards are added,
/// changed and removed one at a time; the retrieval index is rebuilt lazily before the next search, and each passage's
/// vector is kept by its text, in memory and in <paramref name="file"/>, so only new text is embedded. Vector-only hits below
/// a similarity floor are dropped, so a query unrelated to every card returns nothing rather than the nearest noise. Not
/// thread-safe: the service serializes calls.
/// </summary>
/// <param name="file">Keeps the vectors between runs; null for memory only.</param>
/// <param name="passageWords">Words per passage; the default leaves room for 4 tokens a word (technical text; prose takes about 2) in
/// <see cref="LeasingEmbedder.MaxTokens"/>.</param>
/// <param name="passageOverlap">Words shared by neighbouring passages (a fifth, as in Idrak's own command).</param>
public sealed class HybridSearchIndex(SearchIndexFile? file = null, int passageWords = 60, int passageOverlap = 12)
{
    /// <summary>Reciprocal rank fusion's k.</summary>
    public const int FusionK = 60;

    /// <summary>Cosine similarity a vector-only hit needs (a paraphrase MiniLM puts unrelated text well below it).</summary>
    public const double VectorOnlyFloor = 0.25;

    /// <summary>
    /// Similarity (Idrak's cosine) a related card needs. Measured with the multilingual MiniLM on made-up English and Arabic
    /// cards (<c>RealModelRelatedCardsTests</c>, results in docs/MASWADDA-AI-FEATURES.md). Another embedding model can give
    /// unrelated texts a higher similarity: more cards then pass, and their order still tells the closest.
    /// </summary>
    public const double RelatedFloor = 0.40;

    private readonly Dictionary<Guid, SearchDocument> _documents = [];
    private readonly Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);
    private string? _vectorModel;
    private IReadOnlyList<Chunk>? _passages;
    private RetrievalIndex? _index;
    private string? _indexEmbedder;
    private IReadOnlyList<Chunk> _savedPassages = [];
    private string? _savedModel;
    private bool _loaded;
    private bool _unsaved = true;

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
        Changed();
    }

    public bool Remove(Guid itemId)
    {
        bool removed = _documents.Remove(itemId);
        if (removed)
        {
            Changed();
        }

        return removed;
    }

    public int RemoveBoard(Guid boardId)
    {
        List<Guid> ids = [.. _documents.Values.Where(d => d.BoardId == boardId).Select(d => d.ItemId)];
        foreach (Guid id in ids)
        {
            _documents.Remove(id);
        }

        if (ids.Count > 0)
        {
            Changed();
        }

        return ids.Count;
    }

    /// <summary>The boards that have indexed cards.</summary>
    public IReadOnlyCollection<Guid> Boards => [.. _documents.Values.Select(d => d.BoardId).Distinct()];

    public bool Contains(Guid itemId) => _documents.ContainsKey(itemId);

    /// <summary>Vectors held (kept by text).</summary>
    public int CachedVectors => _vectors.Count;

    /// <summary>
    /// The best <paramref name="top"/> cards for <paramref name="query"/> (in <paramref name="boardId"/> when given):
    /// hybrid with <paramref name="embedder"/>, keyword-only without it.
    /// </summary>
    /// <param name="embedderId">Identifies the embedder's model (vectors of another model are not reused, saved ones included).</param>
    /// <param name="everyPassage">Lists every fitting passage of a card instead of only its best one.</param>
    public async Task<HybridSearchResult> SearchAsync(
        string query,
        int top,
        Guid? boardId,
        IEmbedder? embedder,
        string? embedderId,
        string? notice,
        CancellationToken ct,
        bool everyPassage = false)
    {
        HybridSearchMode mode = embedder is null ? HybridSearchMode.KeywordOnly : HybridSearchMode.Hybrid;
        if (string.IsNullOrWhiteSpace(query) || top <= 0 || _documents.Count == 0)
        {
            return new HybridSearchResult([], mode, notice);
        }

        await EnsureBuiltAsync(embedder, embedderId, ct).ConfigureAwait(false);

        // Every match is read: other boards' cards and further passages of a card already found are skipped below.
        int all = _index!.Chunks.Count;
        query = WithoutStopWords(query);
        IReadOnlyList<RetrievedChunk> hits = await _index.SearchAsync(query, all, ct).ConfigureAwait(false);
        Dictionary<string, double> similarity = [];
        if (embedder is not null && hits.Any(h => h.KeywordRank is null))
        {
            // The index embedded the query through the cache a moment ago: this reuses that vector.
            float[][] queryVector = await _index.Embedder!.EmbedAsync([query], ct).ConfigureAwait(false);
            similarity = (await _index.Store!.SearchAsync(queryVector[0], all, null, ct).ConfigureAwait(false)).ToDictionary(m => m.Id, m => m.Score);
        }

        var results = new List<HybridSearchHit>();
        var found = new HashSet<Guid>();
        foreach (RetrievedChunk hit in hits)
        {
            SearchDocument doc = _documents[Guid.Parse(hit.Chunk.DocumentId)];
            if (boardId is { } board && doc.BoardId != board)
            {
                continue;
            }

            if (hit.KeywordRank is null && similarity[hit.Chunk.Id.ToString(CultureInfo.InvariantCulture)] < VectorOnlyFloor)
            {
                continue;
            }

            if (!found.Add(doc.ItemId) && !everyPassage)
            {
                continue;
            }

            results.Add(new HybridSearchHit(doc.BoardId, doc.ItemId, doc.ItemType, doc.Title, Snippet(hit.Chunk.Text, query), hit.Score,
                hit.KeywordRank, hit.VectorRank)
            {
                Passage = hit.Chunk.Text,
                Place = doc.ItemType == CanvasItemType.Pdf ? PageOf(hit.Chunk, query) : null
            });
            if (results.Count >= top)
            {
                break;
            }
        }

        return new HybridSearchResult(results, mode, notice);
    }

    /// <summary>The <paramref name="top"/> cards closest to an indexed card, by their closest passages; empty for a card not in the index.</summary>
    public async Task<IReadOnlyList<RelatedCard>> RelatedAsync(Guid itemId, int top, Guid? boardId, IEmbedder embedder, string? embedderId, CancellationToken ct)
    {
        if (!_documents.ContainsKey(itemId))
        {
            return [];
        }

        await EnsureBuiltAsync(embedder, embedderId, ct).ConfigureAwait(false);
        return Closest(PassagesOf(itemId), Comparable(boardId), itemId, top, ct);
    }

    /// <summary>The <paramref name="top"/> cards closest to a text, by their closest passages.</summary>
    public async Task<IReadOnlyList<RelatedCard>> RelatedAsync(string text, int top, Guid? boardId, IEmbedder embedder, string? embedderId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || _documents.Count == 0)
        {
            return [];
        }

        await EnsureBuiltAsync(embedder, embedderId, ct).ConfigureAwait(false);
        IReadOnlyList<Chunk> passages = Chunker.Split([new Document("text", text)], ChunkUnit.Words, passageWords, passageOverlap);
        float[][] vectors = await embedder.EmbedAsync([.. passages.Select(p => p.Text)], ct).ConfigureAwait(false);
        return Closest(vectors, Comparable(boardId), null, top, ct);
    }

    /// <summary>The <paramref name="top"/> closest pairs of cards on one pad, by their closest passages.</summary>
    public async Task<IReadOnlyList<RelatedPair>> RelatedPairsAsync(Guid boardId, int top, IEmbedder embedder, string? embedderId, CancellationToken ct)
    {
        await EnsureBuiltAsync(embedder, embedderId, ct).ConfigureAwait(false);
        List<Chunk> candidates = Comparable(boardId);
        var pairs = new Dictionary<(Guid, Guid), double>();
        foreach (Guid id in candidates.Select(DocumentOf).Distinct())
        {
            foreach (RelatedCard other in Closest(PassagesOf(id), candidates, id, int.MaxValue, ct))
            {
                (Guid, Guid) pair = id.CompareTo(other.ItemId) < 0 ? (id, other.ItemId) : (other.ItemId, id);
                pairs[pair] = other.Score;
            }
        }

        return [.. pairs.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(top).Select(p => new RelatedPair(p.Key.Item1, p.Key.Item2, p.Value))];
    }

    private static Guid DocumentOf(Chunk passage) => Guid.Parse(passage.DocumentId);

    private float[][] PassagesOf(Guid itemId)
    {
        string id = itemId.ToString("D");
        return [.. Passages().Where(p => p.DocumentId == id).Select(p => _vectors[p.Text])];
    }

    // Frames and pad links hold a name, not a content.
    private List<Chunk> Comparable(Guid? boardId) =>
        [.. Passages().Where(p => _documents[DocumentOf(p)] is var d && (boardId is null || d.BoardId == boardId)
            && d.ItemType is not (CanvasItemType.Frame or CanvasItemType.SectionHeader or CanvasItemType.BoardPortal))];

    // Compares the vectors the index already holds, with Idrak's exact search: each card once, for its best passage.
    private List<RelatedCard> Closest(IReadOnlyList<float[]> queries, IReadOnlyList<Chunk> candidates, Guid? except, int top, CancellationToken ct)
    {
        if (queries.Count == 0 || candidates.Count == 0 || top <= 0)
        {
            return [];
        }

        var vectors = new VectorIndex(queries[0].Length, VectorMetric.Cosine);
        vectors.AddRange(candidates.Select(c => _vectors[c.Text]));
        var best = new Dictionary<Guid, (double Score, Chunk Passage)>();
        foreach (float[] query in queries)
        {
            ct.ThrowIfCancellationRequested();
            foreach (SearchHit hit in vectors.Search(query, candidates.Count).TakeWhile(h => h.Score >= RelatedFloor))
            {
                Guid id = DocumentOf(candidates[hit.Id]);
                if (id != except && (!best.TryGetValue(id, out (double Score, Chunk Passage) known) || hit.Score > known.Score))
                {
                    best[id] = (hit.Score, candidates[hit.Id]);
                }
            }
        }

        return [.. best.OrderByDescending(b => b.Value.Score).ThenBy(b => b.Key).Take(top).Select(b =>
        {
            SearchDocument d = _documents[b.Key];
            return new RelatedCard(d.BoardId, d.ItemId, d.ItemType, d.Title, Snippet(b.Value.Passage.Text, string.Empty), b.Value.Score);
        })];
    }

    /// <summary>
    /// Brings the file in line with the cards: the vectors of their present passages, and nothing of cards that were
    /// changed, deleted or made Secret. Writes only when something differs. Call it only when every card is loaded.
    /// </summary>
    public void Save()
    {
        if (file is null || !_unsaved)
        {
            return;
        }

        LoadSaved();
        List<Chunk> passages = [.. Passages().Where(p => _vectors.ContainsKey(p.Text)).Select((p, i) => p with { Id = i })];
        bool same = file.Exists == passages.Count > 0 && _savedModel == _vectorModel && _savedPassages.SequenceEqual(passages);
        if (!same && !file.Save(new SavedPassages(_vectorModel ?? string.Empty, passages, [.. passages.Select(p => _vectors[p.Text])])))
        {
            return;
        }

        (_savedPassages, _savedModel, _unsaved) = (passages, _vectorModel, false);
    }

    private void Changed()
    {
        _passages = null;
        _index = null;
        _unsaved = true;
    }

    private IReadOnlyList<Chunk> Passages() => _passages ??= Chunker.Split(
        _documents.Values.OrderBy(d => d.BoardId).ThenBy(d => d.ItemId).Select(d => new Document(d.ItemId.ToString("D"), FullText(d))),
        ChunkUnit.Words, passageWords, passageOverlap);

    // The vectors of the last run, read once and before any are made. Passages no card has any more are dropped at the next build.
    private void LoadSaved()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (file?.Load() is not { } saved)
        {
            return;
        }

        (_savedPassages, _savedModel, _vectorModel) = (saved.Passages, saved.Model, saved.Model);
        for (int i = 0; i < saved.Passages.Count; i++)
        {
            _vectors[saved.Passages[i].Text] = saved.Vectors[i];
        }
    }

    private async Task EnsureBuiltAsync(IEmbedder? embedder, string? embedderId, CancellationToken ct)
    {
        string? id = embedder is null ? null : embedderId ?? "embedder";
        if (_index is null || !string.Equals(_indexEmbedder, id, StringComparison.Ordinal))
        {
            await RebuildAsync(embedder, id, ct).ConfigureAwait(false);
        }
    }

    private async Task RebuildAsync(IEmbedder? embedder, string? id, CancellationToken ct)
    {
        IReadOnlyList<Chunk> passages = Passages();
        RetrievalIndexBuilder builder = RetrievalIndex.Create().Add(passages).Bm25();
        if (embedder is not null)
        {
            LoadSaved();
            if (!string.Equals(_vectorModel, id, StringComparison.Ordinal))
            {
                _vectors.Clear();
                _vectorModel = id;
            }

            // Every passage is ranked, so the passages of one long card cannot crowd out the other cards.
            builder = builder.Embeddings(new CachingEmbedder(embedder, _vectors), batchSize: 32).Fusion(FusionK, Math.Max(50, passages.Count));
        }

        _index = await builder.BuildAsync(ct).ConfigureAwait(false);
        _indexEmbedder = id;
        if (embedder is null)
        {
            return;
        }

        _unsaved = true;

        // Drop vectors of texts no card has any more.
        HashSet<string> live = [.. passages.Select(p => p.Text)];
        foreach (string stale in _vectors.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _vectors.Remove(stale);
        }
    }

    // The page of a PDF a passage was found on: the last page mark before the match (the middle of the passage when it was
    // found by meaning), in the passage or in one before it.
    private string? PageOf(Chunk passage, string query)
    {
        int match = FirstMatch(passage.Text, query);
        string? page = PdfCardText.LabelAt(passage.Text, match >= 0 ? match : passage.Text.Length / 2);
        for (int i = passage.Id - 1; page is null && i >= 0 && _index!.Chunks[i].DocumentId == passage.DocumentId; i--)
        {
            page = PdfCardText.LabelAt(_index.Chunks[i].Text, int.MaxValue);
        }

        return page;
    }

    private static string FullText(SearchDocument d) =>
        string.IsNullOrWhiteSpace(d.Title) || d.Text.StartsWith(d.Title, StringComparison.Ordinal) ? d.Text : d.Title + "\n" + d.Text;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "for", "from", "in", "into", "is", "it", "of", "on", "or", "the", "to", "with",
        "what", "when", "where", "who", "why", "how", "which", "did", "do", "does", "was", "were", "we", "i", "you", "our", "my", "about",
        "ما", "ماذا", "متى", "أين", "لماذا", "كيف", "هل", "كم",
        "في", "من", "على", "إلى", "الى", "عن", "و", "أو", "ثم", "هذا", "هذه", "التي", "الذي", "مع"
    };

    /// <summary>
    /// The query without common English and Arabic stop-words and question words (they would rank a card for "in" or "في" alone
    /// in the BM25 half); the query itself when it is only stop-words.
    /// </summary>
    public static string WithoutStopWords(string query)
    {
        string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string[] kept = [.. words.Where(w => !StopWords.Contains(w.Trim('?', '؟')))];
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

        int at = FirstMatch(flat, query);
        if (at < 0)
        {
            return flat[..137] + "…";
        }

        int start = Math.Max(0, at - 50);
        int length = Math.Min(140, flat.Length - start);
        return (start > 0 ? "…" : string.Empty) + flat.Substring(start, length) + (start + length < flat.Length ? "…" : string.Empty);
    }

    private static int FirstMatch(string text, string query) =>
        query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 2)
            .Select(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).FirstOrDefault(i => i >= 0, -1);

    // Returns cached vectors for texts already embedded by the same model and embeds only the rest.
    private sealed class CachingEmbedder(IEmbedder inner, Dictionary<string, float[]> cache) : IEmbedder
    {
        public async ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            var result = new float[texts.Count][];
            var missing = new List<int>();
            for (int i = 0; i < texts.Count; i++)
            {
                if (cache.TryGetValue(texts[i], out float[]? vector))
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
                    cache[texts[missing[k]]] = fresh[k];
                }
            }

            return result;
        }
    }
}
