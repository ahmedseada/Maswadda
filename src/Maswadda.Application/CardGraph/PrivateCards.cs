using Maswadda.Domain.Enums;

namespace Maswadda.Application.CardGraph;

/// <summary>Cards whose content no model, agent or index reads by itself: secrets, conversations with models and with people, what the user kept from the clipboard, commands, jobs of a coding agent, terminals, servers, what a folder holds, load tests, projects on a server, and accounts (which store nothing; whatever lands there stays there).</summary>
public static class PrivateCards
{
    public static bool Has(CanvasItemType type) =>
        type is CanvasItemType.Secret or CanvasItemType.Chat or CanvasItemType.ClipboardShelf or CanvasItemType.Command or CanvasItemType.Account or CanvasItemType.AgenticCode or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.TodoFinder or CanvasItemType.LoadTest or CanvasItemType.Deploy;
}
