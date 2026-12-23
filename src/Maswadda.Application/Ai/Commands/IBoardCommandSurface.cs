using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>
/// The open pad as Ask Maswadda sees it: a snapshot to plan against and the few mutations the fixed action set
/// needs (plus their inverses, for undo). The WPF app implements it over the board and sidebar view models.
/// </summary>
public interface IBoardCommandSurface
{
    /// <summary>A snapshot of the open pad, or null when no pad is open.</summary>
    BoardCommandBoardState? CaptureState();

    /// <summary>Applies new position, fold, task and colour values to existing cards, and persists them.</summary>
    Task UpdateItemsAsync(IReadOnlyList<BoardCommandItemState> states, CancellationToken ct = default);

    /// <summary>Creates a card on the open pad and returns its id.</summary>
    Task<Guid> CreateItemAsync(CanvasItemType type, string title, string? text, double x, double y, CancellationToken ct = default);

    /// <summary>Deletes cards this command created (only used by undo).</summary>
    Task DeleteCreatedItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default);

    /// <summary>Links two cards and returns the connection id.</summary>
    Task<Guid> ConnectAsync(Guid fromItemId, Guid toItemId, CancellationToken ct = default);

    /// <summary>Removes a link this command created (only used by undo).</summary>
    Task DeleteConnectionAsync(Guid connectionId, CancellationToken ct = default);

    /// <summary>Creates a sidebar folder and returns its id.</summary>
    Task<Guid> CreateFolderAsync(string name, CancellationToken ct = default);

    /// <summary>Deletes a folder this command created (only used by undo, after its pads moved back).</summary>
    Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default);

    /// <summary>Moves a pad into a folder, or out of any folder with null.</summary>
    Task MovePadToFolderAsync(Guid padId, Guid? folderId, CancellationToken ct = default);
}
