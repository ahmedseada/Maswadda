using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>A card on a candidate pad that is close to the card being filed (the "why").</summary>
public sealed record AutoFileReason(Guid ItemId, string Title, double Similarity);

/// <summary>A ranked destination pad.</summary>
/// <param name="Score">Similarity of the pad's closest card, or of its name when that is closer (Idrak's cosine).</param>
/// <param name="ClosestCards">The pad's cards nearest to the filed card, best first.</param>
public sealed record AutoFileSuggestion(
    Guid BoardId,
    string BoardTitle,
    double Score,
    IReadOnlyList<AutoFileReason> ClosestCards,
    int CardCount);

/// <summary>Suggestions for one card (or a pasted text).</summary>
public sealed record AutoFileResult(
    string StatusMessage,
    Guid? ItemId,
    string ItemTitle,
    Guid? SourceBoardId,
    IReadOnlyList<AutoFileSuggestion> Suggestions,
    string? Message);

/// <summary>A card of the Inbox with the pad it fits best.</summary>
/// <param name="Suggestion">The closest pad, or null when the card was not compared or nothing is close.</param>
/// <param name="IsClear">Close enough (<see cref="AutoFileService.ClearMatch"/>) to propose the move.</param>
/// <param name="Message">Why there is no suggestion.</param>
public sealed record InboxCard(Guid ItemId, string Title, AutoFileSuggestion? Suggestion, bool IsClear, string? Message);

/// <summary>The cards of an Inbox pad with their suggestions, and every pad they can go to.</summary>
public sealed record InboxSortResult(IReadOnlyList<InboxCard> Cards, IReadOnlyList<(Guid BoardId, string Title)> Pads, string? Message);

/// <summary>One card and the pad it goes to.</summary>
public sealed record InboxMove(Guid ItemId, Guid BoardId);

/// <summary>One pad's vectors used for ranking.</summary>
public sealed record AutoFileCandidate(
    Guid BoardId,
    string Title,
    float[]? NameVector,
    IReadOnlyList<(Guid ItemId, string Title, float[] Vector)> Cards);

/// <summary>
/// S-D1 auto-file: Idrak finds the cards and pad names closest to a card (<see cref="IVectorSearchPort"/>); the pads are
/// listed in that order, with their closest cards as the reason, and the card is moved or copied in one undoable click.
/// </summary>
public sealed class AutoFileService
{
    /// <summary>
    /// Similarity (Idrak's cosine) that makes a pad a clear match: the measured cut-off of related cards. Only the tick
    /// depends on it, not the order or what is shown.
    /// </summary>
    public const double ClearMatch = 0.40;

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
        CancellationToken ct = default)
    {
        CanvasItem item = await _items.GetByIdAsync(itemId, ct).ConfigureAwait(false)
            ?? throw new CardGraphException("That card no longer exists.");
        if (item.ItemType == CanvasItemType.Secret)
        {
            return new AutoFileResult(string.Empty, item.Id, item.Title, item.BoardId, [],
                "Secret cards are never read, so they can't be matched to a pad. Move it by hand.");
        }

        string? text = _index.IndexTextOf(item);
        if (text is null)
        {
            return new AutoFileResult(string.Empty, item.Id, item.Title, item.BoardId, [],
                "This card has no text to compare. Add a title, caption or OCR text first.");
        }

        return await SuggestCoreAsync(item, text, item.BoardId, maxSuggestions, progress, ct).ConfigureAwait(false);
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
            return Task.FromResult(new AutoFileResult(string.Empty, null, string.Empty, excludeBoardId, [], "There is no text to compare."));
        }

        return SuggestCoreAsync(null, text.Trim(), excludeBoardId, maxSuggestions, progress, ct);
    }

    /// <summary>The best pad for every card of an Inbox pad (O13); frames and portals are not cards to file.</summary>
    public async Task<InboxSortResult> SuggestForPadAsync(Guid boardId, IProgress<EmbeddingProgress>? progress = null, CancellationToken ct = default)
    {
        List<CanvasItem> cards = (await _items.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false))
            .Where(i => i.ItemType is not (CanvasItemType.BoardPortal or CanvasItemType.Frame))
            .OrderBy(i => i.Bounds.Y).ThenBy(i => i.Bounds.X)
            .ToList();
        IReadOnlyList<Board> boards = (await _boards.GetAllAsync(ct).ConfigureAwait(false)).Where(b => b.Id != boardId).ToList();
        List<(Guid, string)> pads = [.. boards.Select(b => (b.Id, b.Title)).OrderBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase)];
        if (cards.Count == 0 || boards.Count == 0)
        {
            return new InboxSortResult([], pads, cards.Count == 0 ? "This Inbox has no cards to sort." : "There is no other pad to move cards to. Create a pad first.");
        }

        var texts = cards.Select(card => (Card: card, Text: card.ItemType == CanvasItemType.Secret ? null : _index.IndexTextOf(card))).ToList();
        List<string> readable = [.. texts.Where(t => t.Text is not null).Select(t => t.Text!)];
        var vectors = new Queue<float[]>();
        Func<float[], int, IReadOnlyList<AutoFileSuggestion>> rank = (_, _) => [];
        if (readable.Count > 0)
        {
            (_, IReadOnlyList<float[]> queries, IReadOnlyList<AutoFileCandidate> candidates) = await LoadAsync(boards, readable, progress, ct).ConfigureAwait(false);
            vectors = new Queue<float[]>(queries);
            rank = Ranker(_vectorSearch, candidates);
        }

        return new InboxSortResult([.. texts.Select(t => Suggest(t.Card, t.Text))], pads, null);

        InboxCard Suggest(CanvasItem card, string? text)
        {
            if (text is null)
            {
                return new InboxCard(card.Id, card.Title, null, false, card.ItemType == CanvasItemType.Secret
                    ? "Secret cards are never read. Choose a pad yourself."
                    : "No text to compare. Choose a pad yourself.");
            }

            AutoFileSuggestion? best = rank(vectors.Dequeue(), 1).FirstOrDefault();
            return new InboxCard(card.Id, card.Title, best, best?.Score >= ClearMatch, best is null ? "No pad is close to this card." : null);
        }
    }

    /// <summary>Moves every card to its pad, as one undo step.</summary>
    public Task<CardGraphResult> FileManyAsync(IReadOnlyList<InboxMove> moves, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(moves);
        return _rewriter.TransferManyAsync(
            [.. moves.GroupBy(m => m.BoardId).Select(pad => new CardTransferRequest([.. pad.Select(m => m.ItemId)], pad.Key, Copy: false))],
            moves.Count == 1 ? "Sort 1 Inbox card" : $"Sort {moves.Count} Inbox cards",
            ct);
    }

    /// <summary>Moves or copies the card to the chosen pad (one undo step).</summary>
    public Task<CardGraphResult> FileAsync(Guid itemId, Guid targetBoardId, bool copy, CancellationToken ct = default) =>
        _rewriter.TransferAsync(new CardTransferRequest([itemId], targetBoardId, copy), ct);

    /// <summary>The pads in the order Idrak's search finds them: each by its best hit, a card or the pad's name.</summary>
    public static IReadOnlyList<AutoFileSuggestion> Rank(
        IVectorSearchPort vectorSearch,
        float[] query,
        IReadOnlyList<AutoFileCandidate> candidates,
        int maxSuggestions)
    {
        ArgumentNullException.ThrowIfNull(vectorSearch);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(candidates);
        return Ranker(vectorSearch, candidates)(query, maxSuggestions);
    }

    /// <summary><see cref="Rank"/> for many cards over one index of the same pads.</summary>
    private static Func<float[], int, IReadOnlyList<AutoFileSuggestion>> Ranker(IVectorSearchPort vectorSearch, IReadOnlyList<AutoFileCandidate> candidates)
    {
        var vectors = new List<float[]>();
        var owners = new List<(AutoFileCandidate Pad, int Card)>(); // Card is -1 for the pad's name
        foreach (AutoFileCandidate candidate in candidates)
        {
            if (candidate.NameVector is { Length: > 0 } name)
            {
                vectors.Add(name);
                owners.Add((candidate, -1));
            }

            for (int c = 0; c < candidate.Cards.Count; c++)
            {
                vectors.Add(candidate.Cards[c].Vector);
                owners.Add((candidate, c));
            }
        }

        var search = vectorSearch.Index(vectors);
        return (query, maxSuggestions) => search(query, vectors.Count)
            .TakeWhile(hit => hit.Score > 0)
            .GroupBy(hit => owners[hit.Index].Pad)
            .Take(Math.Max(1, maxSuggestions))
            .Select(pad => new AutoFileSuggestion(
                pad.Key.BoardId,
                pad.Key.Title,
                pad.First().Score,
                [.. pad.Where(hit => owners[hit.Index].Card >= 0).Take(2).Select(hit =>
                    new AutoFileReason(pad.Key.Cards[owners[hit.Index].Card].ItemId, pad.Key.Cards[owners[hit.Index].Card].Title, hit.Score))],
                pad.Key.Cards.Count))
            .ToList();
    }

    private async Task<AutoFileResult> SuggestCoreAsync(
        CanvasItem? item,
        string text,
        Guid? excludeBoardId,
        int maxSuggestions,
        IProgress<EmbeddingProgress>? progress,
        CancellationToken ct)
    {
        IReadOnlyList<Board> boards = (await _boards.GetAllAsync(ct).ConfigureAwait(false))
            .Where(b => b.Id != excludeBoardId)
            .ToList();
        string title = item?.Title ?? Shorten(text);
        if (boards.Count == 0)
        {
            return new AutoFileResult(string.Empty, item?.Id, title, excludeBoardId, [],
                "There is no other pad to file it to. Create a pad first.");
        }

        (string status, IReadOnlyList<float[]> queries, IReadOnlyList<AutoFileCandidate> candidates) = await LoadAsync(boards, [text], progress, ct).ConfigureAwait(false);
        IReadOnlyList<AutoFileSuggestion> ranked = Rank(_vectorSearch, queries[0], candidates, maxSuggestions);
        string? message = ranked.Count == 0 ? "No pad shares enough with this card." : null;
        return new AutoFileResult(status, item?.Id, title, excludeBoardId, ranked, message);
    }

    /// <summary>The vectors of the texts to file, and of every pad's name and cards.</summary>
    private async Task<(string Status, IReadOnlyList<float[]> Queries, IReadOnlyList<AutoFileCandidate> Candidates)> LoadAsync(
        IReadOnlyList<Board> boards,
        IReadOnlyList<string> queries,
        IProgress<EmbeddingProgress>? progress,
        CancellationToken ct)
    {
        var allItems = new List<CanvasItem>();
        foreach (Board board in boards)
        {
            allItems.AddRange((await _items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false))
                .Where(i => i.ItemType != CanvasItemType.BoardPortal));
        }

        // One embedding pass for the queries, every candidate card and every pad name keeps the vectors comparable.
        List<string> extras = [.. queries, .. boards.Select(b => string.IsNullOrWhiteSpace(b.Description) ? b.Title : $"{b.Title}\n{b.Description}")];
        CardVectorSet set = await _index.EmbedAsync(allItems, extras, progress, ct).ConfigureAwait(false);

        var byBoard = set.Cards.GroupBy(c => c.Item.BoardId).ToDictionary(g => g.Key, g => g.ToList());
        var candidates = new List<AutoFileCandidate>(boards.Count);
        for (int b = 0; b < boards.Count; b++)
        {
            List<CardVector> cards = byBoard.TryGetValue(boards[b].Id, out List<CardVector>? list) ? list : [];
            candidates.Add(new AutoFileCandidate(
                boards[b].Id,
                boards[b].Title,
                set.ExtraVectors[queries.Count + b],
                [.. cards.Select(c => (c.Item.Id, c.Item.Title, c.Vector))]));
        }

        return (set.StatusMessage, [.. set.ExtraVectors.Take(queries.Count)], candidates);
    }

    private static string Shorten(string text)
    {
        string line = text.Replace('\n', ' ').Trim();
        return line.Length > 60 ? $"{line[..57]}…" : line;
    }
}
