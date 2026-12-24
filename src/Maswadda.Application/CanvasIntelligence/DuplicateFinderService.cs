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

/// <summary>A near-duplicate pair, how similar the cards are, and which merge directions are possible.</summary>
/// <param name="Score">Similarity of the two cards (Idrak's cosine), or 1 when their text is the same.</param>
/// <param name="IsSameText">Both cards hold the same text (case and spacing aside).</param>
public sealed record DuplicatePair(
    DuplicateCard Left,
    DuplicateCard Right,
    double Score,
    bool IsSameText,
    string? CannotMergeIntoLeft,
    string? CannotMergeIntoRight)
{
    public bool IsCrossPad => Left.BoardId != Right.BoardId;
    public bool CanMerge => CannotMergeIntoLeft is null || CannotMergeIntoRight is null;
}

/// <summary>Result of a duplicate scan.</summary>
public sealed record DuplicateReport(
    string StatusMessage,
    IReadOnlyList<DuplicatePair> Pairs,
    int CardsCompared,
    IReadOnlyList<string> Notes);

/// <summary>
/// L3.15 near-duplicate finder: Idrak compares the cards (<see cref="IVectorSearchPort"/>), within a pad or across pads,
/// and a confirmed pair is merged through <see cref="ICardGraphRewriter"/> (edges re-pointed, content unioned, one undo
/// step). Never merges on its own.
/// </summary>
public sealed class DuplicateFinderService
{
    /// <summary>Similarity a near-duplicate needs.</summary>
    public const double DefaultSimilarity = 0.88;

    /// <summary>Similarity needed when looser matches are asked for ("probably related").</summary>
    public const double LooseSimilarity = 0.75;

    /// <summary>Cards with fewer words of two letters or more ("TODO 2") only count when their text is the same.</summary>
    private const int MinWords = 3;

    private const int MaxPairs = 300;

    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly CardEmbeddingIndex _index;
    private readonly ICardGraphRewriter _rewriter;
    private readonly IVectorSearchPort _vectorSearch;

    public DuplicateFinderService(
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

    /// <summary>Scans for near-duplicate pairs.</summary>
    public async Task<DuplicateReport> FindAsync(
        Guid boardId,
        DuplicateScope scope,
        double minSimilarity = DefaultSimilarity,
        IProgress<EmbeddingProgress>? progress = null,
        CancellationToken ct = default)
    {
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
        CardVectorSet set = await _index.EmbedAsync(items, progress: progress, ct: ct).ConfigureAwait(false);
        IReadOnlyList<DuplicatePair> pairs = FindPairs(_vectorSearch, set, boardId, minSimilarity, boardTitles, ct);

        var notes = new List<string>();
        if (set.Skipped.Count > 0)
        {
            notes.Add($"{set.Skipped.Count} card(s) were not compared: secret cards are never read, and some cards have no text.");
        }

        if (pairs.Count >= MaxPairs)
        {
            notes.Add($"Showing the {MaxPairs} closest pairs.");
        }

        return new DuplicateReport(set.StatusMessage, pairs, set.Cards.Count, notes);
    }

    /// <summary>Pure pair search over embedded cards (pairs inside <paramref name="boardId"/> and pairs touching it).</summary>
    public static IReadOnlyList<DuplicatePair> FindPairs(
        IVectorSearchPort vectorSearch,
        CardVectorSet set,
        Guid boardId,
        double minSimilarity,
        IReadOnlyDictionary<Guid, string> boardTitles,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(vectorSearch);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(boardTitles);

        IReadOnlyList<CardVector> cards = set.Cards;
        string[] normalized = [.. cards.Select(c => CardMergeRules.Normalize(c.Text))];
        bool[] tooShort = [.. cards.Select(c => c.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Length > 1) < MinWords)];
        Func<float[], int, IReadOnlyList<ScoredIndex>> search = vectorSearch.Index([.. cards.Select(c => c.Vector)]);
        var found = new List<DuplicatePair>();
        for (int i = 0; i < cards.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (cards[i].Item.BoardId != boardId)
            {
                continue; // pairs between two other pads are out of scope
            }

            foreach ((int j, double similarity) in search(cards[i].Vector, cards.Count))
            {
                if (j == i || (j < i && cards[j].Item.BoardId == boardId))
                {
                    continue; // itself, or a pair already seen from the other side
                }

                bool same = normalized[i].Length > 0 && normalized[i] == normalized[j];
                if (!same && (similarity < minSimilarity || tooShort[i] || tooShort[j]))
                {
                    continue;
                }

                found.Add(new DuplicatePair(
                    ToCard(cards[i], boardTitles),
                    ToCard(cards[j], boardTitles),
                    same ? 1.0 : similarity,
                    same,
                    CardMergeRules.CheckMergeable(cards[i].Item, [cards[j].Item]),
                    CardMergeRules.CheckMergeable(cards[j].Item, [cards[i].Item])));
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
