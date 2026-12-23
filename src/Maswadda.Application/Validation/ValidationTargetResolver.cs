using Maswadda.Domain.Enums;

namespace Maswadda.Application.Validation;

/// <summary>The parts of a card that decide what "Run tests" validates.</summary>
public sealed record CardValidationInfo(
    Guid Id,
    CanvasItemType Type,
    string Title,
    string? Text,
    string? CodeLanguage,
    string? FolderPath);

/// <summary>
/// Decides what a card validates: a FolderShortcut card validates its folder; a Code card connected to a
/// FolderShortcut validates that folder (and, when the card's title names a file in it, e.g. "src/Calc.cs", the card's
/// code replaces that file in the sandbox only); any other Code card is built as a stand-alone snippet.
/// </summary>
public static class ValidationTargetResolver
{
    public static bool CanValidate(CanvasItemType type) => type is CanvasItemType.Code or CanvasItemType.FolderShortcut;

    public static ValidationRequest? Resolve(
        CardValidationInfo card,
        IReadOnlyList<string> linkedFolders,
        ValidationRunOptions options,
        bool includeUncommittedChanges,
        out string? problem)
    {
        problem = null;
        switch (card.Type)
        {
            case CanvasItemType.FolderShortcut:
            {
                string? folder = card.FolderPath?.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    problem = $"The folder of '{card.Title}' was not found: {folder}";
                    return null;
                }

                return ValidationRequest.ForFolder(folder, options) with { IncludeUncommittedChanges = includeUncommittedChanges };
            }

            case CanvasItemType.Code:
            {
                string? folder = linkedFolders.Select(f => f?.Trim().Trim('"')).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f));
                if (folder is null)
                {
                    return ValidationRequest.ForSnippet(card.CodeLanguage, card.Text ?? string.Empty, options);
                }

                IReadOnlyList<WorkspaceOverlayFile> overlays = TargetFileFor(card.Title, folder) is { } relative && card.Text is not null
                    ? [new WorkspaceOverlayFile(relative, card.Text)]
                    : [];
                return ValidationRequest.ForFolder(folder, options) with { Overlays = overlays, IncludeUncommittedChanges = includeUncommittedChanges };
            }

            default:
                problem = "Run tests works on Code cards and FolderShortcut (project folder) cards.";
                return null;
        }
    }

    /// <summary>The card title as a relative file path inside <paramref name="folder"/>, when that file exists.</summary>
    public static string? TargetFileFor(string? title, string folder)
    {
        string? candidate = title?.Trim().Trim('"', '`').Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(candidate) || Path.IsPathRooted(candidate) || !Path.HasExtension(candidate) ||
            candidate.Split(Path.DirectorySeparatorChar).Any(part => part is ".." or "."))
        {
            return null;
        }

        try
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, candidate));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? candidate : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
