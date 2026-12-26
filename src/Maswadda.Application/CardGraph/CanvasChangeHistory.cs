using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.CardGraph;

/// <summary>Raised after a change was recorded, undone or redone.</summary>
/// <param name="Change">The step as recorded (for an undo, the view moves to its "before" state).</param>
/// <param name="Kind">What happened.</param>
/// <param name="PadId">The pad whose history holds the step.</param>
public sealed record CanvasChangeEvent(CanvasChangeSet Change, CanvasChangeKind Kind, Guid PadId);

/// <summary>What happened to a <see cref="CanvasChangeSet"/>.</summary>
public enum CanvasChangeKind
{
    Applied = 0,
    Undone = 1,
    Redone = 2
}

/// <summary>
/// The ONE undo/redo history of the app (Ctrl+Z / Ctrl+Y): one stack per pad, holding every card-graph step — card
/// create, delete, move, resize, style, fold, task, frameless and reactions, conversions (Convert / Split / Combine),
/// merges, organiser layouts, moves between pads and Ask Maswadda runs. <see cref="CanUndo"/>, <see cref="UndoAsync"/>
/// and the rest act on <see cref="ActivePadId"/> (the open pad).
/// </summary>
public interface ICanvasChangeHistory
{
    event Action<CanvasChangeEvent>? Changed;

    /// <summary>The pad whose stack Undo/Redo use (the open pad); null falls back to the pad recorded last.</summary>
    Guid? ActivePadId { get; set; }

    bool CanUndo { get; }
    bool CanRedo { get; }

    /// <summary>Description of the step Undo would revert, or null.</summary>
    string? UndoDescription { get; }

    /// <summary>Description of the step Redo would re-apply, or null.</summary>
    string? RedoDescription { get; }

    /// <summary>Why Redo is unavailable although a step was undone (part of it can only be undone), else null.</summary>
    string? RedoBlockedReason { get; }

    /// <summary>
    /// Records a change that was already written to storage on <paramref name="pad"/>, or on the active pad when it is null
    /// (clears that pad's redo stack).
    /// </summary>
    void Record(CanvasChangeSet change, Guid? pad = null);

    /// <summary>
    /// Makes the two newest steps of a pad one step named <paramref name="description"/>, so one Undo takes both back. They stay
    /// apart when there is another step between them or somebody else changed their cards since. Returns the step that holds
    /// <paramref name="last"/>.
    /// </summary>
    CanvasChangeSet Join(CanvasChangeSet earlier, CanvasChangeSet last, string description);

    /// <summary>
    /// Somebody else changed or deleted cards or lines of a pad (a guest of a shared pad). Their changes are no steps here;
    /// steps that touch the same cards can no longer be undone or redone, because that would take the other change back too.
    /// </summary>
    void ChangedByOthers(Guid padId, IReadOnlyCollection<Guid> changed, IReadOnlyCollection<Guid> deleted, string who);

    /// <summary>Reverts the latest change of the active pad; returns it, or null when there is nothing to undo.</summary>
    /// <exception cref="StepChangedByOthersException">Somebody else changed its cards since. The step is dropped, so the next call takes the one before it.</exception>
    Task<CanvasChangeSet?> UndoAsync(CancellationToken ct = default);

    /// <summary>Re-applies the latest undone change of the active pad; returns it, or null when there is nothing to redo.</summary>
    /// <exception cref="StepChangedByOthersException">As for <see cref="UndoAsync"/>.</exception>
    Task<CanvasChangeSet?> RedoAsync(CancellationToken ct = default);

    /// <summary>Forgets a pad's steps without touching storage (the pad itself was deleted).</summary>
    void ForgetPad(Guid padId);

    /// <summary>
    /// Expires every step (the app is closing): vault files kept only so a deletion could be undone are released now.
    /// </summary>
    Task ExpireAllAsync(CancellationToken ct = default);

    /// <summary>
    /// The same history for a window of its own: the same steps and the same <see cref="Changed"/> event, but Undo and Redo act
    /// on the pad of that window.
    /// </summary>
    ICanvasChangeHistory ForWindow();
}

/// <summary>A step was not undone or redone; <see cref="Exception.Message"/> is written for the user.</summary>
public sealed class StepChangedByOthersException(string message) : InvalidOperationException(message);

/// <summary>
/// Bounded in-memory <see cref="ICanvasChangeHistory"/> writing through the repositories. Deleting a card never deletes
/// its vault file; the file is released (deleted when no card still uses it) only when the step that removed the card
/// expires: it falls off the bottom of the stack, a new action discards it from the redo stack, or the app closes.
/// </summary>
public sealed class CanvasChangeHistory : ICanvasChangeHistory
{
    /// <summary>Steps kept per pad.</summary>
    public const int MaxDepth = 100;

    /// <summary>Waits between attempts to delete a vault file that is briefly in use (a thumbnail still being read).</summary>
    private static readonly TimeSpan[] ReleaseRetryDelays =
        [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(900)];

    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly IVaultStorageService? _vault;
    private readonly ILogger _logger;
    private readonly Dictionary<Guid, PadStacks> _pads;
    private readonly object _sync;
    private readonly CanvasChangeHistory _all;
    private Action<CanvasChangeEvent>? _changed;
    private Guid? _lastRecordedPad;

    public CanvasChangeHistory(
        ICanvasItemRepository items,
        IConnectionRepository connections,
        IVaultStorageService? vault = null,
        ILogger<CanvasChangeHistory>? logger = null)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _vault = vault;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        (_pads, _sync, _all) = ([], new object(), this);
    }

    private CanvasChangeHistory(CanvasChangeHistory all) =>
        (_items, _connections, _vault, _logger, _pads, _sync, _all) = (all._items, all._connections, all._vault, all._logger, all._pads, all._sync, all);

    public event Action<CanvasChangeEvent>? Changed
    {
        add => _all._changed += value;
        remove => _all._changed -= value;
    }

    public ICanvasChangeHistory ForWindow() => new CanvasChangeHistory(_all);

    public Guid? ActivePadId { get; set; }

    public bool CanUndo => Peek(s => s.Undo.Last?.Value) is not null;

    public bool CanRedo => Peek(s => s.Redo.Count > 0 ? s.Redo.Peek() : null) is { CanReapply: true };

    public string? UndoDescription => Peek(s => s.Undo.Last?.Value)?.Description;

    public string? RedoDescription => Peek(s => s.Redo.Count > 0 ? s.Redo.Peek() : null)?.Description;

    public string? RedoBlockedReason => Peek(s => s.Redo.Count > 0 ? s.Redo.Peek() : null) is { CanReapply: false } blocked
        ? $"“{blocked.Description}” can't be redone: {blocked.Workspace?.Summary}"
        : null;

    /// <summary>Number of undo steps of a pad (tests and diagnostics).</summary>
    public int UndoCount(Guid padId)
    {
        lock (_sync)
        {
            return _pads.TryGetValue(padId, out PadStacks? s) ? s.Undo.Count : 0;
        }
    }

    public void Record(CanvasChangeSet change, Guid? pad = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.IsEmpty)
        {
            return;
        }

        Guid owner = pad ?? ActivePadId ?? change.AffectedBoardIds.FirstOrDefault();
        var expired = new List<(CanvasChangeSet Step, bool Undone)>();
        lock (_sync)
        {
            PadStacks stacks = StacksFor(owner);
            stacks.Undo.AddLast(change);
            while (stacks.Undo.Count > MaxDepth)
            {
                expired.Add((stacks.Undo.First!.Value, false));
                stacks.Undo.RemoveFirst();
            }

            while (stacks.Redo.Count > 0)
            {
                expired.Add((stacks.Redo.Pop(), true));
            }

            _lastRecordedPad = owner;
        }

        _all._changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Applied, owner));
        if (expired.Count > 0)
        {
            _ = ReleaseSafeAsync(expired, CancellationToken.None);
        }
    }

    public CanvasChangeSet Join(CanvasChangeSet earlier, CanvasChangeSet last, string description)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(last);
        lock (_sync)
        {
            foreach (PadStacks stacks in _pads.Values)
            {
                if (ReferenceEquals(stacks.Undo.Last?.Value, last) && ReferenceEquals(stacks.Undo.Last?.Previous?.Value, earlier)
                    && !stacks.ByOthers.TryGetValue(earlier, out _) && !stacks.ByOthers.TryGetValue(last, out _))
                {
                    CanvasChangeSet both = earlier.Then(last, description);
                    stacks.Undo.RemoveLast();
                    stacks.Undo.Last!.Value = both;
                    return both;
                }
            }
        }

        return last;
    }

    public void ChangedByOthers(Guid padId, IReadOnlyCollection<Guid> changed, IReadOnlyCollection<Guid> deleted, string who)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(deleted);
        lock (_sync)
        {
            if (!_pads.TryGetValue(padId, out PadStacks? stacks))
            {
                return;
            }

            foreach (CanvasChangeSet step in stacks.Undo.Concat(stacks.Redo).Where(Touches))
            {
                stacks.ByOthers.AddOrUpdate(step, who);
            }
        }

        bool Touches(CanvasChangeSet step) =>
            step.ItemsBefore.Concat(step.ItemsAfter).Any(i => changed.Contains(i.Id) || deleted.Contains(i.Id))
            || step.ConnectionsBefore.Concat(step.ConnectionsAfter).Any(l => changed.Contains(l.Id) || deleted.Contains(l.SourceItemId) || deleted.Contains(l.TargetItemId));
    }

    /// <summary>Inside <see cref="_sync"/>: drops the step and says why, when somebody else changed its cards since.</summary>
    private void DropIfChangedByOthers(PadStacks? stacks, CanvasChangeSet? step, bool undone)
    {
        if (stacks is null || step is null || !stacks.ByOthers.TryGetValue(step, out string? who))
        {
            return;
        }

        if (undone)
        {
            stacks.Redo.Pop();
        }
        else
        {
            stacks.Undo.RemoveLast();
        }

        _ = ReleaseSafeAsync([(step, undone)], CancellationToken.None);
        throw new StepChangedByOthersException($"“{step.Description}” was left as it is, because {who} changed the same card since.");
    }

    public async Task<CanvasChangeSet?> UndoAsync(CancellationToken ct = default)
    {
        Guid pad = CurrentPad();
        CanvasChangeSet? change = await CardWrites.OneByOneAsync(_items, () => UndoCoreAsync(pad, ct), ct);
        if (change is not null)
        {
            _all._changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Undone, pad));
        }

        return change;
    }

    private async Task<CanvasChangeSet?> UndoCoreAsync(Guid pad, CancellationToken ct)
    {
        // No ConfigureAwait(false): the caller (the UI) gets its context back, and workspace steps touch the UI.
        CanvasChangeSet? change;
        lock (_sync)
        {
            change = _pads.TryGetValue(pad, out PadStacks? s) ? s.Undo.Last?.Value : null;
            DropIfChangedByOthers(s, change, undone: false);
        }

        if (change is null)
        {
            return null;
        }

        CanvasChangeSet inverse = change.Inverse();
        await CanvasChangeApplier.ApplyAsync(inverse, _items, _connections, ct);
        if (inverse.Workspace?.Apply is { } revertWorkspace)
        {
            await revertWorkspace(ct);
        }

        lock (_sync)
        {
            PadStacks stacks = StacksFor(pad);
            if (ReferenceEquals(stacks.Undo.Last?.Value, change))
            {
                stacks.Undo.RemoveLast();
            }

            stacks.Redo.Push(change);
        }

        return change;
    }

    public async Task<CanvasChangeSet?> RedoAsync(CancellationToken ct = default)
    {
        Guid pad = CurrentPad();
        CanvasChangeSet? change = await CardWrites.OneByOneAsync(_items, () => RedoCoreAsync(pad, ct), ct);
        if (change is not null)
        {
            _all._changed?.Invoke(new CanvasChangeEvent(change, CanvasChangeKind.Redone, pad));
        }

        return change;
    }

    private async Task<CanvasChangeSet?> RedoCoreAsync(Guid pad, CancellationToken ct)
    {
        CanvasChangeSet? change;
        lock (_sync)
        {
            change = _pads.TryGetValue(pad, out PadStacks? s) && s.Redo.Count > 0 ? s.Redo.Peek() : null;
            DropIfChangedByOthers(s, change, undone: true);
        }

        if (change is null || !change.CanReapply)
        {
            return null;
        }

        await CanvasChangeApplier.ApplyAsync(change, _items, _connections, ct);
        if (change.Workspace?.Apply is { } applyWorkspace)
        {
            await applyWorkspace(ct);
        }

        lock (_sync)
        {
            PadStacks stacks = StacksFor(pad);
            if (stacks.Redo.Count > 0 && ReferenceEquals(stacks.Redo.Peek(), change))
            {
                stacks.Redo.Pop();
            }

            stacks.Undo.AddLast(change);
        }

        return change;
    }

    public void ForgetPad(Guid padId)
    {
        lock (_sync)
        {
            _pads.Remove(padId);
        }
    }

    public async Task ExpireAllAsync(CancellationToken ct = default)
    {
        var expired = new List<(CanvasChangeSet Step, bool Undone)>();
        lock (_sync)
        {
            foreach (PadStacks stacks in _pads.Values)
            {
                expired.AddRange(stacks.Undo.Select(s => (s, false)));
                expired.AddRange(stacks.Redo.Select(s => (s, true)));
            }

            _pads.Clear();
        }

        await ReleaseSafeAsync(expired, ct);
    }

    /// <summary>
    /// The vault files an expired step was keeping alive: files of cards that are gone in the step's current state
    /// (deleted cards of a done step, created cards of an undone one, the old copy of a card moved to another pad).
    /// </summary>
    public static IReadOnlyList<CanvasItem> FilesHeldBy(CanvasChangeSet step, bool undone)
    {
        ArgumentNullException.ThrowIfNull(step);
        IReadOnlyList<CanvasItem> inactive = undone ? step.ItemsAfter : step.ItemsBefore;
        IReadOnlyList<CanvasItem> active = undone ? step.ItemsBefore : step.ItemsAfter;
        HashSet<string> stillUsed = active
            .Where(IsVaultFile)
            .Select(i => i.FilePath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An original picture that a card replaced is never deleted: only the files of cards that left the pad are.
        HashSet<(Guid Id, Guid BoardId)> replaced = undone ? [] : active.Select(i => (i.Id, i.BoardId)).ToHashSet();
        return inactive.Where(i => IsVaultFile(i) && !stillUsed.Contains(i.FilePath!) && !replaced.Contains((i.Id, i.BoardId))).ToList();
    }

    private static bool IsVaultFile(CanvasItem item) =>
        item.StorageMode == StorageMode.VaultManaged && !string.IsNullOrWhiteSpace(item.FilePath);

    private async Task ReleaseSafeAsync(IReadOnlyList<(CanvasChangeSet Step, bool Undone)> expired, CancellationToken ct)
    {
        if (_vault is null)
        {
            return;
        }

        foreach ((CanvasChangeSet step, bool undone) in expired)
        {
            foreach (CanvasItem held in FilesHeldBy(step, undone))
            {
                try
                {
                    // Keep the file while any card of its pad still uses it (a duplicate, or the card came back).
                    IReadOnlyList<CanvasItem> live = await _items.GetByBoardIdAsync(held.BoardId, ct).ConfigureAwait(false);
                    if (live.Any(i => string.Equals(i.FilePath, held.FilePath, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    await DeleteWithRetryAsync(_vault, held.FilePath!, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not release vault file {Path} of an expired undo step.", held.FilePath);
                }
            }
        }
    }

    private static async Task DeleteWithRetryAsync(IVaultStorageService vault, string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await vault.DeleteManagedFileAsync(path, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReleaseRetryDelays.Length)
            {
                await Task.Delay(ReleaseRetryDelays[attempt], ct).ConfigureAwait(false);
            }
        }
    }

    private Guid CurrentPad() => ActivePadId ?? _lastRecordedPad ?? Guid.Empty;

    private CanvasChangeSet? Peek(Func<PadStacks, CanvasChangeSet?> pick)
    {
        lock (_sync)
        {
            return _pads.TryGetValue(CurrentPad(), out PadStacks? stacks) ? pick(stacks) : null;
        }
    }

    private PadStacks StacksFor(Guid pad)
    {
        if (!_pads.TryGetValue(pad, out PadStacks? stacks))
        {
            stacks = new PadStacks();
            _pads[pad] = stacks;
        }

        return stacks;
    }

    private sealed class PadStacks
    {
        public LinkedList<CanvasChangeSet> Undo { get; } = new();
        public Stack<CanvasChangeSet> Redo { get; } = new();

        /// <summary>Steps whose cards somebody else changed since, and who. It keeps no step alive.</summary>
        public System.Runtime.CompilerServices.ConditionalWeakTable<CanvasChangeSet, string> ByOthers { get; } = [];
    }
}
