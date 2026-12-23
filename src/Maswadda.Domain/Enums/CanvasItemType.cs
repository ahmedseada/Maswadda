namespace Maswadda.Domain.Enums;

/// <summary>Supported spatial item kinds placed on a scratchpad board.</summary>
public enum CanvasItemType
{
    Text = 0,
    Image = 1,
    Audio = 2,
    Video = 3,
    Pdf = 4,
    File = 5,
    Link = 6,
    Code = 7,
    BulletList = 8,
    TreeView = 9,
    TaskList = 10,
    FolderShortcut = 11,
    AppShortcut = 12,
    BoardPortal = 13,
    Markdown = 14,
    SectionHeader = 15,
    Callout = 16,
    EmbedBrowser = 17
}
