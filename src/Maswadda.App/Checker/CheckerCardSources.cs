using System.IO;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Checker;

/// <summary>Maps board cards to task-packet sources and finds the pad's linked repo folders (Folder shortcut cards).</summary>
public static class CheckerCardSources
{
    /// <summary>Most cards read when the whole pad is used.</summary>
    public const int MaxPadCards = 60;

    /// <summary>The packet source for one card, or null when the card carries nothing the checker can read.</summary>
    public static CodeTaskSource? ToSource(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        string text = card.TextContent ?? string.Empty;
        return card.ItemType switch
        {
            CanvasItemType.Code => new CodeTaskSource(CodeTaskSourceKind.Code, text, card.Title, (card as CodeElementViewModel)?.EffectiveCodeLanguage, card.Id),
            CanvasItemType.TaskList => new CodeTaskSource(CodeTaskSourceKind.TaskList, text, card.Title, null, card.Id),
            CanvasItemType.Text or CanvasItemType.Markdown or CanvasItemType.Callout or CanvasItemType.SectionHeader
                or CanvasItemType.BulletList or CanvasItemType.TreeView when !string.IsNullOrWhiteSpace(text) =>
                new CodeTaskSource(CodeTaskSourceKind.Text, text, card.Title, null, card.Id),
            CanvasItemType.File when card.ResolvedFilePath is { Length: > 0 } path =>
                new CodeTaskSource(CodeTaskSourceKind.File, string.Empty, card.Title, null, card.Id, path),
            _ => null
        };
    }

    /// <summary>Sources for several cards, in reading order (top to bottom, left to right).</summary>
    public static IReadOnlyList<CodeTaskSource> ToSources(IEnumerable<CanvasItemViewModel> cards) =>
        cards.OrderBy(c => c.Y).ThenBy(c => c.X)
            .Select(ToSource)
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();

    /// <summary>Folders of the Folder shortcut cards on the pad that exist on disk.</summary>
    public static IReadOnlyList<string> FolderShortcutPaths(IEnumerable<CanvasItemViewModel> cards)
    {
        var folders = new List<string>();
        foreach (CanvasItemViewModel card in cards.Where(c => c.ItemType == CanvasItemType.FolderShortcut))
        {
            string? path = card.ResolvedFilePath ?? card.TextContent;
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                string full = Path.GetFullPath(path.Trim().Trim('"'));
                if (Directory.Exists(full) && !folders.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Not a usable path.
            }
        }

        return folders;
    }
}
