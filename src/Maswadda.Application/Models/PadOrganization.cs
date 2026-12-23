namespace Maswadda.Application.Models;

/// <summary>The kinds of sidebar sections a pad can be shown in.</summary>
public enum PadSectionKind
{
    /// <summary>The shortcut list at the top. A pinned pad also stays in its home section.</summary>
    Pinned,

    /// <summary>A user folder (group) of pads.</summary>
    Folder,

    /// <summary>Pads that belong to no folder.</summary>
    Ungrouped
}

/// <summary>Identifies one sidebar section: Pinned, Ungrouped, or a specific folder.</summary>
public readonly record struct PadSectionRef(PadSectionKind Kind, Guid? FolderId = null)
{
    public static PadSectionRef Pinned { get; } = new(PadSectionKind.Pinned);

    public static PadSectionRef Ungrouped { get; } = new(PadSectionKind.Ungrouped);

    public static PadSectionRef Folder(Guid folderId) => new(PadSectionKind.Folder, folderId);
}

/// <summary>A new sort position for one pad or folder; only changed rows are written.</summary>
public readonly record struct SortOrderAssignment(Guid Id, int SortOrder);
