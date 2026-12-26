using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Services;

/// <summary>Determines whether an item supports an in-app quick preview and resolves its payload.</summary>
public sealed class QuickPreviewResolver
{
    private readonly IVaultStorageService _vault;

    public QuickPreviewResolver(IVaultStorageService vault)
    {
        _vault = vault;
    }

    /// <param name="fileExists">Asks for a file in place of the disk, for a caller that cannot wait for it; the same for folders.</param>
    public PreviewDescriptor Resolve(CanvasItem item, Func<string, bool>? fileExists = null, Func<string, bool>? folderExists = null)
    {
        if (item.ItemType is CanvasItemType.Link or CanvasItemType.EmbedBrowser)
        {
            return new PreviewDescriptor(PreviewKind.Web, true, item.Title, item.TextContent, item.TextContent);
        }

        if (item.ItemType is CanvasItemType.Text or CanvasItemType.Code or CanvasItemType.BulletList
            or CanvasItemType.TreeView or CanvasItemType.TaskList or CanvasItemType.Markdown
            or CanvasItemType.Callout)
        {
            return new PreviewDescriptor(PreviewKind.Text, true, item.Title, item.FilePath, item.TextContent);
        }

        if (item.ItemType == CanvasItemType.FolderShortcut)
        {
            string? folderPath = item.FilePath ?? item.TextContent;
            return new PreviewDescriptor(
                PreviewKind.None,
                false,
                item.Title,
                folderPath,
                item.TextContent,
                string.IsNullOrWhiteSpace(folderPath) ? "No folder is chosen yet." : "Folder shortcut — click Reveal in Explorer or Open to browse files.");
        }

        if (item.ItemType == CanvasItemType.AppShortcut)
        {
            return new PreviewDescriptor(
                PreviewKind.None,
                false,
                item.Title,
                item.FilePath ?? item.TextContent,
                item.TextContent,
                "App shortcut — click Open in Default App to launch this application.");
        }

        if (string.IsNullOrWhiteSpace(item.FilePath))
        {
            return new PreviewDescriptor(PreviewKind.None, false, item.Title, null, item.TextContent,
                "No file path is attached to this item.");
        }

        string resolvedPath = _vault.ResolveAbsolutePath(item.FilePath);
        if (!(fileExists ?? File.Exists)(resolvedPath))
        {
            return new PreviewDescriptor(PreviewKind.None, false, item.Title, resolvedPath, item.TextContent,
                "File was not found on disk. It may have been moved or deleted.");
        }

        PreviewKind kind = item.ItemType switch
        {
            CanvasItemType.Image => PreviewKind.Image,
            CanvasItemType.Audio => PreviewKind.Audio,
            CanvasItemType.Video => PreviewKind.Video,
            CanvasItemType.Pdf => PreviewKind.Pdf,
            _ => PreviewKind.None
        };

        return kind == PreviewKind.None
            ? new PreviewDescriptor(PreviewKind.None, false, item.Title, resolvedPath, item.TextContent,
                "This file type opens best in its default Windows application.")
            : new PreviewDescriptor(kind, true, item.Title, resolvedPath, item.TextContent);
    }
}
