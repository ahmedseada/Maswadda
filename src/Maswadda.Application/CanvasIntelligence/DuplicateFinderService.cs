using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>Where to look for near-duplicates.</summary>
public enum DuplicateScope
{
    /// <summary>Pairs inside the current pad.</summary>
    ThisPad = 0,

    /// <summary>Pairs inside the current pad plus pairs between it and every other pad.</summary>
    ThisPadAndOtherPads = 1
}

/// <summary>One side of a duplicate pair.</summary>
public sealed record DuplicateCard(Guid ItemId, Guid BoardId, string BoardTitle, string Title, string Text, CanvasItemType ItemType);

/// <summary>A near-duplicate pair with its scores and which merge directions are possible.</summary>
public sealed record DuplicatePair(
    DuplicateCard Left,
    DuplicateCard Right,
    double Cosine,
    double Overlap,
    double Score,
    string? CannotMergeIntoLeft,
    string? CannotMergeIntoRight)
{
    public bool IsCrossPad => Left.BoardId != Right.BoardId;
    public bool CanMerge => CannotMergeIntoLeft is null || CannotMergeIntoRight is null;
}

/// <summary>Result of a duplicate scan.</summary>
public sealed record DuplicateReport(
    SimilarityMode Mode,
    string StatusMessage,
    IReadOnlyList<DuplicatePair> Pairs,
    int CardsCompared,
    IReadOnlyList<string> Notes);

/// <summary>
/// Decision thresholds. Semantic mode: a pair is a near-duplicate when the embedding cosine is very high, or high
/// with real word overlap, or the word overlap alone is high. Keyword mode relies on word overlap.
/// </summary>
public sealed record DuplicateThresholds(
    double SemanticCosine = 0.93,
    double SemanticCosineWithOverlap = 0.83,
    double OverlapWithCosine = 0.30,
    double OverlapAlone = 0.60,
    double KeywordCosineWithOverlap = 0.80,
    double KeywordOverlap = 0.50,
    int MinTokens = 3)
{
    public static DuplicateThresholds Default { get; } = new();

    /// <summary>Looser thresholds that also show "probably related" pairs.</summary>
    public static DuplicateThresholds Loose { get; } = new(0.88, 0.75, 0.20, 0.45, 0.65, 0.35);
}

/// <summary>
/// L3.15 near-duplicate finder: compares cards by embedding cosine plus a cheap word-shingle overlap, within a pad or
/// across pads, and merges a confirmed pair through <see cref="ICardGraphRewriter"/> (edges re-pointed, content
/// unioned, one undo step). Never merges on its own.
/// </summary>
public sealed class DuplicateFinderService
{
    private const int MaxPairs = 300;

    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly CardEmbeddingIndex _index;
    private readonly ICardGraphRewriter _rewriter;

    public DuplicateFinderService(
        IBoardRepository boards,
        ICanvasItemRepository items,
        CardEmbeddingIndex index,
        ICardGraphRewriter rewriter)
    {
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _rewriter = rewriter ?? throw new ArgumentNullException(nameof(rewriter));
    }

    /// <summary>
    /// Pure decision rule. <paramref name="score"/> is a 0–1 ranking value blending both signals.
    /// </summary>
    public static bool IsNearDuplicate(
        double cosine,
        double overlap,
        SimilarityMode mode,
        DuplicateThresholds thresholds,
        out double score)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        if (mode == SimilarityMode.Semantic)
        {
            score = ((2 * Math.Max(0, cosine)) + overlap) / 3.0;
            return cosine >= thresholds.SemanticCosine
                || (cosine >= thresholds.SemanticCosineWithOverlap && overlap >= thresholds.OverlapWithCosine)
                || overlap >= thresholds.OverlapAlone;
        }

        score = (Math.Max(0, cosine) + (2 * overlap)) / 3.0;
        return overlap >= thresholds.KeywordOverlap
            || (cosine >= thresholds.KeywordCosineWithOverlap && overlap >= thresholds.OverlapWithCosine);
    }

    /// <summary>Scans for near-duplicate pairs.</summary>
    public async Task<DuplicateReport> FindAsync(
        Guid boardId,
        DuplicateScope scope,
        DuplicateThresholds? thresholds = null,
        IProgress<EmbeddingProgress>? progress = null,
        SimilarityMode? forceMode = null,
        CancellationToken ct = default)
    {
        thresholds ??= DuplicateThresholds.Default;
        IReadOnlyList<Board> boards = await _boards.GetAllAsync(ct).ConfigureAwait(false);
        Dictionary<Guid, string> boardTitles = boards.ToDictionary(b => b.Id, b => b.Title);

        var items = new List<CanvasItem>(await _items.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false));
        if (scope == DuplicateScope.ThisPadAndOtherPads)
        {
            foreach (Board board in boards.Where(b => b.Id != boardId))
            {
                items.AddRange(await _items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false));
            }
        }

        items.RemoveAll(i => i.ItemType == CanvasItemType.BoardPortal);
        CardVectorSet set = await _index.EmbedAsync(items, progress: progress, forceMode: forceMode, ct: ct).ConfigureAwait(false);
        IReadOnlyList<DuplicatePair> pairs = FindPairs(set, boardId, thresholds, boardTitles, ct);

        var notes = new List<string>();
        if (set.Skipped.Count > 0)
        {
            notes.Add($"{set.Skipped.Count} card(s) were not compared: secret cards are never read, and some cards have no text.");
        }

        if (pairs.Count >= MaxPairs)
        {
            notes.Add($"Showing the {MaxPairs} closest pairs.");
        }

        return new DuplicateReport(set.Mode, set.StatusMessage, pairs, set.Cards.Count, notes);
    }

    /// <summary>Pure pair search over embedded cards (pairs inside <paramref name="boardId"/> and pairs touching it).</summary>
    public static IReadOnlyList<DuplicatePair> FindPairs(
        CardVectorSet set,
        Guid boardId,
        DuplicateThresholds thresholds,
        IReadOnlyDictionary<Guid, string> boardTitles,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(thresholds);
        ArgumentNullException.ThrowIfNull(boardTitles);

        IReadOnlyList<CardVector> cards = set.Cards;
        var shingles = new IReadOnlySet<ulong>[cards.Count];
        var tokens = new int[cards.Count];
        var normalized = new string[cards.Count];
        for (int i = 0; i < cards.Count; i++)
        {
            shingles[i] = TextFeatures.Shingles(cards[i].Text);
            tokens[i] = TextFeatures.Tokenize(cards[i].Text).Count;
            normalized[i] = CardMergeRules.Normalize(cards[i].Text);
        }

        double prefilter = set.Mode == SimilarityMode.Semantic
            ? Math.Min(thresholds.SemanticCosineWithOverlap, 0.7)
            : 0.15;
        var found = new List<DuplicatePair>();
        for (int i = 0; i < cards.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            bool iLocal = cards[i].Item.BoardId == boardId;
            for (int j = i + 1; j < cards.Count; j++)
            {
                if (!iLocal && cards[j].Item.BoardId != boardId)
                {
                    continue; // pairs between two other pads are out of scope
                }

                bool identical = normalized[i].Length > 0 && normalized[i] == normalized[j];
                if (!identical && (tokens[i] < thresholds.MinTokens || tokens[j] < thresholds.MinTokens))
                {
                    continue; // very short cards ("TODO") only count when identical
                }

                double cosine = SimilarityMath.Cosine(cards[i].Vector, cards[j].Vector);
                if (!identical && cosine < prefilter)
                {
                    double quick = TextFeatures.Jaccard(shingles[i], shingles[j]);
                    if (quick < thresholds.OverlapAlone)
                    {
                        continue;
                    }
                }

                double overlap = identical ? 1.0 : TextFeatures.Jaccard(shingles[i], shingles[j]);
                if (!IsNearDuplicate(cosine, overlap, set.Mode, thresholds, out double score) && !identical)
                {
                    continue;
                }

                CanvasItem left = cards[i].Item;
                CanvasItem right = cards[j].Item;
                found.Add(new DuplicatePair(
                    ToCard(cards[i], boardTitles),
                    ToCard(cards[j], boardTitles),
                    cosine,
                    overlap,
                    identical ? Math.Max(score, 1.0) : score,
                    CardMergeRules.CheckMergeable(left, [right]),
                    CardMergeRules.CheckMergeable(right, [left])));
            }
        }

        return found
            .OrderByDescending(p => p.Score)
            .ThenBy(p => p.Left.Title, StringComparer.CurrentCulture)
            .Take(MaxPairs)
            .ToList();
    }

    /// <summary>Merges one pair (the user picked the survivor). Throws <see cref="CardGraphException"/> when refused.</summary>
    public Task<CardGraphResult> MergeAsync(DuplicatePair pair, bool keepLeft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pair);
        DuplicateCard survivor = keepLeft ? pair.Left : pair.Right;
        DuplicateCard merged = keepLeft ? pair.Right : pair.Left;
        return _rewriter.MergeAsync(
            new CardMergeRequest(survivor.ItemId, [merged.ItemId], $"Merge duplicate “{merged.Title}” into “{survivor.Title}”"),
            ct);
    }

    private static DuplicateCard ToCard(CardVector card, IReadOnlyDictionary<Guid, string> boardTitles) =>
        new(
            card.Item.Id,
            card.Item.BoardId,
            boardTitles.TryGetValue(card.Item.BoardId, out string? title) ? title : "Pad",
            card.Item.Title,
            card.Text,
            card.Item.ItemType);
}
