using System.Text;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.ViewModels;

/// <summary>
/// "Convert to ▸", Split and Combine on the active board: plans come from <see cref="ElementConversionService"/> and are
/// written through the shared <see cref="ICardGraphRewriter"/>, which records each one as ONE step of the pad's undo
/// history (Ctrl+Z / Ctrl+Y); the board mirrors the result into its view models.
/// </summary>
public sealed partial class BoardViewModel
{
    private const int ConfirmSplitAbove = 30;

    private ElementConversionService? _conversion;

    /// <summary>The conversion planner, once <see cref="AttachConversion"/> has run (null in tests without it).</summary>
    public ElementConversionService? Conversion => _conversion;

    /// <summary>Connects the conversion planner (called once by the DI registration).</summary>
    public void AttachConversion(ElementConversionService conversion) =>
        _conversion = conversion ?? throw new ArgumentNullException(nameof(conversion));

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

        message.Append("\n\nYou can undo it with Ctrl+Z.");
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
                return await UndoAsync();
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

    /// <summary>Writes a plan through the shared rewriter (one undo step) and mirrors it into the view.</summary>
    public async Task<bool> ApplyConversionPlanAsync(ConversionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.Succeeded)
        {
            _notifications.Publish("Nothing converted", plan.FailureReason ?? "Nothing to change.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        if (ActiveBoard is null)
        {
            return false;
        }

        CardGraphChange change = plan.Change;
        var edit = new CardGraphEdit(
            plan.Summary,
            [.. change.AddedItems, .. change.UpdatedItems.Select(u => u.After)],
            [.. change.RemovedItems.Select(i => i.Id)],
            change.AddedConnections,
            change.RemovedConnections);
        if (await CommitGraphEditAsync(edit, syncView: true) is null)
        {
            _notifications.Publish("Can't convert", "The card-graph service is not available.", ToastSeverity.Warning, NotificationCategory.Feature);
            return false;
        }

        SelectByIds(plan.ResultItemIds);
        string message = plan.Warnings.Count == 0
            ? "Undo it with Ctrl+Z."
            : string.Join(" ", plan.Warnings) + " Undo it with Ctrl+Z.";
        _notifications.Publish(plan.Summary, message, plan.Warnings.Count == 0 ? ToastSeverity.Success : ToastSeverity.Info, NotificationCategory.Feature);
        return true;
    }

    /// <summary>Selects the cards with the given ids (the result of a conversion, duplicate or paste).</summary>
    public void SelectByIds(IEnumerable<Guid> ids)
    {
        var wanted = ids.ToHashSet();
        if (wanted.Count == 0)
        {
            return;
        }

        ClearSelection();
        CanvasItemViewModel? last = null;
        foreach (CanvasItemViewModel vm in WithoutTheirCards(Items.Where(i => wanted.Contains(i.Id))))
        {
            vm.IsSelected = true;
            last = vm;
        }

        PrimarySelectedItem = last;
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }
}
