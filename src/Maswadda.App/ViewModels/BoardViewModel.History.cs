using System.Windows.Input;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The board's side of the ONE undo system (<see cref="ICanvasChangeHistory"/>, one stack per pad): every card
/// operation of the board (create, delete, move, resize, style, fold, task, frameless, reactions, rename, text edits,
/// links, duplicates, moves to another pad and conversions) is written through the shared <see cref="ICardGraphRewriter"/>
/// or recorded as a <see cref="CanvasChangeSet"/>, and Ctrl+Z / Ctrl+Y mirror the reverted state into the view.
/// </summary>
public sealed partial class BoardViewModel
{
    /// <summary>The board that started the running operation: it updates its own view, so it ignores the history event. Other windows on the same pad follow it.</summary>
    private static readonly AsyncLocal<BoardViewModel?> s_boardOperation = new();

    /// <summary>True inside <see cref="RunAsOneStepAsync{T}"/>: inner steps are not recorded; the whole run becomes one step.</summary>
    private static readonly AsyncLocal<bool> s_oneStep = new();

    private ICardGraphRewriter? _cardGraph;
    private ICanvasChangeHistory? _history;
    private INotifyCanExecute? _undoCommand;
    private INotifyCanExecute? _redoCommand;

    /// <summary>Ctrl+Z: reverts the last change on this pad (card operations, conversions, merges, Ask Maswadda runs).</summary>
    public ICommand UndoCommand => _undoCommand ??= new AsyncRelayCommand(UndoAsync, () => CanUndo, ex => ReportFault("Undo", ex));

    /// <summary>Ctrl+Y / Ctrl+Shift+Z: re-applies the last undone change on this pad.</summary>
    public ICommand RedoCommand => _redoCommand ??= new AsyncRelayCommand(RedoAsync, () => CanRedo, ex => ReportFault("Redo", ex));

    public bool CanUndo => _history?.CanUndo ?? false;

    public bool CanRedo => _history?.CanRedo ?? false;

    /// <summary>The shared card-graph writer (null in tests that build the board without it).</summary>
    public ICardGraphRewriter? CardGraph => _cardGraph;

    /// <summary>The per-pad undo history (null in tests that build the board without it).</summary>
    public ICanvasChangeHistory? History => _history;

    public string UndoToolTip => _history?.UndoDescription is { } d ? $"Undo: {d} (Ctrl+Z)" : "Nothing to undo on this pad";

    public string RedoToolTip => _history?.RedoDescription is { } d
        ? _history.RedoBlockedReason ?? $"Redo: {d} (Ctrl+Y)"
        : "Nothing to redo on this pad";

    /// <summary>Connects the shared card-graph writer and history (constructor and DI).</summary>
    public void AttachHistory(ICardGraphRewriter? cardGraph, ICanvasChangeHistory? history)
    {
        if (_history is not null)
        {
            _history.Changed -= OnHistoryChanged;
        }

        _cardGraph = cardGraph;
        _history = history;
        if (_history is not null)
        {
            _history.Changed += OnHistoryChanged;
            _history.ActivePadId = ActiveBoard?.Id;
        }

        NotifyHistoryState();
    }

    /// <summary>Undoes the last step of this pad and mirrors it into the view.</summary>
    public async Task<bool> UndoAsync()
    {
        if (_history is null || ActiveBoard is null)
        {
            return false;
        }

        await CommitAllEditsAsync();
        CanvasChangeSet? change;
        try
        {
            change = await RunAsBoardOperationAsync(() => _history.UndoAsync());
        }
        catch (StepChangedByOthersException ex)
        {
            return NotDone("Not undone", ex);
        }

        if (change is null)
        {
            _notifications.Publish("Nothing to undo", "There is no change on this pad to undo.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        ApplyChangeToView(change.Inverse());
        NotifyHistoryState();
        _notifications.Publish("Undone", change.Description, ToastSeverity.Info, NotificationCategory.Feature);
        return true;
    }

    /// <summary>Re-applies the last undone step of this pad and mirrors it into the view.</summary>
    public async Task<bool> RedoAsync()
    {
        if (_history is null || ActiveBoard is null)
        {
            return false;
        }

        if (_history.RedoBlockedReason is { } blocked)
        {
            _notifications.Publish("Can't redo", blocked, ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        await CommitAllEditsAsync();
        CanvasChangeSet? change;
        try
        {
            change = await RunAsBoardOperationAsync(() => _history.RedoAsync());
        }
        catch (StepChangedByOthersException ex)
        {
            return NotDone("Not redone", ex);
        }

        if (change is null)
        {
            _notifications.Publish("Nothing to redo", "There is no undone change on this pad.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        ApplyChangeToView(change);
        NotifyHistoryState();
        _notifications.Publish("Redone", change.Description, ToastSeverity.Info, NotificationCategory.Feature);
        return true;
    }

    private bool NotDone(string title, StepChangedByOthersException ex)
    {
        NotifyHistoryState();
        _notifications.Publish(title, ex.Message, ToastSeverity.Info, NotificationCategory.Feature);
        return false;
    }

    /// <summary>
    /// Saves cards the board mutated in memory as ONE undo step (the rewriter snapshots their stored state first).
    /// Falls back to a plain save when the history is not wired (tests).
    /// </summary>
    /// <param name="arePanelsDecided">The cards already say in which panel they are; otherwise a moved card lands in the panel it lies on.</param>
    internal async Task SaveCardsAsync(string description, IReadOnlyList<CanvasItem> models, bool arePanelsDecided = false)
    {
        if (models.Count == 0)
        {
            return;
        }

        Dictionary<Guid, Domain.ValueObjects.CanvasRect>? places = PlacesNow();
        CardGraphEdit edit = CardGraphEdit.Of(description, models) with { ArePanelsDecided = arePanelsDecided };
        if (_cardGraph is null || (s_oneStep.Value && places is null))
        {
            await _selectionService.SaveMovedItemsAsync(models);
            return;
        }

        CanvasChangeSet change;
        if (s_oneStep.Value)
        {
            change = await _cardGraph.PlanAsync(edit);
            await _selectionService.SaveMovedItemsAsync([.. change.ItemsAfter]);
        }
        else
        {
            change = (await RunAsBoardOperationAsync(() => _cardGraph.ApplyAsync(edit))).Change;
        }

        MirrorPlaces(change, places);
        NotifyHistoryState();
    }

    /// <summary>Writes an edit through the shared rewriter as one undo step and, when asked, mirrors it into the view.</summary>
    internal async Task<CardGraphResult?> CommitGraphEditAsync(CardGraphEdit edit, bool syncView)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (_cardGraph is null)
        {
            return null;
        }

        CardGraphResult result = await RunAsBoardOperationAsync(() => _cardGraph.ApplyAsync(edit));
        if (syncView)
        {
            ApplyChangeToView(result.Change);
        }

        NotifyHistoryState();
        return result;
    }

    /// <summary>
    /// Writes an edit the agent of a Chat card was allowed to make and shows it, without touching the user's selection or caret.
    /// It becomes one undo step with <paramref name="earlier"/>, the changes of the same request before it, while nothing else was done since.
    /// </summary>
    internal async Task<CanvasChangeSet?> CommitAgentEditAsync(CardGraphEdit edit, CanvasChangeSet? earlier, string description)
    {
        if (await CommitGraphEditAsync(edit, syncView: false) is not { } done || _history is null)
        {
            return null;
        }

        MirrorOthers(done.Change);
        CanvasChangeSet step = earlier is null ? done.Change : _history.Join(earlier, done.Change, description);
        NotifyHistoryState();
        return step;
    }

    /// <summary>Records cards (and lines) that were just created and saved, so Undo removes them and Redo restores them.</summary>
    internal CanvasChangeSet? RecordCreated(string description, IEnumerable<CanvasItem> created, IEnumerable<CanvasConnection>? lines = null)
    {
        if (_history is null || s_oneStep.Value)
        {
            return null;
        }

        var change = new CanvasChangeSet(
            description,
            [],
            created.Select(CanvasItemCopy.Clone).ToList(),
            [],
            (lines ?? []).Select(CanvasItemCopy.Clone).ToList());
        RecordAsBoardOperation(change);
        return change;
    }

    /// <summary>Records an in-place change that was already saved (before/after value copies of the same cards).</summary>
    internal void RecordUpdated(string description, IReadOnlyList<CanvasItem> before, IReadOnlyList<CanvasItem> after)
    {
        if (_history is null || s_oneStep.Value)
        {
            return;
        }

        RecordAsBoardOperation(CanvasChangeSet.Between(description, before, after, [], []));
    }

    /// <summary>Records a change computed by the caller (Ask Maswadda runs) without writing it.</summary>
    internal void RecordAsBoardOperation(CanvasChangeSet change)
    {
        if (_history is null || change.IsEmpty)
        {
            return;
        }

        BoardViewModel? previous = s_boardOperation.Value;
        s_boardOperation.Value = this;
        try
        {
            // The pad of the change: another one can have been opened while it was saved.
            Guid? open = ActiveBoard?.Id ?? _history.ActivePadId;
            _history.ActivePadId = open;
            _history.Record(change, change.AffectedBoardIds is { Count: > 0 } pads && !(open is { } id && pads.Contains(id)) ? pads.First() : open);
        }
        finally
        {
            s_boardOperation.Value = previous;
        }

        NotifyHistoryState();
    }

    /// <summary>
    /// Runs a multi-part operation (an Ask Maswadda run, an AI action that adds cards and lines) as ONE undo step: the
    /// open pad is snapshotted before and after, inner steps are not recorded, and the difference is recorded once.
    /// </summary>
    public async Task<T> RunAsOneStepAsync<T>(string description, Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_history is null || ActiveBoard is null || s_oneStep.Value)
        {
            return await work();
        }

        (IReadOnlyList<CanvasItem> itemsBefore, IReadOnlyList<CanvasConnection> linesBefore) = CaptureGraphSnapshot();
        Guid padId = ActiveBoard.Id;
        T result;
        s_oneStep.Value = true;
        try
        {
            result = await work();
        }
        finally
        {
            s_oneStep.Value = false;
        }

        if (ActiveBoard?.Id != padId)
        {
            return result; // another pad is open now: comparing the two would record every card as deleted
        }

        (IReadOnlyList<CanvasItem> itemsAfter, IReadOnlyList<CanvasConnection> linesAfter) = CaptureGraphSnapshot();
        RecordAsBoardOperation(CanvasChangeSet.Between(description, itemsBefore, itemsAfter, linesBefore, linesAfter));
        return result;
    }

    /// <summary><see cref="RunAsOneStepAsync{T}"/> for work without a result.</summary>
    public Task RunAsOneStepAsync(string description, Func<Task> work) =>
        RunAsOneStepAsync(description, async () =>
        {
            await work();
            return true;
        });

    /// <summary>Value copies of every card and line on the open pad (before/after snapshots of multi-step operations).</summary>
    public (IReadOnlyList<CanvasItem> Items, IReadOnlyList<CanvasConnection> Lines) CaptureGraphSnapshot() =>
        (Items.Select(i => CanvasItemCopy.Clone(i.Model)).ToList(), Connections.Select(c => CanvasItemCopy.Clone(c.Model)).ToList());

    /// <summary>
    /// Mirrors an applied change into the view models of the open pad: cards that appear are added, cards that change
    /// are refreshed (or rebuilt when their type changed), cards that leave the pad are removed, and lines follow.
    /// </summary>
    public void ApplyChangeToView(CanvasChangeSet applied)
    {
        ArgumentNullException.ThrowIfNull(applied);
        if (ActiveBoard is null)
        {
            return;
        }

        IReadOnlyList<CanvasItemViewModel> touched = MirrorChange(applied, byOthers: false);

        // Show the user what changed: the touched cards become the selection.
        ClearSelection();
        CanvasItemViewModel? last = null;
        foreach (CanvasItemViewModel vm in WithoutTheirCards(touched.Where(Items.Contains)))
        {
            vm.IsSelected = true;
            last = vm;
        }

        PrimarySelectedItem = last;
        NotifyMirrored();
    }

    /// <summary>
    /// Mirrors what somebody else changed on a shared pad. The user's selection, focus and caret stay as they are, and
    /// so does the card <paramref name="typedIn"/>, which nobody else can change now.
    /// </summary>
    public void MirrorOthers(CanvasChangeSet applied, Guid? typedIn = null)
    {
        ArgumentNullException.ThrowIfNull(applied);
        if (ActiveBoard is null)
        {
            return;
        }

        var box = Keyboard.FocusedElement as System.Windows.Controls.TextBox;
        (int start, int length) = (box?.SelectionStart ?? 0, box?.SelectionLength ?? 0);
        MirrorChange(applied, byOthers: true, typedIn);
        if (box is { IsKeyboardFocused: true } && start <= box.Text.Length)
        {
            box.Select(start, Math.Min(length, box.Text.Length - start));
        }

        PrimarySelectedItem ??= Items.LastOrDefault(i => i.IsSelected);
        NotifyMirrored();
    }

    private void NotifyMirrored()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }

    private List<CanvasItemViewModel> MirrorChange(CanvasChangeSet applied, bool byOthers, Guid? typedIn = null)
    {
        Guid boardId = ActiveBoard!.Id;
        Dictionary<Guid, CanvasItem> after = applied.ItemsAfter.Where(i => i.BoardId == boardId).ToDictionary(i => i.Id);
        var removedIds = applied.ItemsBefore
            .Where(i => i.BoardId == boardId && !after.ContainsKey(i.Id))
            .Select(i => i.Id)
            .ToHashSet();
        var rebuiltIds = new HashSet<Guid>();
        var touched = new List<CanvasItemViewModel>();

        foreach (CanvasItemViewModel vm in Items.Where(i => removedIds.Contains(i.Id)).ToList())
        {
            RemoveItemViewModel(vm);
        }

        foreach (CanvasItem state in after.Values)
        {
            CanvasItemViewModel? existing = Items.FirstOrDefault(i => i.Id == state.Id);
            if (existing is not null && existing.ItemType == state.ItemType)
            {
                if (typedIn == existing.Id)
                {
                    continue;
                }

                if (existing.ShowPlaceOnly(state, _clock.UtcNow))
                {
                    touched.Add(existing);
                    continue;
                }

                existing.IsEditing &= byOthers;
                existing.RefreshFromModel(CanvasItemCopy.Clone(state));
                if (existing.IsEditing)
                {
                    existing.TextContent = state.TextContent;
                }

                touched.Add(existing);
                continue;
            }

            if (existing is not null)
            {
                rebuiltIds.Add(existing.Id);
                RemoveItemViewModel(existing);
            }

            touched.Add(AddItemViewModel(CanvasItemCopy.Clone(state)));
        }

        // Lines: drop the ones that disappear and the ones whose card view model was rebuilt, then add what belongs.
        var linesAfter = applied.ConnectionsAfter.Where(c => c.BoardId == boardId).ToDictionary(c => c.Id);
        var linesGone = applied.ConnectionsBefore.Where(c => !linesAfter.ContainsKey(c.Id)).Select(c => c.Id).ToHashSet();
        var rebuildLines = new List<CanvasConnection>();
        for (int i = Connections.Count - 1; i >= 0; i--)
        {
            ConnectionViewModel line = Connections[i];
            bool endpointGone = removedIds.Contains(line.Source.Id) || removedIds.Contains(line.Target.Id);
            bool endpointRebuilt = rebuiltIds.Contains(line.Source.Id) || rebuiltIds.Contains(line.Target.Id);
            if (!linesGone.Contains(line.Id) && !endpointGone && !endpointRebuilt)
            {
                continue;
            }

            if (endpointRebuilt && !linesGone.Contains(line.Id) && !endpointGone)
            {
                rebuildLines.Add(line.Model);
            }

            if (ReferenceEquals(SelectedConnection, line))
            {
                SelectedConnection = null;
            }

            line.Dispose();
            Connections.RemoveAt(i);
        }

        var lookup = Items.ToDictionary(i => i.Id);
        var present = Connections.Select(c => c.Id).ToHashSet();
        foreach (CanvasConnection line in rebuildLines.Concat(linesAfter.Values))
        {
            if (present.Add(line.Id) &&
                lookup.TryGetValue(line.SourceItemId, out CanvasItemViewModel? source) &&
                lookup.TryGetValue(line.TargetItemId, out CanvasItemViewModel? target))
            {
                Connections.Add(new ConnectionViewModel(CanvasItemCopy.Clone(line), source, target));
            }
        }

        return touched;
    }

    private void RemoveItemViewModel(CanvasItemViewModel vm)
    {
        if (_preview.CurrentItem is not null && _preview.CurrentItem.Id == vm.Id)
        {
            _preview.Close();
        }

        if (PendingConnectionSource is not null && PendingConnectionSource.Id == vm.Id)
        {
            CancelConnectMode();
        }

        if (ReferenceEquals(PrimarySelectedItem, vm))
        {
            PrimarySelectedItem = null;
        }

        vm.IsSelected = false;
        Items.Remove(vm);
        vm.Dispose();
    }

    private async Task<T> RunAsBoardOperationAsync<T>(Func<Task<T>> operation)
    {
        BoardViewModel? previous = s_boardOperation.Value;
        s_boardOperation.Value = this;
        try
        {
            return await operation();
        }
        finally
        {
            s_boardOperation.Value = previous;
        }
    }

    /// <summary>
    /// Changes written by others (near-duplicate merges, auto-file moves) arrive here: the board
    /// mirrors them into the open pad. Its own operations update the view themselves and are skipped.
    /// </summary>
    private void OnHistoryChanged(CanvasChangeEvent evt)
    {
        BoardViewModel? by = s_boardOperation.Value;
        if (by == this)
        {
            return;
        }

        bool isHook = Maswadda.Application.Automation.HookChain.IsHook;
        _ = _deliveryBus.RunOnUiAsync(() =>
        {
            if (ActiveBoard is { } board && evt.Change.AffectedBoardIds.Contains(board.Id))
            {
                CanvasChangeSet change = evt.Kind == CanvasChangeKind.Undone ? evt.Change.Inverse() : evt.Change;
                if (by is null && !IsAppWindow && !isHook)
                {
                    ApplyChangeToView(change);
                }
                else
                {
                    MirrorOthers(change); // done by a hook or in another window: the selection and the caret here stay
                }
            }

            NotifyHistoryState();
        });
    }

    private void NotifyHistoryState()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
        _undoCommand?.NotifyCanExecuteChanged();
        _redoCommand?.NotifyCanExecuteChanged();
    }
}
