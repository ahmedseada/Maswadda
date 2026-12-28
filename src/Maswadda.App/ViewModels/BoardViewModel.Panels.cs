using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Panel cards on the open pad. Which card is in which panel, and what moves with what, <see cref="PanelRules"/> decides for every
/// writer; here is what a hand does: dragging in and out, "Put in Panel", "Out of Panel", arranging, folding.
/// </summary>
public sealed partial class BoardViewModel
{
    private const double BesidePanel = 40;

    private readonly Dictionary<Guid, PanelElementViewModel> _panels = [];
    private ICollectionView? _panelsView;
    private ICollectionView? _cardsView;

    /// <summary>Puts the selected cards in a new panel around them.</summary>
    public ICommand PutInPanelCommand { get; private set; } = null!;

    /// <summary>Takes the selected cards out of their panels, to a free place beside them.</summary>
    public ICommand OutOfPanelCommand { get; private set; } = null!;

    /// <summary>The panels: the pad draws them under the lines, and every other card above.</summary>
    public ICollectionView PanelsView => _panelsView ??= new ListCollectionView(Items) { Filter = i => i is PanelElementViewModel };

    /// <summary>All cards but the panels.</summary>
    public ICollectionView CardsView => _cardsView ??= new ListCollectionView(Items) { Filter = i => i is not PanelElementViewModel };

    /// <summary>False in the window of one card: there it is alone, whatever panel it is in on the pad.</summary>
    internal bool ShowsPanels { get; set; } = true;

    /// <summary>The cards that are on the screen: all but those in a folded panel.</summary>
    internal IEnumerable<CanvasItemViewModel> ShownItems => _panels.Count == 0 ? Items : Items.Where(i => !i.IsHiddenInPanel);

    private void InitializePanels()
    {
        PutInPanelCommand = new AsyncRelayCommand(PutInPanelAsync, () => HasSelection, ex => ReportFault("Put in Panel", ex));
        OutOfPanelCommand = new AsyncRelayCommand(OutOfPanelAsync, () => HasSelection, ex => ReportFault("Out of Panel", ex));
        Items.CollectionChanged += OnItemsChangedForPanels;
    }

    // ---------------------------------------------------------------- who is in which panel

    private void OnItemsChangedForPanels(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (CanvasItemViewModel card in _panels.Values.SelectMany(p => p.Cards).ToList())
            {
                card.Panel = null;
            }

            _panels.Clear();
            return;
        }

        foreach (CanvasItemViewModel card in e.OldItems?.OfType<CanvasItemViewModel>() ?? [])
        {
            card.Panel = null;
            if (card is PanelElementViewModel panel && _panels.Remove(panel.Id))
            {
                foreach (CanvasItemViewModel held in panel.Cards)
                {
                    held.Panel = null;
                }
            }
        }

        foreach (CanvasItemViewModel card in e.NewItems?.OfType<CanvasItemViewModel>() ?? [])
        {
            if (card is PanelElementViewModel panel && ShowsPanels)
            {
                _panels[panel.Id] = panel;
                foreach (CanvasItemViewModel held in Items.Where(i => i.PanelId == panel.Id))
                {
                    held.Panel = panel;
                }
            }
            else
            {
                Join(card);
            }
        }
    }

    private void Join(CanvasItemViewModel card) => card.Panel = card.PanelId is { } id ? _panels.GetValueOrDefault(id) : null;

    void IElementHost.OnPanelChanged(CanvasItemViewModel element)
    {
        if (Items.Contains(element))
        {
            Join(element);
        }
    }

    /// <summary>These cards with those of the panels among them.</summary>
    internal IReadOnlyList<CanvasItemViewModel> WithTheirCards(IReadOnlyList<CanvasItemViewModel> cards) =>
        _panels.Count == 0 ? cards : [.. cards.Concat(cards.OfType<PanelElementViewModel>().SelectMany(p => p.Cards)).Distinct()];

    /// <summary>These cards without those that are there through their panel; a card in a folded panel gives the panel.</summary>
    private IEnumerable<CanvasItemViewModel> WithoutTheirCards(IEnumerable<CanvasItemViewModel> cards)
    {
        HashSet<CanvasItemViewModel> all = [.. cards.Select(c => c.DrawnAs)];
        return all.Where(c => c.Panel is null || !all.Contains(c.Panel));
    }

    /// <summary>The card at a place of the pad: a panel only when none of its cards is there.</summary>
    public CanvasItemViewModel? CardAt(double x, double y, IReadOnlyCollection<CanvasItemViewModel>? butNot = null) =>
        ShownItems.Where(i => butNot?.Contains(i) != true && x >= i.X && x <= i.X + i.Width && y >= i.Y && y <= i.Y + i.EffectiveHeight)
            .OrderBy(i => i is PanelElementViewModel).ThenByDescending(i => i.ZIndex).FirstOrDefault();

    // ---------------------------------------------------------------- drag in and out

    /// <summary>
    /// The panel that dragged cards would go in when they are dropped with the pointer at this place, or null when they stay on the
    /// pad. The pointer decides, not the cards: what the user points at is where a big card goes too.
    /// </summary>
    internal PanelElementViewModel? PanelAt(double x, double y, IReadOnlyCollection<CanvasItemViewModel>? butNot = null) =>
        _panels.Values.Where(p => !p.IsFixed && butNot?.Contains(p) != true && x >= p.X && x <= p.X + p.Width && y >= p.Y && y <= p.Y + p.EffectiveHeight)
            .MaxBy(p => p.ZIndex);

    /// <summary>The panel to mark while cards are dragged over it: one that would take a card it does not have.</summary>
    internal PanelElementViewModel? PanelToMark(IReadOnlyList<CanvasItemViewModel> dragged, double x, double y) =>
        PanelAt(x, y, dragged) is { } panel && Loose(dragged).Any(c => c is not PanelElementViewModel && c.Panel != panel) ? panel : null;

    // Cards of a panel that is dragged itself go with it.
    private static List<CanvasItemViewModel> Loose(IReadOnlyList<CanvasItemViewModel> dragged)
    {
        HashSet<CanvasItemViewModel> panels = [.. dragged.Where(c => c is PanelElementViewModel)];
        return panels.Count == 0 ? [.. dragged] : [.. dragged.Where(c => c.Panel is null || !panels.Contains(c.Panel))];
    }

    /// <summary>
    /// Ends a drag at the pointer's place: the cards go in the panel there, out of the one they were in, or are only moved. One step.
    /// </summary>
    public async Task DropCardsAsync(IReadOnlyList<(CanvasItemViewModel Item, double StartX, double StartY)> dragged, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(dragged);
        if (dragged.Count == 0 || await TryDropOnCardAsync(dragged, x, y))
        {
            return;
        }

        List<CanvasItemViewModel> moved = Loose([.. dragged.Select(d => d.Item)]);
        PanelElementViewModel? into = PanelAt(x, y, moved);
        List<CanvasItemViewModel> cards = [.. moved.Where(c => c is not PanelElementViewModel)];
        List<CanvasItemViewModel> joins = [.. cards.Where(c => c.Panel != into)];
        string title = moved.Count == 1 ? $"“{moved[0].Title}”" : $"{moved.Count} cards";
        string step = joins.Count == 0 ? $"Move {title}"
            : into is not null ? $"Put {title} in “{into.Title}”"
            : joins.Select(c => c.Panel).Distinct().Count() == 1 ? $"Take {title} out of “{joins[0].Panel!.Title}”" : $"Take {title} out of their panels";
        if (into is not null && cards.Count < moved.Count)
        {
            _notifications.Publish("Not in the panel", PanelRules.NotInPanel, ToastSeverity.Info, NotificationCategory.Feature);
        }

        DateTimeOffset now = _clock.UtcNow;
        if (into is { IsCollapsed: true })
        {
            PlaceBelow(into, joins, now);
        }

        try
        {
            joins.ForEach(c => c.PutInPanel(into?.Id, now));
            if (into is { IsCollapsed: true } && joins.Count > 0)
            {
                PrimarySelectedItem = Items.LastOrDefault(i => i.IsSelected);
                OnPropertyChanged(nameof(HasSelection));
            }

            await SaveCardsAsync(step, [.. moved.Select(c => c.Model)], arePanelsDecided: true);
        }
        catch (Exception ex)
        {
            ReportFault("Save Card Positions", ex);
        }
    }

    /// <summary>Cards that go in a folded panel land under the ones that are in it.</summary>
    private static void PlaceBelow(PanelElementViewModel panel, List<CanvasItemViewModel> cards, DateTimeOffset now)
    {
        if (cards.Count == 0)
        {
            return;
        }

        double top = panel.Cards.Select(c => c.Y + c.EffectiveHeight + PanelLayout.Gap).Append(panel.Y + PanelLayout.Top).Max();
        (double dx, double dy) = (panel.X + PanelLayout.Side - cards.Min(c => c.X), top - cards.Min(c => c.Y));
        cards.ForEach(c => c.UpdatePositionFromDrag(c.X + dx, c.Y + dy, now));
    }

    // ---------------------------------------------------------------- the menu

    /// <summary>"Put in Panel" and "Out of Panel" of every card.</summary>
    private void ContributePanelActions(ActionList actions, CanvasItemViewModel element)
    {
        if (!ShowsPanels)
        {
            return;
        }

        IReadOnlyList<CanvasItemViewModel> selected = element.IsSelected ? GetSelectedItems() : [element];
        bool hasPanel = selected.Any(c => c is PanelElementViewModel);
        if (element is not PanelElementViewModel || selected.Count > 1)
        {
            actions.Add(new ActionDescriptor("panel.put", "Put in Panel", PutInPanelCommand)
            {
                // For several cards it stands in the menu itself; one card has it under Arrange, which keeps that menu short.
                Group = selected.Count > 1 ? ActionGroups.Edit : ActionGroups.Arrange, Order = 24, Placement = ActionPlacement.MenuAndPalette, IsEnabled = !hasPanel, IconKey = "IconElementPanel",
                ToolTip = hasPanel ? PanelRules.NotInPanel : "Make a panel around the selected cards"
            });
        }

        if (selected.Any(c => c.Panel is not null))
        {
            actions.Add(new ActionDescriptor("panel.out", "Out of Panel", OutOfPanelCommand)
            {
                Group = ActionGroups.Arrange, Order = 25, Placement = ActionPlacement.MenuAndPalette, ToolTip = "Take the selected cards out of their panel, to a free place beside it"
            });
        }
    }

    private async Task PutInPanelAsync()
    {
        IReadOnlyList<CanvasItemViewModel> selected = GetSelectedItems();
        if (ActiveBoard is not { } pad || _cardGraph is null || selected.Count == 0)
        {
            return;
        }

        if (selected.Any(c => c is PanelElementViewModel))
        {
            _notifications.Publish("Not in the panel", PanelRules.NotInPanel, ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        await CommitAllEditsAsync();
        DateTimeOffset now = _clock.UtcNow;
        ElementDefinition definition = ElementRegistry.Default.Get(CanvasItemType.Panel);
        CanvasRect around = PanelLayout.Around(selected.Select(c => PanelRules.DrawnPlace(c.Model)));
        CanvasItem panel = CanvasItem.Create(
            pad.Id, CanvasItemType.Panel, definition.NewTitle, around, StorageMode.Inline, now, textContent: definition.InitialContent, zIndex: GetNextZIndex());
        List<CanvasItem> cards = [.. selected.Select(c => CanvasItemCopy.Clone(c.Model))];
        cards.ForEach(c => PanelRules.Put(c, panel.Id, now));
        await CommitGraphEditAsync(
            new CardGraphEdit(selected.Count == 1 ? $"Put “{selected[0].Title}” in a panel" : $"Put {selected.Count} cards in a panel", [panel, .. cards], [], [], []) { ArePanelsDecided = true },
            syncView: true);
    }

    private async Task OutOfPanelAsync()
    {
        List<CanvasItemViewModel> selected = [.. GetSelectedItems().Where(c => c.Panel is not null)];
        if (selected.Count == 0)
        {
            return;
        }

        await CommitAllEditsAsync();
        DateTimeOffset now = _clock.UtcNow;
        List<PanelElementViewModel> panels = [.. selected.Select(c => c.Panel!).Distinct()];
        double left = selected.Min(c => c.X), top = selected.Min(c => c.Y);
        Point free = FreeSpot(panels.Max(p => p.X + p.Width) + BesidePanel, top, selected.Max(c => c.X + c.Width) - left, selected.Max(c => c.Y + c.EffectiveHeight) - top);
        string step = $"Take {(selected.Count == 1 ? $"“{selected[0].Title}”" : $"{selected.Count} cards")} out of {(panels.Count == 1 ? $"“{panels[0].Title}”" : "their panels")}";
        foreach (CanvasItemViewModel card in selected)
        {
            card.UpdatePositionFromDrag(card.X + free.X - left, card.Y + free.Y - top, now);
            card.PutInPanel(null, now);
        }

        await SaveCardsAsync(step, [.. selected.Select(c => c.Model)], arePanelsDecided: true);
    }

    internal Task ArrangePanelAsync(PanelElementViewModel panel, PanelArrange arrange)
    {
        if (panel.Arrange == arrange)
        {
            return Task.CompletedTask;
        }

        panel.SetArrange(arrange, _clock.UtcNow);
        return SaveCardsAsync($"Arrange “{panel.Title}”: {arrange.ToString().ToLowerInvariant()}", [panel.Model]);
    }

    /// <summary>Asks, then deletes the panel and all cards in it as one step.</summary>
    internal async Task DeletePanelWithCardsAsync(PanelElementViewModel panel)
    {
        IReadOnlyList<CanvasItemViewModel> cards = panel.Cards;
        if (_dialogService is null || IsGuestPad)
        {
            return;
        }

        string ending = string.Concat(cards.Select(c => c.EndsWhenDeleted).OfType<string>().Select(e => "\n\n" + e));
        string counted = cards.Count == 1 ? "the card in it" : $"the {cards.Count} cards in it";
        if (await _dialogService.ConfirmAsync(
            "Delete Panel and Cards", $"Delete “{panel.Title}” and {counted}? Ctrl+Z brings all of it back.{ending}", confirmLabel: "Delete All", cancelLabel: "Cancel", tone: DialogTone.Danger))
        {
            await DeleteCardsAsync([panel, .. cards], $"Delete “{panel.Title}” and {counted}");
        }
    }

    // ---------------------------------------------------------------- folded panels

    /// <summary>Unfolds the panel a card is in, so that the card can be shown. Somebody who only looks at a pad stores nothing.</summary>
    internal void ShowInPanel(CanvasItemViewModel card)
    {
        if (card.Panel is not { IsCollapsed: true } panel)
        {
            return;
        }

        panel.Model.SetCollapsed(false, _clock.UtcNow);
        panel.RefreshFromModel();
        if (!IsGuestPad)
        {
            _ = RunGuardedAsync("Unfold Panel", () => SaveCardsAsync($"Unfold “{panel.Title}”", [panel.Model]));
        }
    }

    /// <summary>The height to keep free for a card: a folded panel needs its whole place again.</summary>
    private static double PlaceHeight(CanvasItemViewModel card) => card is PanelElementViewModel ? card.Height : card.EffectiveHeight;

    // ---------------------------------------------------------------- what follows from a change

    /// <summary>Where every card is, before something is written; null when there is no panel to follow.</summary>
    private Dictionary<Guid, CanvasRect>? PlacesNow() => _panels.Count == 0 ? null : Items.ToDictionary(i => i.Id, i => i.Model.Bounds);

    /// <summary>
    /// Shows what the rewriter did for the panels beyond what was asked: cards that went along or were arranged, a panel that grew.
    /// A card that the user moved again since <paramref name="before"/> stays where it is now.
    /// </summary>
    private void MirrorPlaces(CanvasChangeSet change, Dictionary<Guid, CanvasRect>? before)
    {
        if (before is null)
        {
            return;
        }

        Dictionary<Guid, CanvasItem> after = change.ItemsAfter.Where(i => i.BoardId == ActiveBoard?.Id).ToDictionary(i => i.Id);
        foreach (CanvasItemViewModel card in Items)
        {
            if (after.TryGetValue(card.Id, out CanvasItem? stored) && before.TryGetValue(card.Id, out CanvasRect place) && place == card.Model.Bounds)
            {
                card.ShowPlace(stored, _clock.UtcNow);
            }
        }
    }

    /// <summary><see cref="RecordCreated"/> for cards that were just made at a place: one that lies on an open panel is in it, in the same step.</summary>
    private async Task RecordMadeAsync(string description, IReadOnlyList<CanvasItem> created)
    {
        if (_cardGraph is null || PlacesNow() is not { } before || ActiveBoard is not { } pad)
        {
            RecordCreated(description, created);
            return;
        }

        CanvasChangeSet made = PanelRules.Follow(
            [.. Items.Select(i => CanvasItemCopy.Clone(i.Model))], pad.Id, new CanvasChangeSet(description, [], [.. created.Select(CanvasItemCopy.Clone)], [], []), isDecided: false, _clock.UtcNow);
        if (made.ItemsAfter.Count == created.Count && !made.ItemsAfter.Any(i => PanelRules.PanelOf(i) is not null))
        {
            RecordCreated(description, created);
            return;
        }

        await _selectionService.SaveMovedItemsAsync([.. made.ItemsAfter]);
        MirrorPlaces(made, before);
        if (!s_oneStep.Value)
        {
            RecordAsBoardOperation(made);
        }
    }
}
