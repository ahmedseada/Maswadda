using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>A card on a candidate pad that is close to the card being filed (the "why").</summary>
public sealed record AutoFileReason(Guid ItemId, string Title, double Similarity);

/// <summary>A ranked destination pad.</summary>
/// <param name="Score">Ranking score (0–1): half pad-centroid similarity, half closest-cards similarity.</param>
/// <param name="CentroidSimilarity">Similarity to the pad's average content (its name included).</param>
/// <param name="ClosestCards">The pad's cards nearest to the filed card, best first.</param>
public sealed record AutoFileSuggestion(
    Guid BoardId,
    string BoardTitle,
    double Score,
    double CentroidSimilarity,
    IReadOnlyList<AutoFileReason> ClosestCards,
    int CardCount);

/// <summary>Suggestions for one card (or a pasted text).</summary>
public sealed record AutoFileResult(
    SimilarityMode Mode,
    string StatusMessage,
    Guid? ItemId,
    string ItemTitle,
    Guid? SourceBoardId,
    IReadOnlyList<AutoFileSuggestion> Suggestions,
    string? Message);

/// <summary>One pad's vectors used for ranking.</summary>
public sealed record AutoFileCandidate(
    Guid BoardId,
    string Title,
    float[]? NameVector,
    IReadOnlyList<(Guid ItemId, string Title, float[] Vector)> Cards);

/// <summary>
/// S-D1 auto-file: ranks the other pads by how well a card fits them (similarity to each pad's centroid, which includes
/// the pad's name, blended with its closest cards), explains the choice with the closest cards, and moves or copies
/// the card in one undoable click.
/// </summary>
public sealed class AutoFileService
{
    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly CardEmbeddingIndex _index;
    private readonly ICardGraphRewriter _rewriter;
    private readonly IVectorSearchPort _vectorSearch;

    public AutoFileService(
        IBoardRepository boards,
        ICanvasItemRepository items,
        CardEmbeddingIndex index,
        ICardGraphRewriter rewriter,
        IVectorSearchPort vectorSearch)
    {
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _rewriter = rewriter ?? throw new ArgumentNullException(nameof(rewriter));
        _vectorSearch = vectorSearch ?? throw new ArgumentNullException(nameof(vectorSearch));
    }

    /// <summary>Suggests destination pads for an existing card.</summary>
    public async Task<AutoFileResult> SuggestForItemAsync(
        Guid itemId,
        int maxSuggestions = 5,
        IProgress<EmbeddingProgress>? progress = null,
        SimilarityMode? forceMode = null,
        CancellationToken ct = default)
    {
        CanvasItem item = await _items.GetByIdAsync(itemId, ct).ConfigureAwait(false)
            ?? throw new CardGraphException("That card no longer exists.");
        if (item.ItemType == CanvasItemType.Secret)
        {
            return new AutoFileResult(SimilarityMode.Keyword, string.Empty, item.Id, item.Title, item.BoardId, [],
                "Secret cards are never read, so they can't be matched to a pad. Move it by hand.");
        }

        string? text = _index.IndexTextOf(item);
        if (text is null)
        {
            return new AutoFileResult(SimilarityMode.Keyword, string.Empty, item.Id, item.Title, item.BoardId, [],
                "This card has no text to compare. Add a title, caption or OCR text first.");
        }

        return await SuggestCoreAsync(item, text, item.BoardId, maxSuggestions, progress, forceMode, ct).ConfigureAwait(false);
    }

    /// <summary>Suggests pads for a text that is not a card yet (e.g. clipboard content).</summary>
    public Task<AutoFileResult> SuggestForTextAsync(
        string text,
        Guid? excludeBoardId,
        int maxSuggestions = 5,
        IProgress<EmbeddingProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(new AutoFileResult(SimilarityMode.Keyword, string.Empty, null, string.Empty, excludeBoardId, [], "There is no text to compare."));
        }

        return SuggestCoreAsync(null, text.Trim(), excludeBoardId, maxSuggestions, progress, null, ct);
    }

    /// <summary>Moves or copies the card to the chosen pad (one undo step).</summary>
    public Task<CardGraphResult> FileAsync(Guid itemId, Guid targetBoardId, bool copy, CancellationToken ct = default) =>
        _rewriter.TransferAsync(new CardTransferRequest([itemId], targetBoardId, copy), ct);

    /// <summary>Pure ranking (tests and callers with their own vectors).</summary>
    public static IReadOnlyList<AutoFileSuggestion> Rank(
        IVectorSearchPort vectorSearch,
        float[] query,
        IReadOnlyList<AutoFileCandidate> candidates,
        int maxSuggestions)
    {
        ArgumentNullException.ThrowIfNull(vectorSearch);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(candidates);
        var ranked = new List<AutoFileSuggestion>();
        foreach (AutoFileCandidate candidate in candidates)
        {
            List<float[]> members = [.. candidate.Cards.Select(c => c.Vector)];
            if (candidate.NameVector is { Length: > 0 } name)
            {
                members.Add(name);
            }

            if (members.Count == 0)
            {
                continue;
            }

            double centroid = SimilarityMath.Cosine(query, SimilarityMath.Centroid(members));
            IReadOnlyList<ScoredIndex> nearest = vectorSearch.Search(query, [.. candidate.Cards.Select(c => c.Vector)], 3);
            double closest = nearest.Count == 0 ? centroid : nearest.Take(2).Average(n => n.Score);
            double score = Math.Clamp((0.5 * centroid) + (0.5 * closest), 0.0, 1.0);
            ranked.Add(new AutoFileSuggestion(
                candidate.BoardId,
                candidate.Title,
                score,
                centroid,
                [.. nearest.Take(2).Select(n => new AutoFileReason(candidate.Cards[n.Index].ItemId, candidate.Cards[n.Index].Title, n.Score))],
                candidate.Cards.Count));
        }

        return ranked
            .Where(r => r.Score > 0.01)
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.BoardTitle, StringComparer.CurrentCulture)
            .Take(Math.Max(1, maxSuggestions))
            .ToList();
    }

    private async Task<AutoFileResult> SuggestCoreAsync(
        CanvasItem? item,
        string text,
        Guid? excludeBoardId,
        int maxSuggestions,
        IProgress<EmbeddingProgress>? progress,
        SimilarityMode? forceMode,
        CancellationToken ct)
    {
        IReadOnlyList<Board> boards = (await _boards.GetAllAsync(ct).ConfigureAwait(false))
            .Where(b => b.Id != excludeBoardId)
            .ToList();
        string title = item?.Title ?? Shorten(text);
        if (boards.Count == 0)
        {
            return new AutoFileResult(SimilarityMode.Keyword, string.Empty, item?.Id, title, excludeBoardId, [],
                "There is no other pad to file it to. Create a pad first.");
        }

        var allItems = new List<CanvasItem>();
        foreach (Board board in boards)
        {
            allItems.AddRange((await _items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false))
                .Where(i => i.ItemType != CanvasItemType.BoardPortal));
        }

        // One embedding pass for the query, every candidate card and every pad name keeps the vectors comparable.
        List<string> extras = [text, .. boards.Select(b => string.IsNullOrWhiteSpace(b.Description) ? b.Title : $"{b.Title}\n{b.Description}")];
        CardVectorSet set = await _index.EmbedAsync(allItems, extras, progress, forceMode, ct).ConfigureAwait(false);
        float[] query = set.ExtraVectors[0];

        var byBoard = set.Cards.GroupBy(c => c.Item.BoardId).ToDictionary(g => g.Key, g => g.ToList());
        var candidates = new List<AutoFileCandidate>(boards.Count);
        for (int b = 0; b < boards.Count; b++)
        {
            List<CardVector> cards = byBoard.TryGetValue(boards[b].Id, out List<CardVector>? list) ? list : [];
            candidates.Add(new AutoFileCandidate(
                boards[b].Id,
                boards[b].Title,
                set.ExtraVectors[b + 1],
                [.. cards.Select(c => (c.Item.Id, c.Item.Title, c.Vector))]));
        }

        IReadOnlyList<AutoFileSuggestion> ranked = Rank(_vectorSearch, query, candidates, maxSuggestions);
        string? message = ranked.Count == 0 ? "No pad shares enough with this card." : null;
        return new AutoFileResult(set.Mode, set.StatusMessage, item?.Id, title, excludeBoardId, ranked, message);
    }

    private static string Shorten(string text)
    {
        string line = text.Replace('\n', ' ').Trim();
        return line.Length > 60 ? $"{line[..57]}…" : line;
    }
}
