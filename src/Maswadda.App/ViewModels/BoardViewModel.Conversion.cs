using System.Text;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.ViewModels;

/// <summary>
/// "Convert to ▸", Split and Combine on the active board: plans come from <see cref="ElementConversionService"/>, are
/// persisted by <see cref="CardGraphChangeApplier"/>, mirrored into the card/connection view models, and recorded as ONE
/// undo step each.
/// </summary>
public sealed partial class BoardViewModel
{
    private const int MaxConversionUndo = 20;
    private const int ConfirmSplitAbove = 30;

    private readonly List<ConversionUndoEntry> _conversionUndo = [];
    private ElementConversionService? _conversion;
    private CardGraphChangeApplier? _graphApplier;

    /// <summary>Raised after a conversion is applied or undone (menus refresh their Undo entry).</summary>
    public event EventHandler? ConversionHistoryChanged;

    /// <summary>The conversion planner, once <see cref="AttachConversion"/> has run (null in tests without it).</summary>
    public ElementConversionService? Conversion => _conversion;

    /// <summary>True when the last conversion on this pad can be undone.</summary>
    public bool CanUndoConversion => LastUndoEntry() is not null;

    /// <summary>Label of the conversion "Undo" would revert, e.g. "Convert to Task list".</summary>
    public string? LastConversionLabel => LastUndoEntry()?.Label;

    /// <summary>Connects the conversion services (called once by the DI registration).</summary>
    public void AttachConversion(ElementConversionService conversion, CardGraphChangeApplier applier)
    {
        _conversion = conversion ?? throw new ArgumentNullException(nameof(conversion));
        _graphApplier = applier ?? throw new ArgumentNullException(nameof(applier));
    }

    /// <summary>The card's entity with its unsaved state (live text, title, position and size) for planning.</summary>
    public CanvasItem SnapshotForConversion(CanvasItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        CanvasItemFields fields = CanvasItemFields.From(item.Model) with
        {
            TextContent = item.TextContent,
            Title = string.IsNullOrWhiteSpace(item.Title) ? item.Model.Title : item.Title.Trim(),
            Bounds = CanvasRect.Create(item.X, item.Y, Math.Max(1, item.Width), Math.Max(1, item.Height))
        };
        return fields.ToCanvasItem();
    }

    /// <summary>Selected cards as entities (the clicked card first when nothing else is selected).</summary>
    public IReadOnlyList<CanvasItem> SelectedCardsForConversion(CanvasItemViewModel? clicked = null)
    {
        List<CanvasItemViewModel> selected = GetSelectedItems().ToList();
        if (clicked is not null && !selected.Contains(clicked))
        {
            selected = [clicked];
        }

        return selected.Select(SnapshotForConversion).ToList();
    }

    public ConversionBoardContext CurrentConversionBoard() =>
        new(Connections.Select(c => c.Model).ToList(), GetNextZIndex());

    /// <summary>Shows the losses and a preview of a lossy conversion and asks before applying. Lossless ones pass.</summary>
    public async Task<bool> ConfirmLossyConversionAsync(string title, ConversionOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.Fidelity != ConversionFidelity.Lossy || _dialogService is null)
        {
            return true;
        }

        var message = new StringBuilder("This conversion drops:\n");
        foreach (string loss in option.Losses)
        {
            message.Append("• ").Append(loss).Append('\n');
        }

        if (!string.IsNullOrWhiteSpace(option.Preview))
        {
            message.Append("\nPreview:\n").Append(option.Preview);
        }

        message.Append("\n\nYou can undo it from the card menu (Undo conversion).");
        return await _dialogService.ConfirmAsync(title, message.ToString(), "Convert", "Cancel", DialogTone.Warning);
    }

    /// <summary>Converts the selected cards (or the clicked one) in place to <paramref name="target"/>.</summary>
    public async Task ConvertCardsAsync(CanvasItemType target, CanvasItemViewModel? clicked = null)
    {
        if (_conversion is null)
        {
            return;
        }

        try
        {
            await CommitAllEditsAsync();
            IReadOnlyList<CanvasItem> cards = SelectedCardsForConversion(clicked);
            ConversionOption option = _conversion.EvaluateConvert(cards, target);
            if (!option.IsAvailable)
            {
                _notifications.Publish("Can't convert", option.Reason ?? "This conversion is not possible.", ToastSeverity.Info, NotificationCategory.Feature);
                return;
            }

            if (await ConfirmLossyConversionAsync($"Convert to {option.DisplayName}?", option))
            {
                await ApplyConversionPlanAsync(_conversion.PlanConvert(cards, target));
            }
        }
        catch (Exception ex)
        {
            ReportFault("Convert Card", ex);
        }
    }

    /// <summary>Combines the selected cards into one new card of <paramref name="target"/>.</summary>
    public async Task CombineCardsAsync(CanvasItemType target, bool keepOriginals)
    {
        if (_conversion is null)
        {
            return;
        }

        try
        {
            await CommitAllEditsAsync();
            IReadOnlyList<CanvasItem> cards = SelectedCardsForConversion();
            ConversionOption option = _conversion.EvaluateCombine(cards, target);
            if (!option.IsAvailable)
            {
                _notifications.Publish("Can't combine", option.Reason ?? "These cards can't be combined.", ToastSeverity.Info, NotificationCategory.Feature);
                return;
            }

            if (await ConfirmLossyConversionAsync($"Combine {cards.Count} cards into {option.DisplayName}?", option))
            {
                await ApplyConversionPlanAsync(_conversion.PlanCombine(cards, target, CurrentConversionBoard(), new CombineOptions(keepOriginals)));
            }
        }
        catch (Exception ex)
        {
            ReportFault("Combine Cards", ex);
        }
    }

    /// <summary>Splits a card into one card per line, paragraph or item.</summary>
    public async Task SplitCardAsync(CanvasItemViewModel item, SplitOptions options)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(options);
        if (_conversion is null)
        {
            return;
        }

        try
        {
            await CommitAllEditsAsync();
            CanvasItem card = SnapshotForConversion(item);
            SplitPreview preview = _conversion.PreviewSplit(card, options.Mode);
            if (!preview.IsAvailable)
            {
                _notifications.Publish("Can't split", preview.Reason ?? "Nothing to split.", ToastSeverity.Info, NotificationCategory.Feature);
                return;
            }

            if (preview.PieceCount > ConfirmSplitAbove && _dialogService is not null &&
                !await _dialogService.ConfirmAsync("Split card?", $"This makes {preview.PieceCount} new cards.", "Split", "Cancel", DialogTone.Info))
            {
                return;
            }

            await ApplyConversionPlanAsync(_conversion.PlanSplit(card, CurrentConversionBoard(), options));
        }
        catch (Exception ex)
        {
            ReportFault("Split Card", ex);
        }
    }

    /// <summary>Turns the selected text of a note or code card into a new card of <paramref name="target"/>.</summary>
    public async Task ConvertTextSelectionAsync(CanvasItemViewModel item, string fullText, int start, int length, CanvasItemType target, SelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_conversion is null)
        {
            return;
        }

        try
        {
            // Finish editing first so the editor's own save cannot land after the conversion.
            item.TextContent = fullText;
            await CommitAllEditsAsync();
            await SaveItemTextAsync(item);
            CanvasItem card = SnapshotForConversion(item);
            string selected = fullText.Substring(Math.Clamp(start, 0, fullText.Length), Math.Clamp(length, 0, fullText.Length - Math.Clamp(start, 0, fullText.Length)));
            ConversionOption option = _conversion.GetSelectionOptions(card, selected).First(o => o.Target == target);
            if (!option.IsAvailable)
            {
                _notifications.Publish("Can't convert the selection", option.Reason ?? "Not possible.", ToastSeverity.Info, NotificationCategory.Feature);
                return;
            }

            if (await ConfirmLossyConversionAsync($"Selected text to {option.DisplayName}?", option))
            {
                await ApplyConversionPlanAsync(_conversion.PlanSelection(card, start, length, target, CurrentConversionBoard(), options));
            }
        }
        catch (Exception ex)
        {
            ReportFault("Convert Selection", ex);
        }
    }

    /// <summary>Runs a parsed conversion command (Quick Open, command palette, voice) on the selected card(s).</summary>
    public async Task<bool> RunConversionCommandAsync(ConversionCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command.Kind)
        {
            case ConversionCommandKind.UndoConversion:
                return await UndoLastConversionAsync();
            case ConversionCommandKind.Convert when command.Target is { } target && HasSelection:
                await ConvertCardsAsync(target);
                return true;
            case ConversionCommandKind.Combine when command.Target is { } combined && GetSelectedItems().Count >= 2:
                await CombineCardsAsync(combined, keepOriginals: false);
                return true;
            case ConversionCommandKind.Split when PrimarySelectedItem is { } item:
                await SplitCardAsync(item, new SplitOptions(command.SplitMode, command.Target));
                return true;
            default:
                _notifications.Publish("Select a card first", "Select the card(s) to convert, then run the command again.", ToastSeverity.Info, NotificationCategory.Feature);
                return false;
        }
    }

    /// <summary>Persists a plan, mirrors it into the view and records it as one undo step.</summary>
    public async Task<bool> ApplyConversionPlanAsync(ConversionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.Succeeded)
        {
            _notifications.Publish("Nothing converted", plan.FailureReason ?? "Nothing to change.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        if (_graphApplier is null || ActiveBoard is null)
        {
            return false;
        }

        // WAVE2-MERGE: B1's global undo stack should receive (plan.Summary, plan.Change.Invert()) instead of this local list.
        await _graphApplier.ApplyAsync(plan.Change);
        SyncViewWithGraphChange(plan.Change, plan.ResultItemIds);
        _conversionUndo.Add(new ConversionUndoEntry(ActiveBoard.Id, plan.Summary, plan.Change.Invert()));
        if (_conversionUndo.Count > MaxConversionUndo)
        {
            _conversionUndo.RemoveAt(0);
        }

        ConversionHistoryChanged?.Invoke(this, EventArgs.Empty);
        string message = plan.Warnings.Count == 0
            ? "Undo it from the card menu: Undo conversion."
            : string.Join(" ", plan.Warnings) + " Undo it from the card menu: Undo conversion.";
        _notifications.Publish(plan.Summary, message, plan.Warnings.Count == 0 ? ToastSeverity.Success : ToastSeverity.Info, NotificationCategory.Feature);
        return true;
    }

    /// <summary>Reverts the last conversion on this pad in one step.</summary>
    public async Task<bool> UndoLastConversionAsync()
    {
        ConversionUndoEntry? entry = LastUndoEntry();
        if (entry is null || _graphApplier is null)
        {
            _notifications.Publish("Nothing to undo", "No conversion on this pad to undo.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        try
        {
            await CommitAllEditsAsync();
            _conversionUndo.Remove(entry);
            await _graphApplier.ApplyAsync(entry.Undo);
            IReadOnlyList<Guid> restored = entry.Undo.AddedItems.Select(i => i.Id).Concat(entry.Undo.UpdatedItems.Select(u => u.After.Id)).ToList();
            SyncViewWithGraphChange(entry.Undo, restored);
            ConversionHistoryChanged?.Invoke(this, EventArgs.Empty);
            _notifications.Publish("Undone", entry.Label, ToastSeverity.Info, NotificationCategory.Feature);
            return true;
        }
        catch (Exception ex)
        {
            ReportFault("Undo Conversion", ex);
            return false;
        }
    }

    private ConversionUndoEntry? LastUndoEntry()
    {
        Guid? boardId = ActiveBoard?.Id;
        return boardId is null ? null : _conversionUndo.LastOrDefault(e => e.BoardId == boardId);
    }

    /// <summary>
    /// Mirrors an applied change into <see cref="BoardViewModel.Items"/> and <see cref="BoardViewModel.Connections"/>: removed
    /// and updated cards lose their view models (updated ones come back with the new type), connection lines are rebuilt for
    /// the cards they touch, and the result cards are selected.
    /// </summary>
    private void SyncViewWithGraphChange(CardGraphChange change, IReadOnlyList<Guid> selectIds)
    {
        var removedItemIds = change.RemovedItems.Select(i => i.Id).ToHashSet();
        var replacedIds = change.UpdatedItems.Select(u => u.After.Id).ToHashSet();
        var removedConnectionIds = change.RemovedConnections.Select(c => c.Id).ToHashSet();
        var keepAndRebuild = new List<CanvasConnection>();

        for (int i = Connections.Count - 1; i >= 0; i--)
        {
            ConnectionViewModel connection = Connections[i];
            bool touchesRemoved = removedItemIds.Contains(connection.Source.Id) || removedItemIds.Contains(connection.Target.Id);
            bool touchesReplaced = replacedIds.Contains(connection.Source.Id) || replacedIds.Contains(connection.Target.Id);
            if (!removedConnectionIds.Contains(connection.Id) && !touchesRemoved && !touchesReplaced)
            {
                continue;
            }

            if (!removedConnectionIds.Contains(connection.Id) && !touchesRemoved)
            {
                keepAndRebuild.Add(connection.Model);
            }

            if (ReferenceEquals(SelectedConnection, connection))
            {
                SelectedConnection = null;
            }

            connection.Dispose();
            Connections.RemoveAt(i);
        }

        foreach (CanvasItemViewModel vm in Items.Where(i => removedItemIds.Contains(i.Id) || replacedIds.Contains(i.Id)).ToList())
        {
            if (_preview.CurrentItem is not null && _preview.CurrentItem.Id == vm.Id)
            {
                _preview.Close();
            }

            if (PendingConnectionSource is not null && PendingConnectionSource.Id == vm.Id)
            {
                CancelConnectMode();
            }

            vm.Dispose();
            Items.Remove(vm);
        }

        foreach (CanvasItem entity in change.AddedItems.Concat(change.UpdatedItems.Select(u => u.After)))
        {
            AddItemViewModel(entity);
        }

        var lookup = Items.ToDictionary(i => i.Id);
        foreach (CanvasConnection connection in keepAndRebuild.Concat(change.AddedConnections))
        {
            if (lookup.TryGetValue(connection.SourceItemId, out CanvasItemViewModel? source) &&
                lookup.TryGetValue(connection.TargetItemId, out CanvasItemViewModel? target))
            {
                Connections.Add(new ConnectionViewModel(connection, source, target));
            }
        }

        ClearSelection();
        CanvasItemViewModel? last = null;
        foreach (Guid id in selectIds)
        {
            if (lookup.TryGetValue(id, out CanvasItemViewModel? vm))
            {
                vm.IsSelected = true;
                last = vm;
            }
        }

        PrimarySelectedItem = last;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
    }

    private sealed record ConversionUndoEntry(Guid BoardId, string Label, CardGraphChange Undo);
}
