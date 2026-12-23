using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Models;
using Idrak.Text.Retrieval;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak semantic search service using <see cref="InMemoryVectorStore"/>, <see cref="IEmbedder"/>
/// (<see cref="TextEncoder"/> over a local BERT encoder when available, or deterministic n-gram hashing fallback),
/// and <see cref="Bm25Index"/> reciprocal-rank fusion over board items.
/// </summary>
public sealed class IdrakSemanticSearchService : ISemanticSearchPort, ITextEmbeddingPort
{
    private readonly ISettingsService _settingsService;
    private readonly ICanvasItemRepository _itemRepository;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakSemanticSearchService> _logger;

    private readonly ConcurrentDictionary<Guid, BoardIndexState> _boardIndexes = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _boardLocks = new();
    private readonly LocalNGramHashEmbedder _fallbackEmbedder = new(dimensions: 256);

    public IdrakSemanticSearchService(
        ISettingsService settingsService,
        ICanvasItemRepository itemRepository,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakSemanticSearchService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _itemRepository = itemRepository ?? throw new ArgumentNullException(nameof(itemRepository));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task IndexBoardAsync(Guid boardId, CancellationToken ct = default)
    {
        if (boardId == Guid.Empty)
        {
            return;
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableLocalRagSearch)
        {
            return;
        }

        SemaphoreSlim gate = _boardLocks.GetOrAdd(boardId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        using IOperationHandle op = _operations.Begin("Idrak Semantic Index", $"Board {boardId:D}", 10);
        try
        {
            IReadOnlyList<CanvasItem> items = await _itemRepository.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
            var indexable = items
                .Select(i => (Item: i, Text: BuildDocumentText(i)))
                .Where(x => !string.IsNullOrWhiteSpace(x.Text))
                .ToList();

            if (indexable.Count == 0)
            {
                _boardIndexes[boardId] = new BoardIndexState([], new InMemoryVectorStore(1), new Bm25Index([]), UsesNeuralEncoder: false);
                op.Complete("No indexable items");
                return;
            }

            op.Report(35, $"Embedding {indexable.Count} item(s)");
            List<string> texts = [.. indexable.Select(x => x.Text)];
            (IEmbedder embedder, bool isNeural) = await ResolveEmbedderAsync(ct).ConfigureAwait(false);
            float[][] vectors = await embedder.EmbedAsync(texts, ct).ConfigureAwait(false);
            int dimensions = vectors.Length > 0 ? vectors[0].Length : 1;

            var store = new InMemoryVectorStore(dimensions, VectorMetric.Cosine);
            var records = new VectorRecord[indexable.Count];
            var itemIds = new Guid[indexable.Count];
            for (int i = 0; i < indexable.Count; i++)
            {
                itemIds[i] = indexable[i].Item.Id;
                records[i] = new VectorRecord(
                    i.ToString(CultureInfo.InvariantCulture),
                    vectors[i],
                    new Dictionary<string, string>
                    {
                        ["itemId"] = indexable[i].Item.Id.ToString("D"),
                        ["type"] = indexable[i].Item.ItemType.ToString()
                    });
            }

            await store.UpsertAsync(records, ct).ConfigureAwait(false);
            var bm25 = new Bm25Index(texts);
            _boardIndexes[boardId] = new BoardIndexState(itemIds, store, bm25, isNeural);

            op.Complete($"Indexed {indexable.Count} item(s)");
        }
        catch (OperationCanceledException)
        {
            op.Fail("Indexing cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak IndexBoardAsync failed for board {BoardId}.", boardId);
            op.Fail(ex.Message, ex);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(
        Guid boardId,
        string query,
        int topK = 10,
        CancellationToken ct = default)
    {
        if (boardId == Guid.Empty || string.IsNullOrWhiteSpace(query) || topK <= 0)
        {
            return [];
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableLocalRagSearch)
        {
            return [];
        }

        try
        {
            if (!_boardIndexes.TryGetValue(boardId, out BoardIndexState? state))
            {
                await IndexBoardAsync(boardId, ct).ConfigureAwait(false);
                if (!_boardIndexes.TryGetValue(boardId, out state))
                {
                    return [];
                }
            }

            if (state.ItemIds.Length == 0)
            {
                return [];
            }

            (IEmbedder embedder, _) = await ResolveEmbedderAsync(ct, preferNeural: state.UsesNeuralEncoder).ConfigureAwait(false);
            float[][] queryVectors = await embedder.EmbedAsync([query], ct).ConfigureAwait(false);
            if (queryVectors.Length == 0 || queryVectors[0].Length != state.VectorStore.Dimensions)
            {
                return [];
            }

            int depth = Math.Max(topK * 2, 20);
            IReadOnlyList<VectorMatch> vectorHits = await state.VectorStore.SearchAsync(queryVectors[0], depth, cancellationToken: ct).ConfigureAwait(false);
            IReadOnlyList<SearchHit> keywordHits = state.KeywordIndex.Search(query, depth);

            // Reciprocal Rank Fusion (k = 60)
            const double rrfK = 60.0;
            var fused = new Dictionary<int, double>();

            for (int r = 0; r < vectorHits.Count; r++)
            {
                if (int.TryParse(vectorHits[r].Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                    && (uint)idx < (uint)state.ItemIds.Length)
                {
                    fused[idx] = fused.GetValueOrDefault(idx) + (1.0 / (rrfK + r + 1));
                }
            }

            for (int r = 0; r < keywordHits.Count; r++)
            {
                int idx = keywordHits[r].Id;
                if ((uint)idx < (uint)state.ItemIds.Length)
                {
                    fused[idx] = fused.GetValueOrDefault(idx) + (1.0 / (rrfK + r + 1));
                }
            }

            return fused
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key)
                .Take(topK)
                .Select(kv => state.ItemIds[kv.Key])
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak QuerySimilarItemsAsync failed for board {BoardId}.", boardId);
            return [];
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Neural vectors only (the local BERT/MiniLM encoder): when it is missing or AI is off this returns NotConfigured
    /// with the fix, so callers can fall back to keyword matching knowingly instead of receiving hash vectors.
    /// </remarks>
    // WAVE2-MERGE: E1 re-implements ITextEmbeddingPort with tiers and the can-run check; drop this method then.
    public async Task<AiResult<IReadOnlyList<float[]>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (!_settingsService.Current.EnableAiFeatures)
        {
            return new AiResult<IReadOnlyList<float[]>>(
                AiCapabilityStatus.NotConfigured,
                null,
                "AI features are off. Turn on AI Features (Idrak) in Settings to use the local MiniLM embedder.");
        }

        if (_modelLocator.FindEmbeddingModel() is null)
        {
            return new AiResult<IReadOnlyList<float[]>>(
                AiCapabilityStatus.NotConfigured,
                null,
                $"no embedding model was found in {_modelLocator.GetModelsRootDirectory()}. Download sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2 (about 470 MB, Tiny tier, CPU) or point the Idrak models folder in Settings at it.");
        }

        try
        {
            (IEmbedder embedder, bool isNeural) = await ResolveEmbedderAsync(ct).ConfigureAwait(false);
            if (!isNeural)
            {
                return AiResult<IReadOnlyList<float[]>>.Fail("the embedding model could not be loaded (see the log).");
            }

            float[][] vectors = texts.Count == 0 ? [] : await embedder.EmbedAsync(texts, ct).ConfigureAwait(false);
            return AiResult<IReadOnlyList<float[]>>.Ok(vectors);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak EmbedAsync failed for {Count} text(s).", texts.Count);
            return AiResult<IReadOnlyList<float[]>>.Fail(ex.Message);
        }
    }

    private async Task<(IEmbedder Embedder, bool IsNeural)> ResolveEmbedderAsync(CancellationToken ct, bool preferNeural = true)
    {
        if (preferNeural)
        {
            DiscoveredIdrakModel? embedModel = _modelLocator.FindEmbeddingModel();
            if (embedModel is not null)
            {
                try
                {
                    PretrainedEncoderModel encoderModel = await _modelHost.GetOrLoadEncoderAsync(embedModel.Path, ct).ConfigureAwait(false);
                    if (encoderModel.Tokenizer is IPretrainedTokenizer tokenizer)
                    {
                        int padId = tokenizer.IdOf("<pad>") ?? tokenizer.IdOf("[PAD]") ?? 0;
                        int maxLen = Math.Min(256, encoderModel.Encoder.MaxPositions);
                        var encoder = new TextEncoder(encoderModel.Encoder, tokenizer, maxLen, padId)
                        {
                            SpecialTokens = true
                        };
                        return (encoder, true);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to initialize neural TextEncoder from {Model}; falling back to local n-gram vector embedder.", embedModel.Path);
                }
            }
        }

        return (_fallbackEmbedder, false);
    }

    private static string BuildDocumentText(CanvasItem item)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            sb.Append(item.Title.Trim());
        }

        if (!string.IsNullOrWhiteSpace(item.TextContent))
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(item.TextContent.Trim());
        }

        if (!string.IsNullOrWhiteSpace(item.OriginalFileName))
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(item.OriginalFileName.Trim());
        }

        return sb.ToString();
    }

    private sealed record BoardIndexState(
        Guid[] ItemIds,
        InMemoryVectorStore VectorStore,
        Bm25Index KeywordIndex,
        bool UsesNeuralEncoder);

    /// <summary>
    /// Lightweight deterministic local <see cref="IEmbedder"/> using signed character tri-gram and word hashing
    /// so <see cref="InMemoryVectorStore"/> remains functional even when no neural BERT encoder checkpoint is installed.
    /// </summary>
    private sealed class LocalNGramHashEmbedder(int dimensions) : IEmbedder
    {
        public ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            var result = new float[texts.Count][];
            for (int i = 0; i < texts.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result[i] = EmbedSingle(texts[i]);
            }

            return ValueTask.FromResult(result);
        }

        private float[] EmbedSingle(string text)
        {
            var vec = new float[dimensions];
            if (string.IsNullOrWhiteSpace(text))
            {
                return vec;
            }

            string normalized = text.Trim().ToLowerInvariant();
            for (int i = 0; i <= normalized.Length - 3; i++)
            {
                uint hash = Fnv1a(normalized.AsSpan(i, 3));
                int bucket = (int)(hash % (uint)dimensions);
                float sign = ((hash >> 31) & 1) == 0 ? 1f : -1f;
                vec[bucket] += sign;
            }

            foreach (string word in normalized.Split([' ', '\t', '\r', '\n', ',', '.', ':', ';', '/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                uint hash = Fnv1a(word.AsSpan());
                int bucket = (int)(hash % (uint)dimensions);
                float sign = ((hash >> 31) & 1) == 0 ? 1f : -1f;
                vec[bucket] += 2f * sign;
            }

            double norm = 0;
            for (int i = 0; i < vec.Length; i++)
            {
                norm += (double)vec[i] * vec[i];
            }

            norm = Math.Sqrt(norm);
            if (norm > 0)
            {
                float inv = (float)(1.0 / norm);
                for (int i = 0; i < vec.Length; i++)
                {
                    vec[i] *= inv;
                }
            }

            return vec;
        }

        private static uint Fnv1a(ReadOnlySpan<char> chars)
        {
            uint hash = 2166136261u;
            foreach (char c in chars)
            {
                hash ^= c;
                hash *= 16777619u;
            }

            return hash;
        }
    }
}
