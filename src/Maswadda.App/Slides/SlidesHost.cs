using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Slides;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Slides;

/// <summary>
/// "Slides…" (W17) under Export ▾ and in the command palette. A slide show is kept as a Markdown card of its pad
/// (<see cref="SlideShowText"/>), so undo, copies and sharing work as for every card; "Open Slides…" on it opens it again.
/// </summary>
public sealed class SlidesHost(MainViewModel main, ISlidesPort port, ICanvasItemRepository cards, IUiDeliveryBus bus, IDateTimeProvider clock, INotificationCenter notifications) : ICardActionProvider
{
    public const string ActionId = "slides.open";
    public const string ShowActionId = "slides.show";

    private readonly List<(Guid Card, SlidesWindow Window)> _open = [];
    private Window? _mainWindow;

    public void Attach(Window mainWindow)
    {
        _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
        main.SlidesCommand = new AsyncRelayCommand(OpenAsync, onError: ex => notifications.ReportCrash("Slides", ex));
        main.Board.CardActionProviders.Add(this);
    }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (!SlidesPad.IsSlides(element))
        {
            return;
        }

        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.CommandPalette;
        actions.Add(ShowActionId, "Show Slides", new RelayCommand(() => OpenCard(element, show: true)), ActionGroups.Element, 0, Everywhere, iconKey: "IconPlay", toolTip: "Show the slides full screen");
        actions.Add(ActionId, "Open Slides…", new RelayCommand(() => OpenCard(element, show: false)), ActionGroups.Element, 1, Everywhere, toolTip: "Change the slides, then show them full screen");
    }

    /// <summary>The window's view model for the open pad: its kept show, or a new one. Null when no pad is open.</summary>
    /// <param name="card">The slides card to open, or null for a new show.</param>
    /// <param name="cardNow">Gets the id of the card the show is kept in, each time it is kept.</param>
    public SlidesViewModel? Create(CanvasItemViewModel? card, Action<Guid>? cardNow = null)
    {
        if (SlidesPad.Of(main.Board) is not { } pad)
        {
            return null;
        }

        Guid? kept = card?.Id;
        SlideShow? show = card is null ? null : SlideShowText.Read(card.TextContent);
        string? from = card is null ? null : CardMetadata.Parse(card.Model.Metadata).GetText(SlideShowText.Mark);
        Guid[]? ids = from is null or SlideShowText.WholePad ? null : [.. from.Split(',').Select(id => Guid.TryParse(id, out Guid found) ? found : Guid.Empty)];
        return new SlidesViewModel(port, bus, pad, show, ids, async (now, madeFrom) =>
        {
            Guid id = await KeepAsync(pad, kept, now, madeFrom);
            kept = id;
            cardNow?.Invoke(id);
        });
    }

    /// <summary>With cards selected, a new show of them; else the pad's newest show, or a new one of the whole pad.</summary>
    private async Task OpenAsync()
    {
        await main.Board.CommitAllEditsAsync(); // the text being typed now is on the slides too
        if (!main.Board.HasActiveBoard)
        {
            notifications.Publish("No pad is open", "Open a pad first, then make slides from it.", ToastSeverity.Info);
            return;
        }

        IReadOnlyList<CanvasItemViewModel> selected = main.Board.GetSelectedItems();
        IEnumerable<CanvasItemViewModel> shows = (selected.Count > 0 ? selected : main.Board.Items).Where(SlidesPad.IsSlides);
        OpenCard(shows.Any() && selected.Count <= 1 ? shows.MaxBy(s => s.Model.CreatedAt) : null, show: false);
    }

    private void OpenCard(CanvasItemViewModel? card, bool show)
    {
        if (card is not null && _open.Find(o => o.Card == card.Id).Window is { } there)
        {
            there.Activate();
            if (show)
            {
                there.ShowSlides();
            }

            return;
        }

        SlidesWindow? window = null;
        if (Create(card, id => Remember(id, window!)) is not { } viewModel)
        {
            return;
        }

        window = new SlidesWindow(viewModel, ex => notifications.ReportCrash("Slides", ex)) { Owner = _mainWindow };
        if (card is not null)
        {
            Remember(card.Id, window);
        }

        window.Closed += (_, _) => _open.RemoveAll(o => o.Window == window);
        window.Show();
        if (show)
        {
            window.ShowSlides();
        }
    }

    private void Remember(Guid card, SlidesWindow window)
    {
        _open.RemoveAll(o => o.Window == window);
        if (window.IsVisible || !_open.Exists(o => o.Card == card))
        {
            _open.Add((card, window));
        }
    }

    /// <summary>Writes the show into its card, or a new card right of the pad's cards when there is none (any more). One undo step.</summary>
    private async Task<Guid> KeepAsync(SlidesPad pad, Guid? kept, SlideShow show, string madeFrom)
    {
        await main.Board.CommitAllEditsAsync();
        string text = SlideShowText.Write(show, pad.BoardId, id => pad.Find(id)?.Card.Title);
        CanvasItem? card = kept is { } id ? await cards.GetByIdAsync(id) : null;
        bool isNew = card is null;
        if (card is null)
        {
            Size size = ElementRegistry.Default.Get(CanvasItemType.Code).DefaultSize;
            card = CanvasItem.Create(
                pad.BoardId, CanvasItemType.Code, $"Slides: {pad.Title}", await PlaceAsync(pad.BoardId, size), StorageMode.Inline, clock.UtcNow, textContent: text,
                zIndex: main.Board.ActiveBoard?.Id == pad.BoardId ? main.Board.GetNextZIndex() : 0, codeLanguage: CodeLanguages.Markdown);
        }
        else
        {
            card.UpdateText(text, clock.UtcNow);
        }

        card.SetMetadata(CardMetadata.Parse(card.Metadata).WithText(SlideShowText.Mark, madeFrom).ToJson(), clock.UtcNow);
        await main.Board.CommitGraphEditAsync(CardGraphEdit.Of(isNew ? $"Add slides of “{pad.Title}”" : "Change the slides", [card]), syncView: true);
        return card.Id;
    }

    private async Task<CanvasRect> PlaceAsync(Guid boardId, Size size)
    {
        IReadOnlyList<CanvasItem> others = await cards.GetByBoardIdAsync(boardId);
        double x = others.Count == 0 ? 0 : others.Max(c => c.Bounds.X + c.Bounds.Width) + 60;
        double y = others.Count == 0 ? 0 : others.Min(c => c.Bounds.Y);
        return CanvasRect.Create(x, y, size.Width, size.Height);
    }
}
