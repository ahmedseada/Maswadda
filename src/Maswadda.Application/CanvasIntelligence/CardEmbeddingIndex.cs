using System.Collections.Concurrent;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>A readable card with its plain text and vector.</summary>
public sealed record CardVector(CanvasItem Item, string Text, float[] Vector);

/// <summary>
/// Vectors for a set of cards, all from the local embedding model. <see cref="Skipped"/> holds cards that were not read
/// (Secret cards, or cards without any text).
/// </summary>
public sealed record CardVectorSet(
    string StatusMessage,
    IReadOnlyList<CardVector> Cards,
    IReadOnlyList<CanvasItem> Skipped,
    IReadOnlyList<float[]> ExtraVectors);

/// <summary>Progress of an embedding pass.</summary>
public readonly record struct EmbeddingProgress(int Done, int Total, string Message);

/// <summary>
/// The shared embedding cache behind the organiser, the duplicate finder and auto-file. Embeds each card's plain text
/// (never raw JSON, never Secret cards) through <see cref="ITextEmbeddingPort"/>, caches vectors by text so unchanged
/// cards are not embedded twice, and refuses with a clear reason (<see cref="CardGraphException"/>) when the model cannot
/// run: nothing else stands in for it.
/// </summary>
public sealed class CardEmbeddingIndex
{
    private const int BatchSize = 16;
    private const int MaxTextChars = 2000;
    private const int MaxCacheEntries = 20_000;

    private readonly ICardPlainTextProvider _plainText;
    private readonly ITextEmbeddingPort? _embeddings;
    private readonly ConcurrentDictionary<string, float[]> _cache = new(StringComparer.Ordinal);
    private int _cacheDimensions;

    public CardEmbeddingIndex(ICardPlainTextProvider plainText, ITextEmbeddingPort? embeddings = null)
    {
        _plainText = plainText ?? throw new ArgumentNullException(nameof(plainText));
        _embeddings = embeddings;
    }

    /// <summary>Number of cached semantic vectors (for diagnostics and tests).</summary>
    public int CachedVectorCount => _cache.Count;

    /// <summary>The text a card is indexed by, or null when it must not be read or has no text.</summary>
    public string? IndexTextOf(CanvasItem item)
    {
        string? text = _plainText.GetPlainText(item);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        return text.Length > MaxTextChars ? text[..MaxTextChars] : text;
    }

    /// <summary>Embeds <paramref name="items"/> plus optional extra texts (e.g. pad names) with the local embedding model.</summary>
    /// <exception cref="CardGraphException">The model cannot run; the message says why.</exception>
    public async Task<CardVectorSet> EmbedAsync(
        IReadOnlyList<CanvasItem> items,
        IReadOnlyList<string>? extraTexts = null,
        IProgress<EmbeddingProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var readable = new List<(CanvasItem Item, string Text)>(items.Count);
        var skipped = new List<CanvasItem>();
        foreach (CanvasItem item in items)
        {
            string? text = IndexTextOf(item);
            if (text is null)
            {
                skipped.Add(item);
            }
            else
            {
                readable.Add((item, text));
            }
        }

        List<string> texts = [.. readable.Select(r => r.Text), .. (extraTexts ?? []).Select(t => t ?? string.Empty)];
        float[][] vectors = await EmbedTextsAsync(texts, progress, ct).ConfigureAwait(false);

        var cards = new List<CardVector>(readable.Count);
        for (int i = 0; i < readable.Count; i++)
        {
            cards.Add(new CardVector(readable[i].Item, readable[i].Text, vectors[i]));
        }

        float[][] extras = vectors[readable.Count..];
        return new CardVectorSet("Compared by meaning with the local embedding model.", cards, skipped, extras);
    }

    /// <summary>Forgets every cached vector (e.g. after switching embedding models).</summary>
    public void Clear()
    {
        _cache.Clear();
        _cacheDimensions = 0;
    }

    private async Task<float[][]> EmbedTextsAsync(IReadOnlyList<string> texts, IProgress<EmbeddingProgress>? progress, CancellationToken ct)
    {
        if (_embeddings is null)
        {
            throw NeedsModel("it is not part of this build.");
        }

        (float[][]? vectors, string? failure) = await TryEmbedSemanticAsync(texts, progress, ct).ConfigureAwait(false);
        return vectors ?? throw NeedsModel(failure!);
    }

    private static CardGraphException NeedsModel(string reason) =>
        new($"Cards are compared with the search model, and it cannot run: {reason}");

    private async Task<(float[][]? Vectors, string? Failure)> TryEmbedSemanticAsync(
        IReadOnlyList<string> texts,
        IProgress<EmbeddingProgress>? progress,
        CancellationToken ct)
    {
        var result = new float[texts.Count][];
        var missing = new List<int>();
        for (int i = 0; i < texts.Count; i++)
        {
            if (_cache.TryGetValue(texts[i], out float[]? cached))
            {
                result[i] = cached;
            }
            else
            {
                missing.Add(i);
            }
        }

        if (missing.Count == 0 && texts.Count > 0)
        {
            progress?.Report(new EmbeddingProgress(texts.Count, texts.Count, "All cards already indexed"));
            return (result, null);
        }

        if (texts.Count == 0)
        {
            // Probe once so the caller still learns whether the model can run.
            AiResult<TextEmbeddings> probe = await _embeddings!.EmbedAsync(["probe"], ct).ConfigureAwait(false);
            return probe.IsSuccess ? (result, null) : (null, DescribeFailure(probe));
        }

        int done = texts.Count - missing.Count;
        for (int offset = 0; offset < missing.Count; offset += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            List<int> batch = missing.GetRange(offset, Math.Min(BatchSize, missing.Count - offset));
            AiResult<TextEmbeddings> embedded;
            try
            {
                embedded = await _embeddings!.EmbedAsync([.. batch.Select(i => texts[i])], ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (null, $"the embedding model failed ({ex.Message}).");
            }

            if (!embedded.IsSuccess || embedded.Value!.Vectors.Count != batch.Count)
            {
                return (null, DescribeFailure(embedded));
            }

            for (int j = 0; j < batch.Count; j++)
            {
                float[] vector = embedded.Value.Vectors[j];
                if (vector.Length == 0)
                {
                    return (null, "the embedding model returned an empty vector.");
                }

                if (_cacheDimensions != vector.Length)
                {
                    // Another model (other dimensions) answered: earlier vectors are not comparable any more.
                    if (_cacheDimensions != 0)
                    {
                        Clear();
                        return await TryEmbedSemanticAsync(texts, progress, ct).ConfigureAwait(false);
                    }

                    _cacheDimensions = vector.Length;
                }

                float[] unit = SimilarityMath.Normalize(vector);
                result[batch[j]] = unit;
                if (_cache.Count < MaxCacheEntries)
                {
                    _cache[texts[batch[j]]] = unit;
                }
            }

            done += batch.Count;
            progress?.Report(new EmbeddingProgress(done, texts.Count, $"Embedding cards {done}/{texts.Count}"));
        }

        return (result, null);
    }

    private static string DescribeFailure(AiResult<TextEmbeddings> result) =>
        result.Status switch
        {
            AiCapabilityStatus.NotConfigured => string.IsNullOrWhiteSpace(result.Message)
                ? "the embedding model is not set up on this machine."
                : result.Message!,
            AiCapabilityStatus.Failed => $"the embedding model failed ({result.Message}).",
            _ => "the embedding model returned an unexpected result."
        };
}
