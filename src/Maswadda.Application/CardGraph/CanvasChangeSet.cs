using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// One undoable step over cards and connection lines, stored as value snapshots of the state before and after.
/// An item only in <see cref="ItemsBefore"/> was deleted, only in <see cref="ItemsAfter"/> was created, in both was
/// changed (possibly moved to another pad). The same holds for connections. Undo applies it backwards, redo forwards.
/// </summary>
public sealed record CanvasChangeSet(
    string Description,
    IReadOnlyList<CanvasItem> ItemsBefore,
    IReadOnlyList<CanvasItem> ItemsAfter,
    IReadOnlyList<CanvasConnection> ConnectionsBefore,
    IReadOnlyList<CanvasConnection> ConnectionsAfter)
{
    /// <summary>Every pad whose cards or lines this change touches (so open views can refresh).</summary>
    public IReadOnlySet<Guid> AffectedBoardIds { get; } =
        ItemsBefore.Select(i => i.BoardId)
            .Concat(ItemsAfter.Select(i => i.BoardId))
            .Concat(ConnectionsBefore.Select(c => c.BoardId))
            .Concat(ConnectionsAfter.Select(c => c.BoardId))
            .ToHashSet();

    public bool IsEmpty =>
        ItemsBefore.Count == 0 && ItemsAfter.Count == 0 && ConnectionsBefore.Count == 0 && ConnectionsAfter.Count == 0;

    /// <summary>The same change in the opposite direction.</summary>
    public CanvasChangeSet Inverse() =>
        new(Description, ItemsAfter, ItemsBefore, ConnectionsAfter, ConnectionsBefore);
}

/// <summary>Writes a <see cref="CanvasChangeSet"/> to the repositories, forwards (redo) or backwards (undo).</summary>
public static class CanvasChangeApplier
{
    /// <summary>
    /// Moves storage from the change's "before" state to its "after" state: removes lines that disappear, deletes
    /// items that disappear (and items that change pad, which are re-inserted), upserts the "after" items, then
    /// saves the lines that appear. Vault files are never deleted, so every step stays reversible.
    /// </summary>
    public static async Task ApplyAsync(
        CanvasChangeSet change,
        ICanvasItemRepository items,
        IConnectionRepository connections,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(connections);

        HashSet<Guid> connectionsAfter = change.ConnectionsAfter.Select(c => c.Id).ToHashSet();
        foreach (CanvasConnection removed in change.ConnectionsBefore.Where(c => !connectionsAfter.Contains(c.Id)))
        {
            await connections.DeleteAsync(removed.Id, ct).ConfigureAwait(false);
        }

        Dictionary<Guid, CanvasItem> after = change.ItemsAfter.ToDictionary(i => i.Id);
        List<Guid> toDelete = [];
        foreach (CanvasItem before in change.ItemsBefore)
        {
            if (!after.TryGetValue(before.Id, out CanvasItem? next) || next.BoardId != before.BoardId)
            {
                toDelete.Add(before.Id);
            }
        }

        if (toDelete.Count > 0)
        {
            await items.DeleteBatchAsync(toDelete, ct).ConfigureAwait(false);
        }

        if (change.ItemsAfter.Count > 0)
        {
            await items.SaveBatchAsync([.. change.ItemsAfter.Select(CanvasItemCopy.Clone)], ct).ConfigureAwait(false);
        }

        HashSet<Guid> connectionsBefore = change.ConnectionsBefore.Select(c => c.Id).ToHashSet();
        foreach (CanvasConnection added in change.ConnectionsAfter)
        {
            // A line kept on both sides may have been cascaded away by a pad change of one of its cards: save it again.
            if (!connectionsBefore.Contains(added.Id) || toDelete.Contains(added.SourceItemId) || toDelete.Contains(added.TargetItemId))
            {
                await connections.SaveAsync(CanvasItemCopy.Clone(added), ct).ConfigureAwait(false);
            }
        }
    }
}
