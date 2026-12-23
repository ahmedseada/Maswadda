using Maswadda.Application.Ports;

namespace Maswadda.Application.CardGraph;

/// <summary>Raised after a change was recorded, undone or redone.</summary>
public sealed record CanvasChangeEvent(CanvasChangeSet Change, CanvasChangeKind Kind);

/// <summary>What happened to a <see cref="CanvasChangeSet"/>.</summary>
public enum CanvasChangeKind
{
    Applied = 0,
    Undone = 1,
    Redone = 2
}

/// <summary>Undo/redo stack of card-graph changes (merges, splits, moves, layouts, generated cards).</summary>
public interface ICanvasChangeHistory
{
    event Action<CanvasChangeEvent>? Changed;

    bool CanUndo { get; }
    bool CanRedo { get; }

    /// <summary>Description of the step Undo would revert, or null.</summary>
    string? UndoDescription { get; }

    /// <summary>Description of the step Redo would re-apply, or null.</summary>
    string? RedoDescription { get; }

    /// <summary>Records a change that was already written to storage (clears the redo stack).</summary>
    void Record(CanvasChangeSet change);

    /// <summary>Reverts the latest change; returns it, or null when there is nothing to undo.</summary>
    Task<CanvasChangeSet?> UndoAsync(CancellationToken ct = default);

    /// <summary>Re-applies the latest undone change; returns it, or null when there is nothing to redo.</summary>
    Task<CanvasChangeSet?> RedoAsync(CancellationToken ct = default);
}

// WAVE2-MERGE: B1 owns app-wide Undo/Redo (Ctrl+Z / Ctrl+Y). Wire it to this history (or fold these change sets into
// B1's stack) so merges, splits, auto-file moves and organiser layouts undo with the same shortcut.

/// <summary>Bounded in-memory <see cref="ICanvasChangeHistory"/> writing through the repositories.</summary>
public sealed class CanvasChangeHistory : ICanvasChangeHistory
{
    private const int MaxDepth = 50;

    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly LinkedList<CanvasChangeSet> _undo = new();
    private readonly Stack<CanvasChangeSet> _redo = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CanvasChangeHistory(ICanvasItemRepository items, IConnectionRepository connections)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    public event Action<CanvasChangeEvent>? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoDescription => _undo.Last?.Value.Description;
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    public void Record(CanvasChangeSet change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsEmpty)
        {
            return;
        }

        _undo.AddLast(change);
        while (_undo.Count > MaxDepth)
        {
            _undo.RemoveFirst();
        }

        _redo.Clear();
        Changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Applied));
    }

    public async Task<CanvasChangeSet?> UndoAsync(CancellationToken ct = default)
    {
        CanvasChangeSet? change;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            change = _undo.Last?.Value;
            if (change is null)
            {
                return null;
            }

            await CanvasChangeApplier.ApplyAsync(change.Inverse(), _items, _connections, ct).ConfigureAwait(false);
            _undo.RemoveLast();
            _redo.Push(change);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Undone));
        return change;
    }

    public async Task<CanvasChangeSet?> RedoAsync(CancellationToken ct = default)
    {
        CanvasChangeSet? change;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_redo.Count == 0)
            {
                return null;
            }

            change = _redo.Peek();
            await CanvasChangeApplier.ApplyAsync(change, _items, _connections, ct).ConfigureAwait(false);
            _redo.Pop();
            _undo.AddLast(change);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Redone));
        return change;
    }
}
