using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Image with caption; zoom, filters and the interactive OCR overlay live in the preview.</summary>
public sealed class ImageElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Image;
    public override string DisplayName => "Image";
    public override string? SettingsKey => nameof(AppSettings.SmartInvertImagesInDarkThemes);
    public override IReadOnlyList<string> OtherNames => ["photo", "picture", "screenshot", "صورة", "صور"];
    public override string BadgeColor => "#059669";
    public override string IconKey => "IconPreview";
    public override int SliderOrder => 0;
    public override MediaFit? DefaultMediaFit => MediaFit.Fit;
    public override string? ResourceDictionaryPath => "Elements/Files/ImageElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new ImageElementViewModel(this, model, services);
}

/// <summary>
/// Image element: thumbnail decoded off the UI thread plus the Level 1/2 vision actions. With Settings ▸ Appearance ▸
/// "Invert whiteboard images in dark themes" on and a dark theme, light line art (whiteboards, scans, diagrams) is
/// shown light-on-dark through G's smart invert (hues kept, the file never changed; cached per file and date).
/// </summary>
public sealed class ImageElementViewModel : FileElementViewModel
{
    private const int ThumbnailDecodeWidth = 480;
    private const int MaxCoverDecodeWidth = 1920;
    private const int InvertRenderSize = 960;

    private static readonly ConcurrentDictionary<string, InvertCacheEntry> InvertCache = new(StringComparer.OrdinalIgnoreCase);

    private ImageSource? _invertedSource;
    private CancellationTokenSource? _invertCts;

    public ImageElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        if (Tools?.Settings is { } settings)
        {
            settings.SettingsChanged += OnSettingsChanged;
        }
    }

    /// <summary>What the card shows: the dark-theme inverted copy when it applies, else the thumbnail.</summary>
    public ImageSource? DisplaySource => _invertedSource ?? ThumbnailSource;

    /// <summary>True while the card shows the inverted copy (a small badge says so).</summary>
    public bool IsShowingInverted => _invertedSource is not null;

    /// <summary>
    /// True when the smart invert applies: the setting is on, the theme is dark and the image was found to be light
    /// line art (whiteboard, scan, diagram). Photos are never inverted.
    /// </summary>
    public static bool ShouldInvert(AppSettings? settings, ImageInvertAnalysis? analysis) =>
        settings is { SmartInvertImagesInDarkThemes: true, IsDarkTheme: true } && analysis is { IsLightLineArt: true };

    /// <summary>Re-checks the smart invert (setting, theme, the file) and shows or hides the inverted copy.</summary>
    public async Task UpdateSmartInvertAsync()
    {
        AppSettings? settings = Tools?.Settings?.Current;
        IImageSmartInvertPort? port = Tools?.ImageInvert;
        string? path = ResolvedFilePath;
        if (port is null || settings is not { SmartInvertImagesInDarkThemes: true, IsDarkTheme: true } ||
            string.IsNullOrWhiteSpace(path) || await Task.Run(() => File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0) is not (> 0 and var changed))
        {
            SetInverted(null);
            return;
        }

        string key = $"{path}|{changed}";
        if (!InvertCache.TryGetValue(key, out InvertCacheEntry? entry))
        {
            _invertCts?.Cancel();
            _invertCts?.Dispose();
            _invertCts = new CancellationTokenSource();
            CancellationToken ct = _invertCts.Token;
            try
            {
                entry = await Task.Run(() => BuildInvertEntryAsync(port, settings, path, ct), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            InvertCache[key] = entry;
        }

        if (!IsDisposed && ResolvedFilePath == path && Tools?.Settings?.Current is { SmartInvertImagesInDarkThemes: true, IsDarkTheme: true })
        {
            SetInverted(entry.Inverted);
        }
    }

    protected override void OnThumbnailChanged()
    {
        OnPropertyChanged(nameof(DisplaySource));
        _ = UpdateSmartInvertSafelyAsync();
    }

    protected override void OnDisposing()
    {
        if (Tools?.Settings is { } settings)
        {
            settings.SettingsChanged -= OnSettingsChanged;
        }

        _invertCts?.Cancel();
        _invertCts?.Dispose();
        _invertCts = null;
        base.OnDisposing();
    }

    private static async Task<InvertCacheEntry> BuildInvertEntryAsync(IImageSmartInvertPort port, AppSettings settings, string path, CancellationToken ct)
    {
        AiResult<ImageInvertAnalysis> analysis = await port.AnalyzeAsync(path, ct).ConfigureAwait(false);
        if (!ShouldInvert(settings, analysis.Value))
        {
            return new InvertCacheEntry(null);
        }

        AiResult<byte[]> png = await port.RenderInvertedAsync(path, InvertRenderSize, ct).ConfigureAwait(false);
        return new InvertCacheEntry(png.IsSuccess ? PngImages.Decode(png.Value!) : null);
    }

    private void SetInverted(ImageSource? inverted)
    {
        if (ReferenceEquals(_invertedSource, inverted))
        {
            return;
        }

        _invertedSource = inverted;
        OnPropertyChanged(nameof(DisplaySource));
        OnPropertyChanged(nameof(IsShowingInverted));
    }

    private void OnSettingsChanged(AppSettings settings) =>
        _ = DeliveryBus.RunOnUiAsync(() => _ = UpdateSmartInvertSafelyAsync());

    private async Task UpdateSmartInvertSafelyAsync()
    {
        try
        {
            await UpdateSmartInvertAsync();
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Smart invert skipped for {ItemId}.", Id);
        }
    }

    /// <summary>A cached smart-invert result: the inverted copy, or null when the image is not light line art.</summary>
    private sealed record InvertCacheEntry(ImageSource? Inverted);

    /// <summary>The preview offers zoom, enhancement filters and the OCR overlay.</summary>
    public override bool UsesSpecializedPreview => true;

    protected override bool LoadsThumbnail => true;

    protected override bool ReportsThumbnailErrors => true;

    protected override ImageSource? DecodeThumbnail(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        int width = IsMediaCover ? CoverDecodeWidth(path) : ThumbnailDecodeWidth;
        using FileStream stream = OpenPicture(path); // given a path, a picture that cannot be read keeps its file open
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Opens a picture to read it, so that the card or its pad can still be deleted, with the file, at that moment.</summary>
    internal static FileStream OpenPicture(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    /// <summary>A wide picture that fills a tall card is drawn by its height, so it needs more than the usual width.</summary>
    private static int CoverDecodeWidth(string path)
    {
        using FileStream stream = OpenPicture(path);
        BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int wanted = (int)Math.Min((double)ThumbnailDecodeWidth * frame.PixelWidth / frame.PixelHeight, frame.PixelWidth);
        return Math.Clamp(wanted, ThumbnailDecodeWidth, MaxCoverDecodeWidth);
    }

    /// <summary>The picture on the card stays until the sharper one is there.</summary>
    protected override void OnMediaFitChanged()
    {
        if (IsMediaCover && ThumbnailSource is BitmapSource { PixelHeight: < ThumbnailDecodeWidth })
        {
            StartThumbnailLoad();
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add("ai.ocr", "OCR / Extract Caption (Idrak)", b.OcrPrimaryItemCommand, ActionGroups.Ai, 0, Everywhere, requiresAi: true);

        // B2's Pad ▾ command, offered on the card it applies to (structural, so in the context menu).
        if (b.SetCardImageAsBackgroundCommand is { } setBackground)
        {
            actions.Add("image.setBackground", "Set as Pad Background", setBackground, ActionGroups.Open, 60,
                ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, parameter: this,
                toolTip: "Use this image as the pad's background (Pad ▾ adjusts fill, dim and blur)");
        }
        actions.Add("image.optimize", "Optimize Vault Image Size (Idrak)", b.CompactPrimaryImageCommand, ActionGroups.Ai, 10, Everywhere,
            toolTip: "Compact image to optimized JPEG in vault (Idrak.Imaging)");
        actions.Add(new ActionDescriptor("image.vision", "Photo Tools (no AI model)")
        {
            Group = ActionGroups.Ai,
            Order = 20,
            Placement = Everywhere,
            RequiresAi = true,
            ToolTip = "Calculated from the picture itself; no model is used",
            Children =
            [
                new ActionDescriptor("image.vision.deskew", "Flatten Photo / Deskew", b.RectifyPrimaryImageCommand),
                new ActionDescriptor("image.vision.isolateInk", "Isolate Sketch / Ink PNG", b.IsolatePrimaryInkCommand),
                new ActionDescriptor("image.vision.palette", "Sample & Apply Palette Harmony", b.ApplyPrimaryImagePaletteCommand),
                new ActionDescriptor("image.vision.normalizeScan", "Normalize Scan Lighting & Shadows", b.NormalizePrimaryScanCommand)
            ]
        });
    }
}
