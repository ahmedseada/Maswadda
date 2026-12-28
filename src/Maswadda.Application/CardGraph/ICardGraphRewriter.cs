using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// The ONE service that rewrites the card graph: merge N cards into one, split one card into N, convert a card in
/// place, move or copy cards between pads, or apply any batch of card and line edits. Every call re-points
/// connection lines, writes through the repositories and records exactly one undo step in
/// <see cref="ICanvasChangeHistory"/>. Callers refresh their views from <see cref="CardGraphResult.Change"/>
/// (its <see cref="CanvasChangeSet.AffectedBoardIds"/>) or from the history's Changed event.
/// </summary>
public interface ICardGraphRewriter
{
    /// <summary>
    /// Merges <see cref="CardMergeRequest.MergedIds"/> into the survivor using <see cref="CardMergeRules"/> (or the
    /// caller's <see cref="CardMergeRequest.MergedState"/>). Lines of merged cards on the survivor's pad move to the
    /// survivor; a merged card on ANOTHER pad is replaced by a pad portal to the survivor's pad that keeps its lines.
    /// Fails with <see cref="CardGraphException"/> when <see cref="CardMergeRules.CheckMergeable"/> refuses.
    /// </summary>
    Task<CardGraphResult> MergeAsync(CardMergeRequest request, CancellationToken ct = default);

    /// <summary>
    /// Creates the caller-built <see cref="CardSplitRequest.Parts"/> (new cards on the source's pad, see
    /// <see cref="CardGraphTemplates.PartOf"/>) and, unless the source is kept, removes the source and re-points its
    /// lines per <see cref="CardSplitRequest.EdgePolicy"/>.
    /// </summary>
    Task<CardGraphResult> SplitAsync(CardSplitRequest request, CancellationToken ct = default);

    /// <summary>
    /// Replaces a card in place (same id, so every line stays attached): new type, content or style
    /// ("Convert to ▸"). Build the replacement with <see cref="CanvasItemCopy.With"/>.
    /// </summary>
    Task<CardGraphResult> ReplaceAsync(CanvasItem replacement, string description, CancellationToken ct = default);

    /// <summary>
    /// Moves or copies cards to another pad, keeping their relative layout and the lines among them; vault files are
    /// copied into the target pad's vault. Lines to cards that stay behind are removed on a move (undo restores them).
    /// </summary>
    Task<CardGraphResult> TransferAsync(CardTransferRequest request, CancellationToken ct = default);

    /// <summary>Several <see cref="TransferAsync"/> requests, each to its own pad, as one undo step named <paramref name="description"/>.</summary>
    Task<CardGraphResult> TransferManyAsync(IReadOnlyList<CardTransferRequest> requests, string description, CancellationToken ct = default);

    /// <summary>Applies any batch of card upserts/deletions and line additions/removals as one undo step.</summary>
    Task<CardGraphResult> ApplyAsync(CardGraphEdit edit, CancellationToken ct = default);

    /// <summary>What <see cref="ApplyAsync"/> would write, with what follows from it for Panel cards. It writes and records nothing.</summary>
    Task<CanvasChangeSet> PlanAsync(CardGraphEdit edit, CancellationToken ct = default);
}

/// <summary>Merge request: the survivor keeps its id and position.</summary>
/// <param name="SurvivorId">The card that remains.</param>
/// <param name="MergedIds">Cards folded into the survivor and removed (or replaced by a portal on other pads).</param>
/// <param name="Description">Undo label; defaults to "Merge N cards".</param>
/// <param name="MergedState">Optional final survivor state (e.g. an AI-written combination); must keep the survivor's id and pad.</param>
public sealed record CardMergeRequest(
    Guid SurvivorId,
    IReadOnlyList<Guid> MergedIds,
    string? Description = null,
    CanvasItem? MergedState = null);

/// <summary>Where the lines of a split card go.</summary>
public enum SplitEdgePolicy
{
    /// <summary>Every line moves to the first part.</summary>
    FirstPart = 0,

    /// <summary>Every part gets a copy of every line.</summary>
    AllParts = 1,

    /// <summary>The lines are removed with the source.</summary>
    None = 2
}

/// <summary>Split request.</summary>
/// <param name="SourceId">The card being split.</param>
/// <param name="Parts">New cards to create on the source's pad (new ids).</param>
/// <param name="EdgePolicy">Where the source's lines go when the source is removed.</param>
/// <param name="KeepSource">Keep the source card (its lines stay on it).</param>
/// <param name="ConnectSourceToParts">When keeping the source, draw a line from it to each part.</param>
/// <param name="Description">Undo label.</param>
public sealed record CardSplitRequest(
    Guid SourceId,
    IReadOnlyList<CanvasItem> Parts,
    SplitEdgePolicy EdgePolicy = SplitEdgePolicy.FirstPart,
    bool KeepSource = false,
    bool ConnectSourceToParts = false,
    string? Description = null);

/// <summary>Move/copy request.</summary>
/// <param name="ItemIds">Cards to transfer (any pads).</param>
/// <param name="TargetBoardId">Destination pad.</param>
/// <param name="Copy">True copies (new ids), false moves (same ids).</param>
/// <param name="TargetTopLeft">Top-left of the group on the target; null places it right of the target's content.</param>
/// <param name="Description">Undo label.</param>
public sealed record CardTransferRequest(
    IReadOnlyList<Guid> ItemIds,
    Guid TargetBoardId,
    bool Copy,
    (double X, double Y)? TargetTopLeft = null,
    string? Description = null);

/// <summary>A raw batch of edits recorded as one undo step.</summary>
public sealed record CardGraphEdit(
    string Description,
    IReadOnlyList<CanvasItem> Upserts,
    IReadOnlyList<Guid> DeleteItemIds,
    IReadOnlyList<CanvasConnection> AddConnections,
    IReadOnlyList<CanvasConnection> RemoveConnections)
{
    /// <summary>The edit says itself which card is in which Panel card; otherwise a moved or new card lands in the panel it lies on.</summary>
    public bool ArePanelsDecided { get; init; }

    public static CardGraphEdit Of(string description, IReadOnlyList<CanvasItem> upserts) =>
        new(description, upserts, [], [], []);
}

/// <summary>Outcome of a rewrite.</summary>
/// <param name="Change">The recorded undo step.</param>
/// <param name="PrimaryItemId">The survivor / converted card / first part, when there is one.</param>
/// <param name="CreatedItemIds">Ids of cards created by the rewrite (parts, copies, portals, headings).</param>
/// <param name="Notes">Plain-language notes for the user (e.g. lines removed by a move).</param>
public sealed record CardGraphResult(
    CanvasChangeSet Change,
    Guid? PrimaryItemId,
    IReadOnlyList<Guid> CreatedItemIds,
    IReadOnlyList<string> Notes);

/// <summary>A rewrite that was refused; <see cref="Exception.Message"/> is written for the user.</summary>
public sealed class CardGraphException(string message) : InvalidOperationException(message);

/// <summary>Helpers for building new cards that inherit a source card's look.</summary>
public static class CardGraphTemplates
{
    /// <summary>
    /// A new card on <paramref name="source"/>'s pad with the source's colours, font and direction, for split parts
    /// and conversions. The task flag is not copied (each part is a fresh card).
    /// </summary>
    public static CanvasItem PartOf(
        CanvasItem source,
        Domain.Enums.CanvasItemType itemType,
        string title,
        string? textContent,
        CanvasRect bounds,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        return CanvasItem.Create(
            source.BoardId,
            itemType,
            title,
            bounds,
            Domain.Enums.StorageMode.Inline,
            now,
            textContent: textContent,
            zIndex: source.ZIndex,
            accentColor: source.AccentColor,
            textAlignment: source.TextAlignment,
            fontFamily: source.FontFamily,
            fontSize: source.FontSize,
            isBold: source.IsBold,
            isItalic: source.IsItalic,
            textColor: source.TextColor,
            backgroundColor: source.BackgroundColor,
            borderColor: source.BorderColor,
            codeLanguage: itemType == Domain.Enums.CanvasItemType.Code ? source.CodeLanguage : null);
    }
}
