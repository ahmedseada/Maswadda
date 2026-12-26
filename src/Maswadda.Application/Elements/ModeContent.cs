using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements;

/// <summary>What the modes of one element hold: modes with the same name show the same content.</summary>
public static class ModeContent
{
    /// <summary>The name in a card's metadata for the content that its mode does not show now.</summary>
    public static string NameOf(CanvasItemType mode) => mode switch
    {
        CanvasItemType.BulletList or CanvasItemType.TaskList or CanvasItemType.TreeView => "mode.Rows",
        CanvasItemType.Calendar or CanvasItemType.Agenda => "mode.Events",
        _ => $"mode.{mode}"
    };
}
