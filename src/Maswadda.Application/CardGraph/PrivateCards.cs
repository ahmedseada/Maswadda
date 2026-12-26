using Maswadda.Domain.Enums;

namespace Maswadda.Application.CardGraph;

/// <summary>Cards whose content no model, agent or index reads by itself: secrets, conversations, what the user kept from the clipboard, and commands.</summary>
public static class PrivateCards
{
    public static bool Has(CanvasItemType type) =>
        type is CanvasItemType.Secret or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command;
}
