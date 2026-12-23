using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Registry entry that converts one element type to and from <see cref="ElementContent"/>. Cores implement
/// <see cref="IConvertibleElementCore{TSelf}"/> and are wrapped by <see cref="CoreContentAdapter{TCore}"/>; types without a
/// core (Note, Code, lists, Link, media) have an adapter over their stored format.
/// </summary>
// WAVE2-MERGE: F's ElementDefinition should expose this adapter (or the core type) so the registry is the single source
// of display names, sizes and conversion support; until then ElementConversionRegistry keeps its own entries.
public interface IElementContentAdapter
{
    CanvasItemType Type { get; }

    /// <summary>Name in the "Convert to ▸" menu (e.g. "Task list").</summary>
    string DisplayName { get; }

    /// <summary>Size for a newly created card of this type.</summary>
    (double Width, double Height) DefaultSize { get; }

    /// <summary>Why cards of this type can never be converted to something else; null when they can.</summary>
    string? SourceBlockReason { get; }

    /// <summary>Why nothing can be converted into this type; null when it is a valid target.</summary>
    string? TargetBlockReason { get; }

    /// <summary>True for list/table/tree-like types whose cards grow with their row count.</summary>
    bool GrowsWithRows { get; }

    /// <summary>The content shape this type holds best; decides how Combine assembles several cards for it.</summary>
    ContentShape Shape { get; }

    /// <summary>Reads a card's stored data as neutral content.</summary>
    ElementContent ToContent(CanvasItem card, ElementConversionContext context);

    /// <summary>Builds this type's stored data from neutral content, or explains why it cannot.</summary>
    ContentImportResult FromContent(ElementContent content, ElementConversionContext context);
}

/// <summary>The kind of content an element holds best.</summary>
public enum ContentShape
{
    /// <summary>Free text with headings (Note, Code, Frame, Text diff).</summary>
    Text = 0,

    /// <summary>Rows with nesting (Bullet list, Task list, Tree, Data viewer, Mind map).</summary>
    Outline = 1,

    /// <summary>A grid (Table, Decision matrix).</summary>
    Table = 2,

    /// <summary>One value (Link, QR code, Counter, Timer, Reminder, Flow shape, Secret, LaTeX).</summary>
    Single = 3
}

/// <summary>Card columns produced by a conversion (everything else on the card is kept as it was).</summary>
/// <param name="TextContent">The new stored data.</param>
/// <param name="CodeLanguage">Code cards: the language.</param>
/// <param name="BulletMarkerStyle">Bullet lists: "Numbered" for ordered content; null keeps the default.</param>
/// <param name="SuggestedTitle">A title for new cards (split pieces, combined cards); converted cards keep theirs.</param>
public sealed record ConvertedCardData(
    string? TextContent,
    string? CodeLanguage = null,
    string? BulletMarkerStyle = null,
    string? SuggestedTitle = null);

/// <summary>Outcome of <see cref="IElementContentAdapter.FromContent"/>.</summary>
public sealed record ContentImportResult(ConvertedCardData? Data, string? Rejection, IReadOnlyList<string> Losses)
{
    public bool IsAccepted => Data is not null && Rejection is null;

    public static ContentImportResult Accept(ConvertedCardData data, ConversionLosses? losses = null) => new(data, null, losses?.ToList() ?? []);

    public static ContentImportResult Reject(string reason) => new(null, reason, []);
}

/// <summary>
/// Adapter for every core that implements <see cref="IConvertibleElementCore{TSelf}"/>: loading, saving and importing go
/// through the core's own static members, so a new element needs no adapter code of its own.
/// </summary>
public sealed class CoreContentAdapter<TCore> : IElementContentAdapter
    where TCore : class, IConvertibleElementCore<TCore>
{
    public CoreContentAdapter(
        CanvasItemType type,
        string displayName,
        (double Width, double Height) defaultSize,
        ContentShape shape,
        bool growsWithRows = false,
        string? sourceBlockReason = null,
        string? targetBlockReason = null)
    {
        Type = type;
        DisplayName = displayName;
        DefaultSize = defaultSize;
        Shape = shape;
        GrowsWithRows = growsWithRows;
        SourceBlockReason = sourceBlockReason;
        TargetBlockReason = targetBlockReason;
    }

    public CanvasItemType Type { get; }

    public string DisplayName { get; }

    public (double Width, double Height) DefaultSize { get; }

    public string? SourceBlockReason { get; }

    public string? TargetBlockReason { get; }

    public bool GrowsWithRows { get; }

    public ContentShape Shape { get; }

    public ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(card);
        ElementContent content = TCore.LoadForConversion(card.TextContent, context).ToContent();
        return content with { Title = card.Title };
    }

    public ContentImportResult FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImportResult.Reject(ConversionMessages.SecretRefused);
        }

        ContentImport<TCore> import = TCore.FromContent(content, context);
        if (!import.IsAccepted)
        {
            return ContentImportResult.Reject(import.Rejection ?? $"This can't become a {DisplayName}.");
        }

        var losses = new ConversionLosses();
        losses.AddRange(import.Losses);
        return ContentImportResult.Accept(new ConvertedCardData(import.Core!.Save(), SuggestedTitle: import.SuggestedTitle), losses);
    }
}
