using System.IO;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;

namespace Maswadda.App.ProjectFolders;

/// <summary>
/// The one place that decides which project folder work started from a pad uses: the folder of the card itself (a Folder
/// card, or a Folder card connected to it), then the pad's linked folder, then what the feature adds (the last one used,
/// the pad's other Folder cards). A folder that no longer exists is never offered.
/// </summary>
public static class ProjectFolderOrder
{
    /// <summary>The folders to offer for <paramref name="cards"/>, the default first.</summary>
    public static IReadOnlyList<string> For(BoardViewModel board, IEnumerable<CanvasItemViewModel> cards, params IEnumerable<string?> others)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(cards);
        return Existing([.. cards.SelectMany(card => CardFolders(board, card)), board.ProjectFolder, .. others]);
    }

    /// <summary>The pad's linked folder while it exists, else null.</summary>
    public static string? PadFolder(BoardViewModel board) => Existing([board.ProjectFolder]).FirstOrDefault();

    /// <summary>The existing folders of the card itself: its own when it is a Folder card, else those of the Folder cards connected to it.</summary>
    public static IReadOnlyList<string> CardFolders(BoardViewModel board, CanvasItemViewModel card) =>
        card.IsFolderShortcutCard
            ? Existing([PathOf(card)])
            : Existing(board.Connections
                .Select(c => c.Source.Id == card.Id ? c.Target : c.Target.Id == card.Id ? c.Source : null)
                .Where(other => other?.IsFolderShortcutCard == true)
                .Select(other => PathOf(other!)));

    /// <summary>The path on a Folder card, whether or not it exists.</summary>
    public static string? PathOf(CanvasItemViewModel card)
    {
        string? path = card.ResolvedFilePath ?? card.TextContent;
        return string.IsNullOrWhiteSpace(path) ? null : path.Trim().Trim('"');
    }

    /// <summary>The full paths of the folders that exist, each once, in the given order.</summary>
    public static IReadOnlyList<string> Existing(IEnumerable<string?> paths) =>
        paths.Select(FullPathIfExists)
            .Where(path => path is not null)
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string? FullPathIfExists(string? path)
    {
        string trimmed = path?.Trim().Trim('"') ?? string.Empty;
        return Path.IsPathFullyQualified(trimmed) && QuickDisk.FolderExists(trimmed)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed))
            : null;
    }
}
