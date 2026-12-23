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

/// <summary>How a sidebar section orders its pads (and, for the Folders section, its folders).</summary>
public enum PadSortMode
{
    /// <summary>The order you set by dragging or with Move up / Move down.</summary>
    Manual,

    /// <summary>Alphabetical by name.</summary>
    Name,

    /// <summary>Most recently edited first (the pad itself or any of its cards).</summary>
    RecentlyEdited
}

/// <summary>Live facts about a pad for the sidebar: when it was last edited and its open / done task counts.</summary>
public readonly record struct PadActivity(Guid BoardId, DateTimeOffset LastEditedAt, int OpenTasks, int DoneTasks);

/// <summary>Remembered sidebar layout: sort mode and collapsed state of each top-level section.</summary>
public sealed record SidebarPreferences
{
    public const string StorageKey = "sidebar";

    public PadSortMode PinnedSort { get; init; } = PadSortMode.Manual;
    public PadSortMode FoldersSort { get; init; } = PadSortMode.Manual;
    public PadSortMode PadsSort { get; init; } = PadSortMode.Manual;
    public bool PinnedCollapsed { get; init; }
    public bool FoldersCollapsed { get; init; }
    public bool PadsCollapsed { get; init; }
}
