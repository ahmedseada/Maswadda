using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements;

/// <summary>
/// Maps retired element types onto the element that replaced them, without losing what was written in them.
/// Applied when items are read from storage, so every consumer (canvas, search, AI, MCP) sees the new type
/// and the next save of the item persists it. Integer type values are never reused.
/// </summary>
public static class LegacyElementMigration
{
    /// <summary>Language given to Code cards migrated from Markdown cards.</summary>
    public const string MarkdownLanguage = "markdown";

    public static bool IsLegacy(CanvasItemType type) =>
        TargetOf(type) != type;

    /// <summary>The type a legacy type migrates to; any other type maps to itself.</summary>
    public static CanvasItemType TargetOf(CanvasItemType type) => type switch
    {
        CanvasItemType.Markdown => CanvasItemType.Code,
        CanvasItemType.SectionHeader or CanvasItemType.Callout or CanvasItemType.Frame or CanvasItemType.FlowShape => CanvasItemType.Text,
        CanvasItemType.DecisionMatrix => CanvasItemType.Table,
        CanvasItemType.EmbedBrowser => CanvasItemType.Link,
        _ => type
    };

    /// <summary>Returns <paramref name="item"/> itself when it is not legacy, otherwise a migrated copy with the same id.</summary>
    public static CanvasItem Migrate(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsLegacy(item.ItemType))
        {
            return item;
        }

        string? codeLanguage = item.CodeLanguage;
        string? accent = item.AccentColor;
        string? border = item.BorderColor;
        string? background = item.BackgroundColor;
        string? text = item.TextContent;
        CanvasRect bounds = item.Bounds;
        bool isCollapsed = item.IsCollapsed;

        switch (item.ItemType)
        {
            case CanvasItemType.Markdown:
                codeLanguage = string.IsNullOrWhiteSpace(codeLanguage) ? MarkdownLanguage : codeLanguage;
                break;
            case CanvasItemType.Callout:
                ElementStylePreset callout = ElementStylePresets.Callout;
                accent ??= callout.AccentColor;
                border ??= callout.BorderColor;
                background ??= callout.BackgroundColor;
                break;
            case CanvasItemType.Frame:
                text = RetiredCards.NoteText(item.ItemType, text);
                accent ??= RetiredCards.FrameTint(item.TextContent);
                bounds = RetiredCards.NoteBounds(bounds, text);
                isCollapsed = false; // it was the cards inside that were folded away
                break;
            case CanvasItemType.FlowShape:
                text = RetiredCards.NoteText(item.ItemType, text);
                break;
            case CanvasItemType.DecisionMatrix:
                text = RetiredCards.MatrixTable(text);
                break;
        }

        return CanvasItem.Rehydrate(
            item.Id,
            item.BoardId,
            TargetOf(item.ItemType),
            item.Title,
            text,
            item.StorageMode,
            item.FilePath,
            item.OriginalFileName,
            item.MimeType,
            item.FileSizeBytes,
            item.DurationMs,
            bounds,
            item.ZIndex,
            accent,
            item.CreatedAt,
            item.UpdatedAt,
            item.IsMinimal,
            item.TextAlignment,
            item.FontFamily,
            item.FontSize,
            item.IsBold,
            item.IsItalic,
            item.TextColor,
            background,
            isCollapsed,
            item.IsTask,
            item.IsTaskDone,
            border,
            codeLanguage,
            item.ShowCodeLineNumbers,
            item.BulletMarkerStyle,
            item.Metadata);
    }
}
