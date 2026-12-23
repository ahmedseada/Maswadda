using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// Value copies of <see cref="CanvasItem"/> and <see cref="CanvasConnection"/> (both are mutable entities), used for
/// undo snapshots and for building rewritten cards without touching the originals.
/// </summary>
public static class CanvasItemCopy
{
    // WAVE2-MERGE: F adds CanvasItem.Metadata (reactions etc.). Copy it here too, or undo and moves lose reactions.

    /// <summary>An exact, independent copy of <paramref name="item"/>.</summary>
    public static CanvasItem Clone(CanvasItem item) => With(item);

    /// <summary>
    /// A copy of <paramref name="item"/> with some identity fields replaced: a new id (copies), another board
    /// (moves), another element type (conversions), or another position.
    /// </summary>
    public static CanvasItem With(
        CanvasItem item,
        Guid? id = null,
        Guid? boardId = null,
        CanvasItemType? itemType = null,
        CanvasRect? bounds = null,
        string? filePath = null,
        StorageMode? storageMode = null,
        DateTimeOffset? updatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return CanvasItem.Rehydrate(
            id ?? item.Id,
            boardId ?? item.BoardId,
            itemType ?? item.ItemType,
            item.Title,
            item.TextContent,
            storageMode ?? item.StorageMode,
            filePath ?? item.FilePath,
            item.OriginalFileName,
            item.MimeType,
            item.FileSizeBytes,
            item.DurationMs,
            bounds ?? item.Bounds,
            item.ZIndex,
            item.AccentColor,
            item.CreatedAt,
            updatedAt ?? item.UpdatedAt,
            item.IsMinimal,
            item.TextAlignment,
            item.FontFamily,
            item.FontSize,
            item.IsBold,
            item.IsItalic,
            item.TextColor,
            item.BackgroundColor,
            item.IsCollapsed,
            item.IsTask,
            item.IsTaskDone,
            item.BorderColor,
            item.CodeLanguage,
            item.ShowCodeLineNumbers,
            item.BulletMarkerStyle);
    }

    /// <summary>An exact, independent copy of <paramref name="connection"/>.</summary>
    public static CanvasConnection Clone(CanvasConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return CanvasConnection.Rehydrate(
            connection.Id,
            connection.BoardId,
            connection.SourceItemId,
            connection.TargetItemId,
            connection.Label,
            connection.Style,
            connection.CreatedAt);
    }

    /// <summary>True when every persisted column of the two items is equal.</summary>
    public static bool SameState(CanvasItem a, CanvasItem b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Id == b.Id
            && a.BoardId == b.BoardId
            && a.ItemType == b.ItemType
            && a.Title == b.Title
            && a.TextContent == b.TextContent
            && a.StorageMode == b.StorageMode
            && a.FilePath == b.FilePath
            && a.Bounds == b.Bounds
            && a.ZIndex == b.ZIndex
            && a.AccentColor == b.AccentColor
            && a.IsMinimal == b.IsMinimal
            && a.TextAlignment == b.TextAlignment
            && a.FontFamily == b.FontFamily
            && Nullable.Equals(a.FontSize, b.FontSize)
            && a.IsBold == b.IsBold
            && a.IsItalic == b.IsItalic
            && a.TextColor == b.TextColor
            && a.BackgroundColor == b.BackgroundColor
            && a.IsCollapsed == b.IsCollapsed
            && a.IsTask == b.IsTask
            && a.IsTaskDone == b.IsTaskDone
            && a.BorderColor == b.BorderColor
            && a.CodeLanguage == b.CodeLanguage
            && a.ShowCodeLineNumbers == b.ShowCodeLineNumbers
            && a.BulletMarkerStyle == b.BulletMarkerStyle;
    }
}
