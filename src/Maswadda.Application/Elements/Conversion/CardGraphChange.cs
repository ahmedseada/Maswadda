using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Every column of a <see cref="CanvasItem"/> as an immutable value, so a card can be snapshotted (for undo) or copied
/// with a few columns changed (a type conversion keeps title, colours, task and fold state, position and size).
/// </summary>
// When a column is added to CanvasItem, add it here too so conversions and undo snapshots keep it (metadata: reactions,
// frameless and other per-card settings, schema v7).
public sealed record CanvasItemFields
{
    public Guid Id { get; init; }
    public Guid BoardId { get; init; }
    public CanvasItemType ItemType { get; init; }
    public string Title { get; init; } = "Untitled";
    public string? TextContent { get; init; }
    public StorageMode StorageMode { get; init; }
    public string? FilePath { get; init; }
    public string? OriginalFileName { get; init; }
    public string? MimeType { get; init; }
    public long? FileSizeBytes { get; init; }
    public long? DurationMs { get; init; }
    public CanvasRect Bounds { get; init; } = CanvasRect.Create(0, 0, 1, 1);
    public int ZIndex { get; init; }
    public string? AccentColor { get; init; }
    public bool IsMinimal { get; init; }
    public ItemTextAlignment TextAlignment { get; init; }
    public string? FontFamily { get; init; }
    public double? FontSize { get; init; }
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public string? TextColor { get; init; }
    public string? BackgroundColor { get; init; }
    public bool IsCollapsed { get; init; }
    public bool IsTask { get; init; }
    public bool IsTaskDone { get; init; }
    public string? BorderColor { get; init; }
    public string? CodeLanguage { get; init; }
    public bool? ShowCodeLineNumbers { get; init; }
    public string? BulletMarkerStyle { get; init; }

    /// <summary>Common per-card metadata JSON (reactions, frameless, …); see <c>CardMetadata</c>.</summary>
    public string? Metadata { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }

    public static CanvasItemFields From(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CanvasItemFields
        {
            Id = item.Id,
            BoardId = item.BoardId,
            ItemType = item.ItemType,
            Title = item.Title,
            TextContent = item.TextContent,
            StorageMode = item.StorageMode,
            FilePath = item.FilePath,
            OriginalFileName = item.OriginalFileName,
            MimeType = item.MimeType,
            FileSizeBytes = item.FileSizeBytes,
            DurationMs = item.DurationMs,
            Bounds = item.Bounds,
            ZIndex = item.ZIndex,
            AccentColor = item.AccentColor,
            IsMinimal = item.IsMinimal,
            TextAlignment = item.TextAlignment,
            FontFamily = item.FontFamily,
            FontSize = item.FontSize,
            IsBold = item.IsBold,
            IsItalic = item.IsItalic,
            TextColor = item.TextColor,
            BackgroundColor = item.BackgroundColor,
            IsCollapsed = item.IsCollapsed,
            IsTask = item.IsTask,
            IsTaskDone = item.IsTaskDone,
            BorderColor = item.BorderColor,
            CodeLanguage = item.CodeLanguage,
            ShowCodeLineNumbers = item.ShowCodeLineNumbers,
            BulletMarkerStyle = item.BulletMarkerStyle,
            Metadata = item.Metadata,
            CreatedAt = item.CreatedAt,
            UpdatedAt = item.UpdatedAt
        };
    }

    public CanvasItem ToCanvasItem() =>
        CanvasItem.Rehydrate(
            Id, BoardId, ItemType, Title, TextContent, StorageMode, FilePath, OriginalFileName, MimeType, FileSizeBytes, DurationMs,
            Bounds, ZIndex, AccentColor, CreatedAt, UpdatedAt, IsMinimal, TextAlignment, FontFamily, FontSize, IsBold, IsItalic,
            TextColor, BackgroundColor, IsCollapsed, IsTask, IsTaskDone, BorderColor, CodeLanguage, ShowCodeLineNumbers, BulletMarkerStyle,
            Metadata);

    /// <summary>An independent copy of <paramref name="item"/> (later edits to the live card do not change it).</summary>
    public static CanvasItem Snapshot(CanvasItem item) => From(item).ToCanvasItem();
}

/// <summary>A card before and after an in-place change (same id).</summary>
public sealed record CardUpdate(CanvasItem Before, CanvasItem After);

/// <summary>
/// One undoable change to a board's cards and connection lines: cards added, updated in place, removed, and
/// connections added and removed. <see cref="Invert"/> is the undo; applying it restores the board exactly.
/// </summary>
public sealed record CardGraphChange(
    IReadOnlyList<CanvasItem> AddedItems,
    IReadOnlyList<CardUpdate> UpdatedItems,
    IReadOnlyList<CanvasItem> RemovedItems,
    IReadOnlyList<CanvasConnection> AddedConnections,
    IReadOnlyList<CanvasConnection> RemovedConnections)
{
    public static CardGraphChange None { get; } = new([], [], [], [], []);

    public bool IsEmpty => AddedItems.Count == 0 && UpdatedItems.Count == 0 && RemovedItems.Count == 0 &&
                           AddedConnections.Count == 0 && RemovedConnections.Count == 0;

    /// <summary>The change that undoes this one.</summary>
    public CardGraphChange Invert() => new(
        RemovedItems,
        UpdatedItems.Select(u => new CardUpdate(u.After, u.Before)).ToList(),
        AddedItems,
        RemovedConnections,
        AddedConnections);
}

/// <summary>Bridges a conversion plan to the shared card-graph history.</summary>
public static class CardGraphChangeExtensions
{
    /// <summary>The plan as a <see cref="CardGraph.CanvasChangeSet"/> (value copies) for <see cref="CardGraph.CanvasChangeApplier"/>.</summary>
    public static CardGraph.CanvasChangeSet ToChangeSet(this CardGraphChange change, string description)
    {
        ArgumentNullException.ThrowIfNull(change);
        return new CardGraph.CanvasChangeSet(
            description,
            [.. change.RemovedItems.Select(CardGraph.CanvasItemCopy.Clone), .. change.UpdatedItems.Select(u => CardGraph.CanvasItemCopy.Clone(u.Before))],
            [.. change.AddedItems.Select(CardGraph.CanvasItemCopy.Clone), .. change.UpdatedItems.Select(u => CardGraph.CanvasItemCopy.Clone(u.After))],
            [.. change.RemovedConnections.Select(CardGraph.CanvasItemCopy.Clone)],
            [.. change.AddedConnections.Select(CardGraph.CanvasItemCopy.Clone)]);
    }
}
