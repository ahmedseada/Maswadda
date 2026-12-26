using System.IO;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The modes of the Shortcut element: an app, a folder or another pad. Each keeps its own target while another is shown.</summary>
internal static class ShortcutModes
{
    public static readonly IReadOnlyList<CanvasItemType> All = [CanvasItemType.AppShortcut, CanvasItemType.FolderShortcut, CanvasItemType.BoardPortal];

    /// <summary>
    /// The card with <paramref name="target"/> (a path, or the id of a pad), which may be null, in the place where its type stores
    /// it. A title that only named the last target names this one.
    /// </summary>
    public static CanvasItem PointAt(CanvasItem card, string? target, bool isAutomaticTitle, BoardViewModel? board = null)
    {
        CanvasItemFields fields = CanvasItemFields.From(card);
        bool isPath = card.ItemType != CanvasItemType.BoardPortal;
        string? path = isPath && !string.IsNullOrWhiteSpace(target) ? target.Trim() : null;
        string? name = path is not null ? NameOf(path, card.ItemType == CanvasItemType.FolderShortcut)
            : !isPath && Guid.TryParse(target, out Guid pad) && board?.ResolveBoardTitle(pad) is { } title ? BoardPortalElementDefinition.AutoTitlePrefix + title
            : null;
        return (fields with
        {
            TextContent = path ?? (isPath ? null : target),
            FilePath = path,
            OriginalFileName = path is null ? null : name,
            StorageMode = path is null ? StorageMode.Inline : StorageMode.ExternalLinked,
            MimeType = null,
            FileSizeBytes = null,
            Title = isAutomaticTitle ? name ?? ElementRegistry.Default.Get(card.ItemType).NewTitle : fields.Title
        }).ToCanvasItem();
    }

    /// <summary>The folder or file name a card shows for <paramref name="path"/>.</summary>
    public static string NameOf(string path, bool isFolder)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = isFolder ? Path.GetFileName(trimmed) : Path.GetFileNameWithoutExtension(trimmed);
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }
}
