using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Conversion;
using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>A pad offered by "Move to pad ▸" and "Copy to pad ▸".</summary>
public sealed record PadChoice(Guid Id, string Title);

/// <summary>One slot of the floating card popover: an action, or a separator between action groups.</summary>
public sealed record PopoverSlot(ActionDescriptor? Action)
{
    public static PopoverSlot Separator { get; } = new((ActionDescriptor?)null);

    public bool IsSeparator => Action is null;
}

/// <summary>
/// The board's shell card actions: Copy ▸ (cards, with format, and the Arabic-safe variants), paste of cards, Duplicate, Move / Copy to pad ▸,
/// the conversion entries and organise actions, plus the floating popover's action list (built from the selected
/// card's descriptors, <see cref="ActionPlacement.Popover"/>).
/// </summary>
public sealed partial class BoardViewModel
{
    private const double DuplicateOffset = 24.0;
    private const string SecretsStay = "Secret cards are moved, never copied.";

    private IClipboardPort? _clipboard;
    private IBidiTextPort? _bidi;
    private ITextCleanerPort? _cleaner;
    private CanvasItemViewModel? _observedPrimary;
    private bool _popoverRefreshQueued;

    /// <summary>Copy ▸ Cards (Ctrl+C on a selected card): Ctrl+V pastes them on any pad; other programs get their plain text, in reading order.</summary>
    public ICommand CopyPlainCommand { get; private set; } = null!;

    /// <summary>Copy ▸ With format (Ctrl+Shift+C): Markdown (headings, fenced code, real list items, tables).</summary>
    public ICommand CopyFormattedCommand { get; private set; } = null!;

    /// <summary>Copy ▸ Bidi-safe text: Unicode direction marks so mixed Arabic/English shows right in other apps.</summary>
    public ICommand CopyBidiSafeCommand { get; private set; } = null!;

    /// <summary>Copy ▸ Pre-shaped Arabic: joined letter forms in visual order, for apps that cannot shape Arabic.</summary>
    public ICommand CopyPreShapedCommand { get; private set; } = null!;

    /// <summary>Duplicate (Ctrl+D): copies of the selected cards (and the lines between them), offset a little.</summary>
    public ICommand DuplicateSelectedCommand { get; private set; } = null!;

    /// <summary>Move to pad ▸ (parameter: the target pad id): moves the selected cards to another pad.</summary>
    public ICommand MoveSelectedToPadCommand { get; private set; } = null!;

    /// <summary>Copy to pad ▸ (parameter: the target pad id): copies the selected cards to another pad.</summary>
    public ICommand CopySelectedToPadCommand { get; private set; } = null!;

    /// <summary>B2's "Set as pad background" for Image cards; registered by <see cref="PadOptionsViewModel"/>.</summary>
    public ICommand? SetCardImageAsBackgroundCommand { get; set; }

    /// <summary>The pads "Move to pad ▸" offers (set by the main view model; the open pad is left out).</summary>
    public Func<IReadOnlyList<PadChoice>>? PadDirectory { get; set; }


    /// <summary>The floating popover's controls for the selected card (see <see cref="CardActionLayout"/>).</summary>
    public ObservableCollection<PopoverSlot> PopoverActions { get; } = [];

    /// <summary>Connects the clipboard and the Arabic text port used by Copy ▸ (constructor and tests).</summary>
    public void AttachClipboard(IClipboardPort? clipboard, IBidiTextPort? bidi)
    {
        _clipboard = clipboard;
        _bidi = bidi;
    }

    private void InitializeEditCommands()
    {
        CopyPlainCommand = new RelayCommand(() => CopySelected(CardCopyFormat.Plain), () => HasSelection, ex => ReportFault("Copy", ex));
        CopyFormattedCommand = new RelayCommand(() => CopySelected(CardCopyFormat.Markdown), () => HasSelection, ex => ReportFault("Copy with Format", ex));
        CopyBidiSafeCommand = new RelayCommand(() => CopySelected(CardCopyFormat.BidiSafe), () => HasSelection, ex => ReportFault("Copy Bidi-safe", ex));
        CopyPreShapedCommand = new RelayCommand(() => CopySelected(CardCopyFormat.PreShaped), () => HasSelection, ex => ReportFault("Copy Pre-shaped Arabic", ex));
        DuplicateSelectedCommand = new AsyncRelayCommand(DuplicateSelectedAsync, () => HasSelection, ex => ReportFault("Duplicate", ex));
        MoveSelectedToPadCommand = new AsyncRelayCommand<object>(p => MoveSelectedToPadAsync(p), _ => HasSelection, ex => ReportFault("Move to Pad", ex));
        CopySelectedToPadCommand = new AsyncRelayCommand<object>(p => CopySelectedToPadAsync(p), _ => HasSelection, ex => ReportFault("Copy to Pad", ex));
        PropertyChanged += OnBoardPropertyChangedForPopover;
    }

    // ---------------------------------------------------------------- copy

    /// <summary>The text Copy ▸ puts on the clipboard for the selected cards (reading order, blank line between cards).</summary>
    public string BuildCopyText(CardCopyFormat format)
    {
        List<CanvasItemViewModel> cards = GetSelectedItems().OrderBy(i => i.Y).ThenBy(i => i.X).ToList();
        string joined = string.Join(
            "\n\n",
            cards.Select(c => format == CardCopyFormat.Markdown ? c.ToFilledMarkdown().TrimEnd() : c.ToFilledPlainText().TrimEnd())
                .Where(t => t.Length > 0));
        return format switch
        {
            CardCopyFormat.BidiSafe when _bidi is not null => _bidi.ToBidiSafe(joined),
            CardCopyFormat.PreShaped when _bidi is not null => _bidi.ToPreShaped(joined),
            _ => joined
        };
    }

    /// <summary>True when the selected cards contain Arabic or Hebrew letters (the Arabic-safe copies are offered then).</summary>
    public bool SelectionHasRightToLeftText(CanvasItemViewModel? card = null)
    {
        if (_bidi is null)
        {
            return false;
        }

        IEnumerable<CanvasItemViewModel> cards = card is not null && !card.IsSelected ? [card] : GetSelectedItems();
        return cards.Any(c => _bidi.ContainsRightToLeft(c.ToPlainText()) || _bidi.ContainsRightToLeft(c.Title));
    }

    private void CopySelected(CardCopyFormat format)
    {
        string text = BuildCopyText(format);
        if (format == CardCopyFormat.Plain && ActiveBoard is { } pad && _clipboard is not null)
        {
            List<CanvasItem> cards = CardsToCopy();
            List<Guid> ids = cards.Where(c => c.ItemType != CanvasItemType.Secret).Select(c => c.Id).ToList();
            if (ids.Count > 0)
            {
                _clipboard.SetCards(new ClipboardCards(pad.Id, ids), text);
                string secrets = ids.Count == cards.Count ? string.Empty : $" {SecretsStay}";
                _notifications.Publish("Copied", $"Copied {ids.Count} card(s). Ctrl+V pastes them on any pad.{secrets}", ToastSeverity.Success);
                return;
            }
        }

        if (string.IsNullOrEmpty(text))
        {
            _notifications.Publish("Nothing to copy", "The selected cards have no text.", ToastSeverity.Info);
            return;
        }

        if (_clipboard is null)
        {
            return;
        }

        _clipboard.SetText(text);
        string what = format switch
        {
            CardCopyFormat.Markdown => "with format (Markdown)",
            CardCopyFormat.BidiSafe => "as bidi-safe text",
            CardCopyFormat.PreShaped => "as pre-shaped Arabic",
            _ => "as plain text"
        };
        _notifications.Publish("Copied", $"Copied {GetSelectedItems().Count} card(s) {what}.", ToastSeverity.Success);
    }

    /// <summary>
    /// Cleans the text of freshly pasted cards (invisible characters, odd spaces, BOMs) as its own undo step, so Ctrl+Z
    /// restores the text exactly as pasted. Returns a summary of the fixes, or null when nothing needed cleaning.
    /// </summary>
    private async Task<string?> CleanPastedTextAsync(IReadOnlyList<CanvasItem> created)
    {
        if (_cleaner is null)
        {
            return null;
        }

        var before = new List<CanvasItem>();
        var after = new List<CanvasItem>();
        var fixes = new Dictionary<TextCleanOptions, int>();
        foreach (CanvasItemViewModel vm in Items.Where(i => created.Any(c => c.Id == i.Id) && !string.IsNullOrEmpty(i.Model.TextContent)
                     && i.ItemType is CanvasItemType.Text or CanvasItemType.Code or CanvasItemType.Link))
        {
            TextCleanResult result = _cleaner.Clean(vm.Model.TextContent!);
            if (!result.Changed)
            {
                continue;
            }

            before.Add(CanvasItemCopy.Clone(vm.Model));
            vm.Model.UpdateText(result.Text, _clock.UtcNow);
            vm.RefreshFromModel();
            await _capture.UpdateItemTextAsync(vm.Id, result.Text);
            after.Add(CanvasItemCopy.Clone(vm.Model));
            foreach ((TextCleanOptions kind, int count) in result.Fixes)
            {
                fixes[kind] = fixes.GetValueOrDefault(kind) + count;
            }
        }

        if (after.Count == 0)
        {
            return null;
        }

        RecordUpdated("Clean pasted text", before, after);
        return new TextCleanResult(string.Empty, fixes).Describe();
    }

    // ---------------------------------------------------------------- duplicate and move

    private async Task DuplicateSelectedAsync()
    {
        if (ActiveBoard is not { } pad || GetSelectedItems().Count == 0)
        {
            return;
        }

        await CommitAllEditsAsync();
        List<CanvasItem> cards = CardsToCopy();
        if (await CopyCardsAsync(
            cards, pad.Id, c => (Left(c) + DuplicateOffset, Top(c) + DuplicateOffset), $"Duplicate {Named(cards)}", "Can't duplicate") is { Notes.Count: > 0 } result)
        {
            _notifications.Publish("Duplicated", string.Join(" ", result.Notes), ToastSeverity.Info, NotificationCategory.Feature);
        }
    }

    private async Task CopySelectedToPadAsync(object? parameter)
    {
        if (PadIdOf(parameter) is not { } target || ActiveBoard is null || target == ActiveBoard.Id || GetSelectedItems().Count == 0)
        {
            return;
        }

        await CommitAllEditsAsync();
        List<CanvasItem> cards = CardsToCopy();
        string label = $"Copy {Named(cards)} to {PadTitle(target)}";
        if (await CopyCardsAsync(cards, target, place: null, label, "Can't copy") is { } result)
        {
            string notes = string.Concat(result.Notes.Select(n => " " + n));
            _notifications.Publish("Copied", $"{label}.{notes} Ctrl+Z on this pad removes the copies.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    /// <summary>
    /// Ctrl+V after Ctrl+C on cards, on any pad: copies of those cards as they are now. False when the clipboard holds no cards of
    /// ours or none of them exists any more; the paste then takes the clipboard's text.
    /// </summary>
    private async Task<bool> TryPasteCardsAsync(double x, double y)
    {
        if (ActiveBoard is not { } pad || _cardGraph is null || _clipboard?.GetCards() is not { } copied)
        {
            return false;
        }

        await CommitAllEditsAsync();
        IReadOnlyList<CanvasItem> cards = await _capture.GetExistingCardsAsync(copied.CardIds);
        if (cards.Count == 0)
        {
            return false;
        }

        string from = copied.PadId == pad.Id ? string.Empty : $" from {PadTitle(copied.PadId)}";
        if (await CopyCardsAsync(cards, pad.Id, c => FreePasteSpot(c, x, y), $"Paste {Named(cards)}{from}", "Can't paste") is { } result)
        {
            int gone = copied.CardIds.Count - cards.Count;
            string missing = gone == 0 ? string.Empty : $" {gone} card(s) no longer exist.";
            string notes = string.Concat(result.Notes.Select(n => " " + n));
            _notifications.Publish("Pasted", $"Added {result.CreatedItemIds.Count} card(s) to this pad.{missing}{notes}", ToastSeverity.Success);
        }

        return true;
    }

    /// <summary>
    /// The one way cards are copied (Duplicate, Copy to Pad, paste): one undo step on the open pad, and the copies are selected
    /// when they land on it. Secret cards stay out, with a note. Null when it was refused; the user was told.
    /// <paramref name="place"/> gives the group's top left; without it the group goes right of everything on the pad.
    /// </summary>
    private async Task<CardGraphResult?> CopyCardsAsync(
        IReadOnlyList<CanvasItem> cards, Guid targetPad, Func<IReadOnlyList<CanvasItem>, (double X, double Y)>? place, string label, string refusedTitle)
    {
        if (_cardGraph is null)
        {
            _notifications.Publish(refusedTitle, "The card-graph service is not available.", ToastSeverity.Warning);
            return null;
        }

        if (cards.Count == 0)
        {
            return null; // the only selected card was an empty quick note, which was just discarded
        }

        List<CanvasItem> copied = cards.Where(c => c.ItemType != CanvasItemType.Secret).ToList();
        if (copied.Count == 0)
        {
            _notifications.Publish(refusedTitle, SecretsStay, ToastSeverity.Info);
            return null;
        }

        try
        {
            CardGraphResult result = await RunAsBoardOperationAsync(() => _cardGraph.TransferAsync(
                new CardTransferRequest([.. copied.Select(c => c.Id)], targetPad, Copy: true, TargetTopLeft: place?.Invoke(copied), Description: label)));
            if (targetPad == ActiveBoard?.Id)
            {
                ApplyChangeToView(result.Change);
                SelectByIds(result.CreatedItemIds);
            }

            NotifyHistoryState();
            return copied.Count == cards.Count ? result : result with { Notes = [.. result.Notes, SecretsStay] };
        }
        catch (CardGraphException ex)
        {
            _notifications.Publish(refusedTitle, ex.Message, ToastSeverity.Info);
            return null;
        }
    }

    /// <summary>The selected cards, and the cards inside the selected frames (a folded frame hides its cards, so nobody can select them).</summary>
    private List<CanvasItem> CardsToCopy()
    {
        var found = new Dictionary<Guid, CanvasItem>();
        var open = new Queue<CanvasItemViewModel>(GetSelectedItems());
        while (open.TryDequeue(out CanvasItemViewModel? card))
        {
            if (found.TryAdd(card.Id, card.Model) && card is FrameElementViewModel frame)
            {
                foreach (CanvasItemViewModel member in frame.GetMembers())
                {
                    open.Enqueue(member);
                }
            }
        }

        return [.. found.Values];
    }

    private static double Left(IReadOnlyList<CanvasItem> cards) => cards.Min(c => c.Bounds.X);

    private static double Top(IReadOnlyList<CanvasItem> cards) => cards.Min(c => c.Bounds.Y);

    /// <summary>The paste place, moved on a little for as long as an earlier paste of the same cards lies exactly there.</summary>
    private (double X, double Y) FreePasteSpot(IReadOnlyList<CanvasItem> cards, double x, double y)
    {
        for (double offset = 0; ; offset += DuplicateOffset)
        {
            double toX = SnapCoordinate(x + offset);
            double toY = SnapCoordinate(y + offset);
            double firstX = cards[0].Bounds.X - Left(cards) + toX;
            double firstY = cards[0].Bounds.Y - Top(cards) + toY;
            if (!Items.Any(i => Math.Abs(i.X - firstX) < 1 && Math.Abs(i.Y - firstY) < 1))
            {
                return (toX, toY);
            }
        }
    }

    private static string Named(IReadOnlyList<CanvasItem> cards) => cards.Count == 1 ? $"“{cards[0].Title}”" : $"{cards.Count} cards";

    private string PadTitle(Guid padId) => PadDirectory?.Invoke().FirstOrDefault(p => p.Id == padId)?.Title ?? "another pad";

    private static Guid? PadIdOf(object? parameter) => parameter switch
    {
        Guid id => id,
        PadChoice choice => choice.Id,
        string text when Guid.TryParse(text, out Guid parsed) => parsed,
        _ => null
    };

    private async Task MoveSelectedToPadAsync(object? parameter)
    {
        Guid? target = PadIdOf(parameter);
        IReadOnlyList<CanvasItemViewModel> selected = GetSelectedItems();
        if (target is null || selected.Count == 0 || ActiveBoard is null || target == ActiveBoard.Id || _cardGraph is null)
        {
            return;
        }

        await CommitAllEditsAsync();
        string padTitle = PadTitle(target.Value);
        string label = selected.Count == 1 ? $"Move “{selected[0].Title}” to {padTitle}" : $"Move {selected.Count} cards to {padTitle}";
        try
        {
            CardGraphResult result = await RunAsBoardOperationAsync(() => _cardGraph.TransferAsync(new CardTransferRequest(
                selected.Select(s => s.Id).ToList(), target.Value, Copy: false, Description: label)));
            ApplyChangeToView(result.Change);
            NotifyHistoryState();
            string notes = result.Notes.Count == 0 ? string.Empty : " " + string.Join(" ", result.Notes);
            _notifications.Publish("Moved", $"{label}.{notes} Ctrl+Z on this pad brings them back.", ToastSeverity.Success, NotificationCategory.Feature);
        }
        catch (CardGraphException ex)
        {
            _notifications.Publish("Can't move", ex.Message, ToastSeverity.Info);
        }
    }

    // ---------------------------------------------------------------- shell card actions

    /// <summary>
    /// Adds the board's common card actions to an element's list (called first by the base element, so an element can
    /// still replace or remove them): Copy ▸, Duplicate, Move / Copy to pad ▸, Convert ▸ / Split / Combine and organise.
    /// </summary>
    public void ContributeShellCardActions(ActionList actions, CanvasItemViewModel element)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(element);
        const ActionPlacement MenuAndPalette = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        var copyChoices = new List<ActionDescriptor>
        {
            new("edit.copy.plain", "Cards", CopyPlainCommand) { Shortcut = "Ctrl+C", ToolTip = "Paste them on any pad with Ctrl+V. Other programs get their plain text" },
            new("edit.copy.markdown", "With format (Markdown)", CopyFormattedCommand)
            {
                Shortcut = "Ctrl+Shift+C",
                ToolTip = "Headings, fenced code with its language, real list items, [ ] tasks, links and tables as Markdown"
            }
        };
        if (SelectionHasRightToLeftText(element))
        {
            copyChoices.Add(new ActionDescriptor("edit.copy.bidi", "Bidi-safe text", CopyBidiSafeCommand)
            {
                Group = "Arabic",
                ToolTip = "Adds direction marks so mixed Arabic and English look the same in apps that guess direction"
            });
            copyChoices.Add(new ActionDescriptor("edit.copy.preshaped", "Pre-shaped Arabic", CopyPreShapedCommand)
            {
                Group = "Arabic",
                ToolTip = "Joined letter forms in display order, for apps that cannot join Arabic letters (some terminals)"
            });
        }

        actions.Add(new ActionDescriptor("edit.copy", "Copy")
        {
            Group = ActionGroups.Edit, Order = 0, Placement = ActionPlacement.ContextMenu, Children = copyChoices,
            ToolTip = "Copy the selected cards, or their text"
        });
        foreach (ActionDescriptor choice in copyChoices)
        {
            // The palette lists each copy format on its own.
            actions.Add(new ActionDescriptor(choice.Id + ".palette", $"Copy {choice.Label.ToLowerInvariant()}", choice.Command)
            {
                Shortcut = choice.Shortcut, ToolTip = choice.ToolTip, Group = ActionGroups.Edit, Order = 1, Placement = ActionPlacement.CommandPalette
            });
        }

        actions.Add(new ActionDescriptor("edit.duplicate", "Duplicate", DuplicateSelectedCommand)
        {
            Group = ActionGroups.Edit, Order = 10, Placement = MenuAndPalette, Shortcut = "Ctrl+D",
            ToolTip = "Copies of the selected cards (and the lines between them) next to them"
        });

        IReadOnlyList<PadChoice> pads = (PadDirectory?.Invoke() ?? []).Where(p => p.Id != ActiveBoard?.Id).ToList();
        actions.Add(new ActionDescriptor("edit.moveToPad", "Move to Pad")
        {
            Group = ActionGroups.Edit,
            Order = 20,
            Placement = ActionPlacement.ContextMenu,
            IsEnabled = pads.Count > 0,
            ToolTip = pads.Count > 0 ? "Move the selected cards to another pad (lines to cards left behind are removed; Ctrl+Z restores)" : "There is no other pad yet",
            Children = pads.Select(p => new ActionDescriptor($"edit.moveToPad.{p.Id:N}", p.Title, MoveSelectedToPadCommand, p.Id)).ToList()
        });

        actions.Add(new ActionDescriptor("edit.copyToPad", "Copy to Pad")
        {
            Group = ActionGroups.Edit,
            Order = 21,
            Placement = MenuAndPalette,
            IsEnabled = pads.Count > 0,
            ToolTip = pads.Count > 0 ? "Copy the selected cards, and the lines between them, to another pad (Ctrl+Z on this pad removes the copies)" : "There is no other pad yet",
            Children = pads.Select(p => new ActionDescriptor($"edit.copyToPad.{p.Id:N}", p.Title, CopySelectedToPadCommand, p.Id)).ToList()
        });

        actions.Add(new ActionDescriptor(ShortcutCatalog.FitSelection, "Fit Selection", FitSelectionCommand)
        {
            Group = ActionGroups.Edit, Order = 30, Placement = ActionPlacement.ContextMenu, IconKey = "IconFitSelection",
            Shortcut = ShortcutCatalog.KeysOf(ShortcutCatalog.FitSelection),
            ToolTip = "Zoom and move the view so the selected cards fill it"
        });

        foreach (ActionDescriptor conversion in ConversionActions.ForCard(this, element))
        {
            actions.Add(conversion);
        }
    }

    // ---------------------------------------------------------------- popover

    /// <summary>Rebuilds the popover's controls from the selected card's popover actions (separators between groups).</summary>
    public void RefreshPopoverActions()
    {
        _popoverRefreshQueued = false;
        PopoverActions.Clear();
        if (PrimarySelectedItem is not { Host: not null } card)
        {
            return;
        }

        string? previousGroup = null;
        var context = CreateActionContext();
        foreach (ActionDescriptor action in CardActionLayout.GroupForPopover(card.GetActions(context, ActionPlacement.Popover), card.GetPrimaryAction(context)?.Id))
        {
            if (previousGroup is not null && previousGroup != action.Group)
            {
                PopoverActions.Add(PopoverSlot.Separator);
            }

            previousGroup = action.Group;
            PopoverActions.Add(new PopoverSlot(action));
        }
    }

    private void QueuePopoverRefresh()
    {
        if (_popoverRefreshQueued)
        {
            return;
        }

        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && dispatcher.CheckAccess())
        {
            _popoverRefreshQueued = true;
            dispatcher.BeginInvoke(RefreshPopoverActions, System.Windows.Threading.DispatcherPriority.Background);
        }
        else
        {
            RefreshPopoverActions();
        }
    }

    private void OnBoardPropertyChangedForPopover(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PrimarySelectedItem))
        {
            return;
        }

        if (_observedPrimary is not null)
        {
            _observedPrimary.PropertyChanged -= OnPrimaryCardPropertyChanged;
        }

        _observedPrimary = PrimarySelectedItem;
        if (_observedPrimary is not null)
        {
            _observedPrimary.PropertyChanged += OnPrimaryCardPropertyChanged;
        }

        QueuePopoverRefresh();
    }

    private static readonly HashSet<string> IgnoredCardProperties = new(StringComparer.Ordinal)
    {
        nameof(CanvasItemViewModel.X), nameof(CanvasItemViewModel.Y), nameof(CanvasItemViewModel.Width), nameof(CanvasItemViewModel.Height),
        nameof(CanvasItemViewModel.EffectiveHeight), nameof(CanvasItemViewModel.ZIndex), nameof(CanvasItemViewModel.TextContent),
        nameof(CanvasItemViewModel.IsSelected), nameof(CanvasItemViewModel.IsEditing), nameof(CanvasItemViewModel.IsRenamingTitle),
        nameof(CanvasItemViewModel.Title)
    };

    private void OnPrimaryCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null || !IgnoredCardProperties.Contains(e.PropertyName))
        {
            QueuePopoverRefresh();
        }
    }
}

/// <summary>The formats of Copy ▸.</summary>
public enum CardCopyFormat
{
    Plain = 0,
    Markdown = 1,
    BidiSafe = 2,
    PreShaped = 3
}
