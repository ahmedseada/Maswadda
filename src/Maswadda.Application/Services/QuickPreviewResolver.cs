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

    public PreviewDescriptor Resolve(CanvasItem item)
    {
        if (item.ItemType is CanvasItemType.Text or CanvasItemType.Link)
        {
            return new PreviewDescriptor(PreviewKind.Text, true, item.Title, item.FilePath, item.TextContent);
        }

        if (string.IsNullOrWhiteSpace(item.FilePath))
        {
            return new PreviewDescriptor(PreviewKind.None, false, item.Title, null, item.TextContent,
                "No file path is attached to this item.");
        }

        string resolvedPath = _vault.ResolveAbsolutePath(item.FilePath);
        if (!File.Exists(resolvedPath))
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
