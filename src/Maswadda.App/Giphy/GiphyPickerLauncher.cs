using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.Giphy;

/// <summary>
/// Opens the GIPHY picker from the app's entry points and turns a pick into a card on the active pad. Entry points:
/// the elements slider ("GIF / Sticker"), Quick Open and the card context menu ("React with a GIF…").
/// </summary>
/// <remarks>
/// Entry points are registry-driven: the GIF element definition's slider / Quick Open entry ("GIF / Sticker") calls
/// <see cref="Open"/>, and the GIF definition contributes the "React with a GIF…" action descriptor
/// (src/Maswadda.App/Elements/Giphy/GiphyElements.cs).
/// </remarks>
public sealed class GiphyPickerLauncher
{
    /// <summary>Gap between a card and the GIF reacting to it (same spacing as AI child cards).</summary>
    private const double ReactionGap = 44;

    private readonly BoardViewModel _board;
    private readonly GiphyPickerViewModel _picker;
    private readonly GiphyInsertService _inserter;
    private readonly INotificationCenter _notifications;
    private readonly IOperationTracker _operations;
    private readonly ILogger _logger;
    private GiphyPickerWindow? _window;

    public GiphyPickerLauncher(
        BoardViewModel board,
        GiphyPickerViewModel picker,
        GiphyInsertService inserter,
        INotificationCenter notifications,
        IOperationTracker operations,
        ILogger<GiphyPickerLauncher>? logger = null,
        SettingsViewModel? settings = null)
    {
        _board = board;
        _picker = picker;
        _inserter = inserter;
        _notifications = notifications;
        _operations = operations;
        _logger = (ILogger?)logger ?? NullLogger.Instance;

        _picker.InsertRequested += OnInsertRequested;
        _picker.CloseRequested += (_, _) => _window?.Close();
        _picker.OpenSettingsRequested += (_, _) => settings?.OpenAt(Settings.SettingsCatalog.SetGiphyKeyAction);

        OpenCommand = new RelayCommand(() => Open(), onError: ex => _notifications.ReportCrash("Open GIF picker", ex));
        ReactWithGifCommand = new RelayCommand(
            p => OpenForReaction(p as CanvasItemViewModel ?? _board.PrimarySelectedItem),
            p => (p as CanvasItemViewModel ?? _board.PrimarySelectedItem) is not null,
            ex => _notifications.ReportCrash("React with a GIF", ex));
    }

    /// <summary>Opens the picker; with cards selected it pre-searches with AI-suggested phrases from them.</summary>
    public ICommand OpenCommand { get; }

    /// <summary>Opens the picker for one card (parameter, or the selected card); the pick is placed next to it and linked.</summary>
    public ICommand ReactWithGifCommand { get; }

    /// <summary>Opens (or re-focuses) the picker for the current selection.</summary>
    public void Open(GiphyMediaKind? preferredKind = null) => ShowPicker(ContextOfSelection(preferredKind));

    /// <summary>Opens the picker for an empty card, which gets the pick.</summary>
    public void OpenFor(CanvasItemViewModel empty, GiphyPickerContext context) => ShowPicker(context with { FillItemId = empty.Id });

    internal GiphyPickerContext ContextOfSelection(GiphyMediaKind? preferredKind)
    {
        List<CanvasItemViewModel> selected = _board.Items.Where(i => i.IsSelected).ToList();
        List<string> texts = selected.Select(CardText).Where(t => t.Length > 0).ToList();
        return new GiphyPickerContext(texts, texts.Count, PreferredKind: preferredKind);
    }

    /// <summary>Opens the picker to react to <paramref name="card"/>.</summary>
    public void OpenForReaction(CanvasItemViewModel? card)
    {
        if (card is null)
        {
            Open();
            return;
        }

        string text = CardText(card);
        ShowPicker(new GiphyPickerContext(
            text.Length > 0 ? [text] : [],
            text.Length > 0 ? 1 : 0,
            card.Id,
            card.Title));
    }

    /// <summary>
    /// Text of a card for the local suggestion model: the element's own AI-context text, so every element decides what
    /// it shares (Secret shares nothing; GIPHY cards only their title).
    /// </summary>
    internal static string CardText(CanvasItemViewModel card) => card.AiContextText?.Trim() ?? string.Empty;

    private void ShowPicker(GiphyPickerContext context)
    {
        if (_window is null)
        {
            _window = new GiphyPickerWindow(_picker) { Owner = System.Windows.Application.Current?.MainWindow };
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        else
        {
            _window.Activate();
        }

        _ = OpenPickerAsync(context);
    }

    private async Task OpenPickerAsync(GiphyPickerContext context)
    {
        try
        {
            await _picker.OpenAsync(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening the GIF picker failed.");
            _notifications.ReportCrash("Open GIF picker", ex);
        }
    }

    private async void OnInsertRequested(object? sender, GiphyInsertRequestedEventArgs e)
    {
        try
        {
            await InsertAsync(e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Inserting GIPHY item {GiphyId} failed.", e.Item.Id);
            _picker.ReportInsertFailure($"Could not insert it: {ex.Message}");
        }
    }

    private async Task InsertAsync(GiphyInsertRequestedEventArgs e)
    {
        if (_board.ActiveBoard is null)
        {
            _picker.ReportInsertFailure("Open a pad first, then insert the GIF.");
            return;
        }

        GiphyItem item = e.Item;
        GiphyRendition? rendition = GiphyRenditionSelector.SelectForInsert(item);
        (double width, double height) = GiphyCardSizing.Fit(rendition?.Width ?? 0, rendition?.Height ?? 0, item.Kind);

        CanvasItemViewModel? reactTo = e.Context.ReactToItemId is { } id ? _board.Items.FirstOrDefault(i => i.Id == id) : null;
        CanvasItemViewModel? empty = e.Context.FillItemId is { } fill ? _board.Items.FirstOrDefault(i => i.Id == fill && i.AsksForTarget) : null;
        Point center = empty is not null ? new Point(empty.X + (empty.Width / 2.0), empty.Y + (empty.Height / 2.0))
            : reactTo is not null
            ? _board.FreeSpot(reactTo.X + reactTo.Width + ReactionGap, reactTo.Y, width, height) + new Vector(width / 2.0, height / 2.0)
            : _board.GetViewportCenterWorld();

        using IOperationHandle op = _operations.Begin($"Saving {GiphyMediaKinds.DisplayName(item.Kind)} into the vault", item.DisplayTitle);
        GiphyResult<CanvasItem> result = await _inserter.InsertAsync(new GiphyInsertRequest(
            _board.ActiveBoard.Id,
            item,
            center.X,
            center.Y,
            NextZIndex(),
            e.SearchPhrase,
            reactTo?.Id,
            Into: empty?.Model));

        if (!result.IsSuccess)
        {
            op.Fail(result.Message ?? "Insert failed");
            _picker.ReportInsertFailure(result.Message ?? GiphyMessages.For(result.Status));
            return;
        }

        if (empty is not null)
        {
            await _board.ReplaceEmptyAsync(empty, result.Value!);
        }
        else
        {
            await _board.RunAsOneStepAsync($"Add “{item.DisplayTitle}”", async () =>
            {
                CanvasItemViewModel card = _board.AddSavedItem(result.Value!);
                if (reactTo is not null)
                {
                    await _board.ConnectCardsAsync(reactTo, card, "reaction");
                }
            });
        }

        op.Complete("Saved");
        _picker.IsInserting = false;
        _window?.Close();
        _notifications.Publish(
            reactTo is null ? $"{GiphyMediaKinds.DisplayName(item.Kind)} added" : "Reaction added",
            $"Saved “{item.DisplayTitle}” in the pad's vault, so it works offline.",
            ToastSeverity.Success,
            NotificationCategory.Feature);
    }

    private int NextZIndex() => _board.Items.Count == 0 ? 1 : _board.Items.Max(i => i.ZIndex) + 1;
}
