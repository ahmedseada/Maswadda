using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ports;

/// <summary>A card close in meaning to another card or to a text.</summary>
/// <param name="Snippet">A short excerpt of its closest passage.</param>
/// <param name="Score">Similarity of the closest passages (1 is the same text). Compare it only with scores of the same model.</param>
public sealed record RelatedCard(Guid BoardId, Guid ItemId, CanvasItemType ItemType, string Title, string Snippet, double Score);

/// <summary>Two cards of one pad that are close in meaning.</summary>
public sealed record RelatedPair(Guid FirstItemId, Guid SecondItemId, double Score);

/// <summary>Whether cards could be compared.</summary>
public enum RelatedCardsState
{
    /// <summary>The cards were compared; an empty list means nothing is close enough.</summary>
    Compared = 0,

    /// <summary>Search by meaning is off, or its model is missing or cannot run: the message says which and how to fix it.</summary>
    Unavailable = 1,

    /// <summary>There is nothing to compare: a Secret card, a card without text, or an empty text.</summary>
    NothingToCompare = 2
}

/// <summary>The closest cards, best first, and why there are none when they could not be compared.</summary>
public sealed record RelatedCardsResult(IReadOnlyList<RelatedCard> Cards, RelatedCardsState State, string? Message);

/// <summary>The closest pairs, best first, and why there are none when they could not be compared.</summary>
public sealed record RelatedPairsResult(IReadOnlyList<RelatedPair> Pairs, RelatedCardsState State, string? Message);

/// <summary>
/// The cards closest in meaning to a card or a text, from the index that search by meaning keeps. Secret cards, frames and
/// pad links are never returned, and neither are cards below the cut-off. It does not work on the caller's thread.
/// </summary>
public interface IRelatedCardsPort
{
    /// <summary>The <paramref name="top"/> cards closest to a card (without the card itself).</summary>
    /// <param name="boardId">Limit to one pad, or null for all pads.</param>
    Task<RelatedCardsResult> FindForCardAsync(Guid itemId, int top = 5, Guid? boardId = null, CancellationToken ct = default);

    /// <summary>The <paramref name="top"/> cards closest to a text.</summary>
    /// <param name="boardId">Limit to one pad, or null for all pads.</param>
    Task<RelatedCardsResult> FindForTextAsync(string text, int top = 5, Guid? boardId = null, CancellationToken ct = default);

    /// <summary>The <paramref name="top"/> closest pairs of cards on one pad.</summary>
    Task<RelatedPairsResult> FindPairsAsync(Guid boardId, int top = 20, CancellationToken ct = default);
}
