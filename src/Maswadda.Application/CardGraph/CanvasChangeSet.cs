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

    /// <summary>
    /// Pad or folder edits made in the same step (for example Ask Maswadda creating a folder): applied after the cards
    /// going forwards and reverted going backwards. Null for pure card-graph steps.
    /// </summary>
    public CanvasWorkspaceStep? Workspace { get; init; }

    public bool IsEmpty =>
        ItemsBefore.Count == 0 && ItemsAfter.Count == 0 && ConnectionsBefore.Count == 0 && ConnectionsAfter.Count == 0
        && Workspace is null;

    /// <summary>True when the step can be applied forwards again (redo); false when part of it can only be undone.</summary>
    public bool CanReapply => Workspace is null || Workspace.Apply is not null;

    /// <summary>The same change in the opposite direction.</summary>
    public CanvasChangeSet Inverse() =>
        new(Description, ItemsAfter, ItemsBefore, ConnectionsAfter, ConnectionsBefore) { Workspace = Workspace?.Inverse() };

    /// <summary>This step and <paramref name="next"/>, which was made right after it, as one step.</summary>
    public CanvasChangeSet Then(CanvasChangeSet next, string description)
    {
        ArgumentNullException.ThrowIfNull(next);
        HashSet<Guid> mine = [.. ItemsBefore.Concat(ItemsAfter).Select(i => i.Id)], theirs = [.. next.ItemsBefore.Concat(next.ItemsAfter).Select(i => i.Id)];
        HashSet<Guid> myLines = [.. ConnectionsBefore.Concat(ConnectionsAfter).Select(c => c.Id)], theirLines = [.. next.ConnectionsBefore.Concat(next.ConnectionsAfter).Select(c => c.Id)];
        return Between(
            description,
            [.. ItemsBefore, .. next.ItemsBefore.Where(i => !mine.Contains(i.Id))],
            [.. ItemsAfter.Where(i => !theirs.Contains(i.Id)), .. next.ItemsAfter],
            [.. ConnectionsBefore, .. next.ConnectionsBefore.Where(c => !myLines.Contains(c.Id))],
            [.. ConnectionsAfter.Where(c => !theirLines.Contains(c.Id)), .. next.ConnectionsAfter]);
    }

    /// <summary>
    /// The minimal step between two snapshots of the same cards and lines (value copies taken before and after an
    /// operation): cards and lines that appeared, disappeared or changed. Unchanged cards are left out.
    /// </summary>
    public static CanvasChangeSet Between(
        string description,
        IEnumerable<CanvasItem> itemsBefore,
        IEnumerable<CanvasItem> itemsAfter,
        IEnumerable<CanvasConnection> connectionsBefore,
        IEnumerable<CanvasConnection> connectionsAfter)
    {
        ArgumentNullException.ThrowIfNull(itemsBefore);
        ArgumentNullException.ThrowIfNull(itemsAfter);
        ArgumentNullException.ThrowIfNull(connectionsBefore);
        ArgumentNullException.ThrowIfNull(connectionsAfter);

        Dictionary<Guid, CanvasItem> before = itemsBefore.ToDictionary(i => i.Id);
        Dictionary<Guid, CanvasItem> after = itemsAfter.ToDictionary(i => i.Id);
        var changedBefore = new List<CanvasItem>();
        var changedAfter = new List<CanvasItem>();
        foreach ((Guid id, CanvasItem old) in before)
        {
            if (!after.TryGetValue(id, out CanvasItem? now))
            {
                changedBefore.Add(CanvasItemCopy.Clone(old));
            }
            else if (!CanvasItemCopy.SameState(old, now))
            {
                changedBefore.Add(CanvasItemCopy.Clone(old));
                changedAfter.Add(CanvasItemCopy.Clone(now));
            }
        }

        changedAfter.AddRange(after.Values.Where(a => !before.ContainsKey(a.Id)).Select(CanvasItemCopy.Clone));

        Dictionary<Guid, CanvasConnection> linesBefore = connectionsBefore.ToDictionary(c => c.Id);
        Dictionary<Guid, CanvasConnection> linesAfter = connectionsAfter.ToDictionary(c => c.Id);
        List<CanvasConnection> removedLines = linesBefore.Values.Where(c => !linesAfter.ContainsKey(c.Id)).Select(CanvasItemCopy.Clone).ToList();
        List<CanvasConnection> addedLines = linesAfter.Values.Where(c => !linesBefore.ContainsKey(c.Id)).Select(CanvasItemCopy.Clone).ToList();
        return new CanvasChangeSet(description, changedBefore, changedAfter, removedLines, addedLines);
    }
}

/// <summary>
/// The non-card part of an undo step (pads and folders). <see cref="Revert"/> undoes it; <see cref="Apply"/> does it
/// again (null when it cannot be re-done, which blocks Redo for that step with <see cref="Summary"/> as the reason).
/// </summary>
public sealed record CanvasWorkspaceStep(
    string Summary,
    Func<CancellationToken, Task>? Apply,
    Func<CancellationToken, Task>? Revert)
{
    public CanvasWorkspaceStep Inverse() => new(Summary, Revert, Apply);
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
