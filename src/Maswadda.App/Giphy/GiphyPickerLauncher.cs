using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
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
/// the elements slider ("GIF / Sticker"), Quick Open, the card context menu ("React with a GIF…") and, for image
/// cards, "Make a Sticker from This Image" (L2.08 subject cut-out → frameless transparent PNG sticker).
/// </summary>
/// <remarks>
/// WAVE2-MERGE: when the element registry (F), the action descriptors (F/B1) and the card popover (B1) land, call
/// <see cref="Open"/> from the registry's "GIF / Sticker" slider entry (ElementDefinition.CreateNewAsync),
/// <see cref="ReactWithGifCommand"/> from a popover/context action "React with a GIF" (all cards, group Insert) and
/// <see cref="MakeStickerFromImageCommand"/> from the Image element's AI actions; B1's Quick Open keeps
/// "Insert GIF / Sticker / Video sticker" as a command.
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
    private readonly ISpatialVisionWorkflowPort? _vision;
    private readonly ILogger _logger;
    private GiphyPickerWindow? _window;

    public GiphyPickerLauncher(
        BoardViewModel board,
        GiphyPickerViewModel picker,
        GiphyInsertService inserter,
        INotificationCenter notifications,
        IOperationTracker operations,
        ISpatialVisionWorkflowPort? vision = null,
        ILogger<GiphyPickerLauncher>? logger = null)
    {
        _board = board;
        _picker = picker;
        _inserter = inserter;
        _notifications = notifications;
        _operations = operations;
        _vision = vision;
        _logger = (ILogger?)logger ?? NullLogger.Instance;

        _picker.InsertRequested += OnInsertRequested;
        _picker.CloseRequested += (_, _) => _window?.Close();

        OpenCommand = new RelayCommand(() => Open(), onError: ex => _notifications.ReportCrash("Open GIF picker", ex));
        ReactWithGifCommand = new RelayCommand(
            p => OpenForReaction(p as CanvasItemViewModel ?? _board.PrimarySelectedItem),
            p => (p as CanvasItemViewModel ?? _board.PrimarySelectedItem) is not null,
            ex => _notifications.ReportCrash("React with a GIF", ex));
        MakeStickerFromImageCommand = new AsyncRelayCommand(
            p => MakeStickerFromImageAsync(p as CanvasItemViewModel ?? _board.PrimarySelectedItem),
            p => (p as CanvasItemViewModel ?? _board.PrimarySelectedItem)?.IsImageCard == true,
            ex => _notifications.ReportCrash("Make Sticker from Image", ex));
    }

    /// <summary>Opens the picker; with cards selected it pre-searches with AI-suggested phrases from them.</summary>
    public ICommand OpenCommand { get; }

    /// <summary>Opens the picker for one card (parameter, or the selected card); the pick is placed next to it and linked.</summary>
    public ICommand ReactWithGifCommand { get; }

    /// <summary>Cuts the subject out of an image card into a frameless transparent sticker (parameter or selection).</summary>
    public ICommand MakeStickerFromImageCommand { get; }

    /// <summary>Opens (or re-focuses) the picker for the current selection.</summary>
    public void Open(GiphyMediaKind? preferredKind = null)
    {
        List<CanvasItemViewModel> selected = _board.Items.Where(i => i.IsSelected).ToList();
        List<string> texts = selected.Select(CardText).Where(t => t.Length > 0).ToList();
        ShowPicker(new GiphyPickerContext(texts, texts.Count, PreferredKind: preferredKind));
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
    /// Plain text of a card for the local suggestion model. Secret cards contribute nothing; GIPHY cards only their title.
    /// WAVE2-MERGE: switch to the base element's AI-context text (F) so every element decides what it shares.
    /// </summary>
    internal static string CardText(CanvasItemViewModel card)
    {
        if (card.ItemType == CanvasItemType.Secret)
        {
            return string.Empty;
        }

        if (GiphyMediaKinds.IsGiphyElement(card.ItemType) || card.ItemType is CanvasItemType.Image or CanvasItemType.Video or CanvasItemType.Audio)
        {
            return card.Title?.Trim() ?? string.Empty;
        }

        string title = card.Title?.Trim() ?? string.Empty;
        string body = card.TextContent?.Trim() ?? string.Empty;
        return body.Length == 0 ? title : $"{title}\n{body}";
    }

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
        Point center = reactTo is not null
            ? new Point(reactTo.X + reactTo.Width + ReactionGap + (width / 2.0), reactTo.Y + (height / 2.0))
            : _board.GetViewportCenterWorld();

        using IOperationHandle op = _operations.Begin($"Saving {GiphyMediaKinds.DisplayName(item.Kind)} into the vault", item.DisplayTitle);
        GiphyResult<CanvasItem> result = await _inserter.InsertAsync(new GiphyInsertRequest(
            _board.ActiveBoard.Id,
            item,
            center.X,
            center.Y,
            NextZIndex(),
            e.SearchPhrase,
            reactTo?.Id));

        if (!result.IsSuccess)
        {
            op.Fail(result.Message ?? "Insert failed");
            _picker.ReportInsertFailure(result.Message ?? GiphyMessages.For(result.Status));
            return;
        }

        CanvasItemViewModel card = _board.AddSavedItem(result.Value!);
        if (reactTo is not null)
        {
            await _board.ConnectCardsAsync(reactTo, card, "reaction");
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

    private async Task MakeStickerFromImageAsync(CanvasItemViewModel? card)
    {
        if (card is not { IsImageCard: true } || string.IsNullOrWhiteSpace(card.ResolvedFilePath) || !File.Exists(card.ResolvedFilePath))
        {
            _notifications.Publish("Make Sticker", "Select an image card whose file is on this PC.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_vision is null)
        {
            _notifications.Publish("Make Sticker", "The subject cut-out service is not available in this build.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        using IOperationHandle op = _operations.Begin("Making a sticker from the image", card.Title);
        string path = card.ResolvedFilePath;
        AiResult<byte[]> cutout = await Task.Run(() => _vision.CutoutSubjectMaskAsync(path));
        if (!cutout.IsSuccess)
        {
            op.Fail(cutout.Message ?? "Cut-out failed");
            _notifications.Publish(
                "Make Sticker",
                cutout.Message ?? "The subject could not be cut out. Try an image with a clear subject.",
                cutout.Status == AiCapabilityStatus.NotConfigured ? ToastSeverity.Info : ToastSeverity.Warning,
                NotificationCategory.Feature);
            return;
        }

        (int pixelWidth, int pixelHeight) = ReadPngSize(cutout.Value!);
        CanvasItem sticker = await _inserter.CreateStickerFromPngAsync(card.Model, cutout.Value!, pixelWidth, pixelHeight, NextZIndex());
        CanvasItemViewModel stickerCard = _board.AddSavedItem(sticker);
        await _board.ConnectCardsAsync(card, stickerCard, "sticker");
        op.Complete("Sticker created");
        _notifications.Publish("Sticker created", "Cut the subject out into a transparent sticker next to the image.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private static (int Width, int Height) ReadPngSize(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            BitmapFrame frame = decoder.Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException)
        {
            return (0, 0);
        }
    }

    private int NextZIndex() => _board.Items.Count == 0 ? 1 : _board.Items.Max(i => i.ZIndex) + 1;
}
