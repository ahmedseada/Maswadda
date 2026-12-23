using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Persists a <see cref="CardGraphChange"/> (and therefore its undo, <see cref="CardGraphChange.Invert"/>): removes
/// connections, removes cards, saves added and updated cards, then saves new connections. Removing cards never touches
/// vault files, so an undo can bring them back intact.
/// </summary>
// WAVE2-MERGE: B1 owns the global Undo/Redo stack; push (change, change.Invert()) there and let it call ApplyAsync.
public sealed class CardGraphChangeApplier
{
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;

    public CardGraphChangeApplier(ICanvasItemRepository items, IConnectionRepository connections)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public async Task ApplyAsync(CardGraphChange change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        foreach (CanvasConnection connection in change.RemovedConnections)
        {
            await _connections.DeleteAsync(connection.Id, ct);
        }

        if (change.RemovedItems.Count > 0)
        {
            List<Guid> ids = change.RemovedItems.Select(i => i.Id).ToList();
            await _connections.DeleteForItemsAsync(ids, ct);
            await _items.DeleteBatchAsync(ids, ct);
        }

        List<CanvasItem> saved = change.AddedItems.Concat(change.UpdatedItems.Select(u => u.After)).ToList();
        if (saved.Count > 0)
        {
            await _items.SaveBatchAsync(saved, ct);
        }

        foreach (CanvasConnection connection in change.AddedConnections)
        {
            await _connections.SaveAsync(connection, ct);
        }
    }
}
