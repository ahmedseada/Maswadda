using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.App.Services;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>Clickable OCR line bounding box shown over previewed images (L2.04).</summary>
public sealed class OcrLineOverlayItemViewModel : ObservableObject
{
    public OcrLineOverlayItemViewModel(DetectedOcrLine line)
    {
        Line = line;
    }

    public DetectedOcrLine Line { get; }
    public int Index => Line.Index;
    public double X => Line.X;
    public double Y => Line.Y;
    public double Width => Line.Width;
    public double Height => Line.Height;
    public string Text => Line.Text;
    public bool IsRightToLeft => Line.IsRightToLeft;
    public string ToolTipText => $"Click to spawn card: {Line.Text}";
}

/// <summary>Timestamped transcript row synced with media playback position (L2.16).</summary>
public sealed class TranscriptSegmentItemViewModel : ObservableObject
{
    private bool _isActive;
    private bool _isSearchMatch;

    public TranscriptSegmentItemViewModel(TimestampedTranscriptSegment segment)
    {
        Segment = segment;
    }

    public TimestampedTranscriptSegment Segment { get; }
    public int Index => Segment.Index;
    public double StartSeconds => Segment.StartSeconds;
    public double EndSeconds => Segment.EndSeconds;
    public string Text => Segment.Text;
    public string TimeLabel => $"{TimeSpan.FromSeconds(StartSeconds):mm\\:ss}";

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>True when the segment matches the transcript search (Ctrl+F in the popup).</summary>
    public bool IsSearchMatch
    {
        get => _isSearchMatch;
        set => SetProperty(ref _isSearchMatch, value);
    }
}

/// <summary>Word token highlighted during forced audio-to-script playback (L2.19).</summary>
public sealed class AlignedWordViewModel : ObservableObject
{
    private bool _isActive;

    public AlignedWordViewModel(AlignedScriptWord word)
    {
        Word = word;
    }

    public AlignedScriptWord Word { get; }
    public string Text => Word.Word;
    public double StartSeconds => Word.StartSeconds;
    public double EndSeconds => Word.EndSeconds;

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

/// <summary>Payload emitted when a user clicks an OCR line in Quick Preview to spawn a card on the board (L2.04).</summary>
public sealed record SpawnCardFromPreviewRequest(string Title, string Content, bool IsRightToLeft);

/// <summary>
/// ViewModel for the slide-over Quick Preview drawer supporting Text, Image, Audio, Video, and PDF
/// with crash-safe fallbacks to the default OS application.
/// </summary>
public sealed partial class QuickPreviewViewModel : ObservableObject, IDisposable
{
    private const int ScrubberWaveformBarCount = 64;

    private readonly QuickPreviewResolver _resolver;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<QuickPreviewViewModel> _logger;
    private readonly IImageEnhancementPort? _imageEnhancement;
    private readonly ISpatialVisionWorkflowPort? _spatialVision;
    private readonly ISpatialAudioWorkflowPort? _spatialAudio;
    private readonly IOperationTracker? _operations;

    private bool _isOpen;
    private bool _isExpandedFullSize;
    private CanvasItemViewModel? _currentItem;
    private PreviewKind _kind;
    private string _title = string.Empty;
    private string? _textContent;
    private string _browserUrl = string.Empty;
    private string? _resolvedPath;
    private string? _statusMessage;
    private string? _webViewFallbackMessage;
    private ImageSource? _previewImage;
    private double _imageZoom = 1.0;
    private ImageEnhancementPreset _activeEnhancement = ImageEnhancementPreset.Reset;
    private bool _isEnhancingImage;
    private bool _isMediaPlaying;
    private double _mediaPositionSeconds;
    private double _mediaDurationSeconds;
    private FlowDirection _textDirection = FlowDirection.LeftToRight;
    private double _ocrOverlayImageWidth = 100;
    private double _ocrOverlayImageHeight = 100;
    private string _activeSubtitleText = string.Empty;
    private string _lastSubtitlesContent = string.Empty;
    private string _lastSubtitlesExtension = ".srt";
    private string _alignmentScriptInput = string.Empty;
    private CancellationTokenSource? _imageLoadCts;
    private int _disposed;

    public QuickPreviewViewModel(
        QuickPreviewResolver resolver,
        IShellLauncherPort shellLauncher,
        ISettingsService settings,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<QuickPreviewViewModel> logger,
        IImageEnhancementPort? imageEnhancement = null,
        ISpatialVisionWorkflowPort? spatialVision = null,
        ISpatialAudioWorkflowPort? spatialAudio = null,
        IOperationTracker? operations = null,
        ElementTools? elementTools = null,
        RelatedCards.RelatedCardsViewModel? related = null,
        AskText.AskTextViewModel? askText = null)
    {
        _resolver = resolver;
        _shellLauncher = shellLauncher;
        _settings = settings;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _logger = logger;
        _imageEnhancement = imageEnhancement;
        _spatialVision = spatialVision;
        _spatialAudio = spatialAudio;
        _operations = operations;
        _elementTools = elementTools;
        Related = related;
        Related?.AttachPreview(Open);
        AskText = askText;
        InitializeAudioTools();

        CloseCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Preview", ex));
        ToggleExpandCommand = new RelayCommand(() => IsExpandedFullSize = !IsExpandedFullSize, onError: ex => _notifications.ReportCrash("Toggle Full Preview", ex));
        OpenInDefaultAppCommand = new AsyncRelayCommand(OpenInDefaultAppAsync, () => CanOpenExternally, ex => _notifications.ReportCrash("Open Default App", ex));
        RevealInExplorerCommand = new AsyncRelayCommand(RevealInExplorerAsync, () => HasFileOnDisk, ex => _notifications.ReportCrash("Reveal in Explorer", ex));
        ZoomImageInCommand = new RelayCommand(() => ImageZoom = Math.Min(4.0, Math.Round(ImageZoom + 0.25, 2)), () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        ZoomImageOutCommand = new RelayCommand(() => ImageZoom = Math.Max(0.25, Math.Round(ImageZoom - 0.25, 2)), () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        ResetImageZoomCommand = new RelayCommand(() => ImageZoom = 1.0, () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        EnhanceImageCommand = new AsyncRelayCommand<string>(ApplyImageEnhancementAsync, _ => IsImagePreview && HasFileOnDisk && !IsEnhancingImage, ex => _notifications.ReportCrash("Image Enhancement", ex));

        DetectOcrLinesCommand = new AsyncRelayCommand(DetectOcrLinesAsync, () => IsImagePreview && HasFileOnDisk, ex => _notifications.ReportCrash("Interactive OCR", ex));
        SpawnCardFromOcrLineCommand = new RelayCommand<OcrLineOverlayItemViewModel>(SpawnCardFromOcrLine, onError: ex => _notifications.ReportCrash("Spawn OCR Line Card", ex));
        ClearOcrOverlayCommand = new RelayCommand(ClearOcrOverlay, onError: ex => _notifications.ReportCrash("Clear OCR Overlay", ex));

        LoadTimestampedTranscriptCommand = new AsyncRelayCommand(LoadTimestampedTranscriptAsync, () => IsMediaPreview && HasFileOnDisk, ex => _notifications.ReportCrash("Timestamped Transcript", ex));
        SeekToSegmentCommand = new RelayCommand<TranscriptSegmentItemViewModel>(SeekToSegment, onError: ex => _notifications.ReportCrash("Seek Segment", ex));
        GenerateSubtitlesCommand = new AsyncRelayCommand<string>(GenerateSubtitlesAsync, _ => IsMediaPreview && HasFileOnDisk, ex => _notifications.ReportCrash("Generate Subtitles", ex));
        ExportSubtitlesCommand = new AsyncRelayCommand(ExportSubtitlesAsync, () => !string.IsNullOrWhiteSpace(LastSubtitlesContent), ex => _notifications.ReportCrash("Export Subtitles", ex));
        AlignScriptCommand = new AsyncRelayCommand(AlignScriptAsync, () => IsMediaPreview && HasFileOnDisk, ex => _notifications.ReportCrash("Align Script", ex));
        SaveBrowserUrlToCardCommand = new AsyncRelayCommand(SaveBrowserUrlToCardAsync, () => CanSaveBrowserUrlToCard, ex => _notifications.ReportCrash("Save URL to Card", ex));
    }

    public event EventHandler? PreviewTargetChanged;
    public event EventHandler<double>? MediaSeekRequested;
    public event EventHandler<SpawnCardFromPreviewRequest>? SpawnTextCardRequested;

    public ObservableCollection<OcrLineOverlayItemViewModel> OcrOverlayLines { get; } = [];
    public ObservableCollection<TranscriptSegmentItemViewModel> TranscriptSegments { get; } = [];
    public ObservableCollection<AlignedWordViewModel> AlignedWords { get; } = [];

    /// <summary>Waveform bars (AudioSpectrumBuilder) shown above the timestamped transcript; played bars light up (L2.16).</summary>
    public ObservableCollection<SpectrumBarViewModel> ScrubberWaveformBars { get; } = [];

    public ICommand CloseCommand { get; }
    public ICommand ToggleExpandCommand { get; }
    public ICommand OpenInDefaultAppCommand { get; }
    public ICommand RevealInExplorerCommand { get; }
    public ICommand ZoomImageInCommand { get; }
    public ICommand ZoomImageOutCommand { get; }
    public ICommand ResetImageZoomCommand { get; }
    public ICommand EnhanceImageCommand { get; }
    public ICommand DetectOcrLinesCommand { get; }
    public ICommand SpawnCardFromOcrLineCommand { get; }
    public ICommand ClearOcrOverlayCommand { get; }
    public ICommand LoadTimestampedTranscriptCommand { get; }
    public ICommand SeekToSegmentCommand { get; }
    public ICommand GenerateSubtitlesCommand { get; }
    public ICommand ExportSubtitlesCommand { get; }
    public ICommand AlignScriptCommand { get; }

    /// <summary>D28: points the Link card at the page browsed in the popup (and fetches its preview).</summary>
    public ICommand SaveBrowserUrlToCardCommand { get; }

    /// <summary>True when the popup browsed away from the Link card's URL.</summary>
    public bool CanSaveBrowserUrlToCard =>
        CurrentItem is Elements.LinkElementViewModel link &&
        Application.Elements.HttpUrl.TryParse(BrowserUrl, assumeHttps: false, out Uri? browsed) &&
        !(Application.Elements.HttpUrl.TryParse(link.LinkTarget, assumeHttps: true, out Uri? stored) &&
          string.Equals(browsed.AbsoluteUri, stored.AbsoluteUri, StringComparison.Ordinal));

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsExpandedFullSize
    {
        get => _isExpandedFullSize;
        set
        {
            if (SetProperty(ref _isExpandedFullSize, value))
            {
                OnPropertyChanged(nameof(ExpandButtonLabel));
            }
        }
    }

    public string ExpandButtonLabel => IsExpandedFullSize ? "Restore Popup" : "Full Size";

    public string BrowserUrl
    {
        get => _browserUrl;
        set
        {
            if (SetProperty(ref _browserUrl, value))
            {
                OnPropertyChanged(nameof(CanSaveBrowserUrlToCard));
                (SaveBrowserUrlToCardCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            }
        }
    }

    private async Task SaveBrowserUrlToCardAsync()
    {
        if (CurrentItem is Elements.LinkElementViewModel link && await link.ChangeUrlAsync(BrowserUrl))
        {
            Title = link.Title;
            OnPropertyChanged(nameof(CanSaveBrowserUrlToCard));
            (SaveBrowserUrlToCardCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            _notifications.Publish("Saved to Card", "The card now points at this page.", ToastSeverity.Success);
        }
    }

    /// <summary>The cards closest to the previewed one, or null when the feature is not registered.</summary>
    public RelatedCards.RelatedCardsViewModel? Related { get; }

    /// <summary>Reading and asking a PDF, a web page or a folder, or null when the feature is not registered.</summary>
    public AskText.AskTextViewModel? AskText { get; }

    public CanvasItemViewModel? CurrentItem
    {
        get => _currentItem;
        private set
        {
            if (SetProperty(ref _currentItem, value))
            {
                NotifyPreviewKindFlags();
                _ = Related?.ShowForAsync(value);
                AskText?.PreviewShows(value);
            }
        }
    }

    public PreviewKind Kind
    {
        get => _kind;
        private set
        {
            if (SetProperty(ref _kind, value))
            {
                NotifyPreviewKindFlags();
                ((RelayCommand)ZoomImageInCommand).NotifyCanExecuteChanged();
                ((RelayCommand)ZoomImageOutCommand).NotifyCanExecuteChanged();
                ((RelayCommand)ResetImageZoomCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand<string>)EnhanceImageCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)DetectOcrLinesCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)LoadTimestampedTranscriptCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand<string>)GenerateSubtitlesCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)AlignScriptCommand).NotifyCanExecuteChanged();
            }
        }
    }

    private void NotifyPreviewKindFlags()
    {
        OnPropertyChanged(nameof(IsTextPreview));
        OnPropertyChanged(nameof(IsElementBodyPreview));
        OnPropertyChanged(nameof(IsImagePreview));
        OnPropertyChanged(nameof(IsAudioPreview));
        OnPropertyChanged(nameof(IsVideoPreview));
        OnPropertyChanged(nameof(IsMediaPreview));
        OnPropertyChanged(nameof(IsPdfPreview));
        OnPropertyChanged(nameof(IsWebPreview));
        OnPropertyChanged(nameof(IsWebViewHostVisible));
        OnPropertyChanged(nameof(IsFallbackPreview));
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string? TextContent
    {
        get => _textContent;
        private set => SetProperty(ref _textContent, value);
    }

    public string? ResolvedPath
    {
        get => _resolvedPath;
        private set
        {
            if (SetProperty(ref _resolvedPath, value))
            {
                OnPropertyChanged(nameof(HasFileOnDisk));
                OnPropertyChanged(nameof(CanOpenExternally));
                ((AsyncRelayCommand)OpenInDefaultAppCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)RevealInExplorerCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public string? WebViewFallbackMessage
    {
        get => _webViewFallbackMessage;
        private set
        {
            if (SetProperty(ref _webViewFallbackMessage, value))
            {
                OnPropertyChanged(nameof(HasWebViewFallback));
            }
        }
    }

    public ImageSource? PreviewImage
    {
        get => _previewImage;
        private set => SetProperty(ref _previewImage, value);
    }

    public double ImageZoom
    {
        get => _imageZoom;
        set => SetProperty(ref _imageZoom, Math.Clamp(value, 0.25, 4.0));
    }

    public ImageEnhancementPreset ActiveEnhancement
    {
        get => _activeEnhancement;
        private set
        {
            if (SetProperty(ref _activeEnhancement, value))
            {
                OnPropertyChanged(nameof(EnhancementStatusLabel));
            }
        }
    }

    public bool IsEnhancingImage
    {
        get => _isEnhancingImage;
        private set
        {
            if (SetProperty(ref _isEnhancingImage, value))
            {
                ((AsyncRelayCommand<string>)EnhanceImageCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string EnhancementStatusLabel => ActiveEnhancement == ImageEnhancementPreset.Reset
        ? "Original"
        : $"Filter: {ActiveEnhancement}";

    public bool IsMediaPlaying
    {
        get => _isMediaPlaying;
        set => SetProperty(ref _isMediaPlaying, value);
    }

    public double MediaPositionSeconds
    {
        get => _mediaPositionSeconds;
        set
        {
            if (SetProperty(ref _mediaPositionSeconds, value))
            {
                OnPropertyChanged(nameof(MediaTimeDisplay));
                SyncActivePlaybackOverlays(value);
            }
        }
    }

    public double OcrOverlayImageWidth
    {
        get => _ocrOverlayImageWidth;
        private set => SetProperty(ref _ocrOverlayImageWidth, Math.Max(1.0, value));
    }

    public double OcrOverlayImageHeight
    {
        get => _ocrOverlayImageHeight;
        private set => SetProperty(ref _ocrOverlayImageHeight, Math.Max(1.0, value));
    }

    public bool HasOcrOverlayLines => OcrOverlayLines.Count > 0;
    public bool HasTranscriptSegments => TranscriptSegments.Count > 0;
    public bool HasAlignedWords => AlignedWords.Count > 0;
    public bool HasActiveSubtitle => !string.IsNullOrWhiteSpace(ActiveSubtitleText);

    public string ActiveSubtitleText
    {
        get => _activeSubtitleText;
        private set
        {
            if (SetProperty(ref _activeSubtitleText, value))
            {
                OnPropertyChanged(nameof(HasActiveSubtitle));
            }
        }
    }

    public string LastSubtitlesContent
    {
        get => _lastSubtitlesContent;
        private set
        {
            if (SetProperty(ref _lastSubtitlesContent, value))
            {
                ((AsyncRelayCommand)ExportSubtitlesCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string AlignmentScriptInput
    {
        get => _alignmentScriptInput;
        set => SetProperty(ref _alignmentScriptInput, value);
    }

    public double MediaDurationSeconds
    {
        get => _mediaDurationSeconds;
        set
        {
            if (SetProperty(ref _mediaDurationSeconds, value))
            {
                OnPropertyChanged(nameof(MediaTimeDisplay));
            }
        }
    }

    public FlowDirection TextDirection
    {
        get => _textDirection;
        private set => SetProperty(ref _textDirection, value);
    }

    public string MediaTimeDisplay =>
        $"{FormatSeconds(MediaPositionSeconds)} / {FormatSeconds(MediaDurationSeconds)}";

    public bool IsTextPreview => Kind == PreviewKind.Text;

    /// <summary>
    /// True when the popup hosts the element's own body template (the default for every element, so the popup and
    /// maximized view always match the card). Elements with a dedicated richer view opt out via
    /// <see cref="CanvasItemViewModel.UsesSpecializedPreview"/>.
    /// </summary>
    public bool IsElementBodyPreview => CurrentItem is { UsesSpecializedPreview: false };
    public bool IsImagePreview => Kind == PreviewKind.Image;
    public bool IsAudioPreview => Kind == PreviewKind.Audio;
    public bool IsVideoPreview => Kind == PreviewKind.Video;
    public bool IsMediaPreview => Kind is PreviewKind.Audio or PreviewKind.Video;
    public bool IsPdfPreview => Kind == PreviewKind.Pdf && !HasWebViewFallback;
    public bool IsWebPreview => Kind == PreviewKind.Web && !HasWebViewFallback;
    public bool IsWebViewHostVisible => (Kind == PreviewKind.Pdf || Kind == PreviewKind.Web) && !HasWebViewFallback;
    public bool IsFallbackPreview => !IsElementBodyPreview && (Kind == PreviewKind.None || HasWebViewFallback);
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public bool HasWebViewFallback => !string.IsNullOrWhiteSpace(WebViewFallbackMessage);

    public bool HasFileOnDisk
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ResolvedPath))
            {
                return false;
            }

            // D30: the element knows what "on disk" means (a folder card checks Directory.Exists).
            if (CurrentItem is { } item && string.Equals(item.ResolvedFilePath, ResolvedPath, StringComparison.OrdinalIgnoreCase))
            {
                return item.HasFileOnDisk;
            }

            return QuickDisk.FileExists(ResolvedPath, () => _ = _deliveryBus.RunOnUiAsync(() => OnPropertyChanged(nameof(HasFileOnDisk))));
        }
    }

    public bool CanOpenExternally =>
        HasFileOnDisk || (CurrentItem?.CanOpenLink ?? false);

    public bool ShouldAutoPlayMedia => _settings.Current.AutoPlayMediaInPreview;

    /// <summary>The page a PDF opens at, from 1; null for its start.</summary>
    public int? PdfPage { get; private set; }

    /// <summary>Opens the preview of a PDF card at <paramref name="page"/>.</summary>
    public void OpenPdfPage(CanvasItemViewModel item, int page)
    {
        PdfPage = page;
        try
        {
            Open(item);
        }
        finally
        {
            PdfPage = null;
        }
    }

    /// <summary>Where <see cref="PlayFrom"/> starts, until the player has the file open.</summary>
    public double? StartAtSeconds { get; private set; }

    /// <summary>Opens the recording and plays it from <paramref name="seconds"/>.</summary>
    public void PlayFrom(CanvasItemViewModel item, double seconds)
    {
        if (IsOpen && ReferenceEquals(CurrentItem, item) && IsMediaPlaying)
        {
            MediaPositionSeconds = seconds;
            MediaSeekRequested?.Invoke(this, seconds);
            return;
        }

        StartAtSeconds = seconds;
        Show(item);
    }

    /// <summary>The player has the file open: gives the start once.</summary>
    public double? TakeStart()
    {
        double? start = StartAtSeconds;
        StartAtSeconds = null;
        return start;
    }

    public void Open(CanvasItemViewModel item)
    {
        StartAtSeconds = null;
        Show(item);
    }

    private void Show(CanvasItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);

        try
        {
            item.StopMedia();
            CancelPendingImageLoad();

            PreviewDescriptor descriptor = _resolver.Resolve(item.Model, path => QuickDisk.FileExists(path), path => QuickDisk.FolderExists(path));

            CurrentItem = item;
            Title = descriptor.Title;
            TextContent = descriptor.TextContent;
            BrowserUrl = descriptor.Kind == PreviewKind.Web ? (item.LinkTarget ?? string.Empty) : string.Empty;
            TextDirection = item.Direction;
            ResolvedPath = descriptor.ResolvedPath;
            StatusMessage = descriptor.StatusMessage;
            WebViewFallbackMessage = null;
            PreviewImage = null;
            ImageZoom = 1.0;
            ActiveEnhancement = ImageEnhancementPreset.Reset;
            IsMediaPlaying = false;
            MediaPositionSeconds = 0;
            MediaDurationSeconds = 0;
            ClearOcrOverlay();
            ClearMediaOverlays();
            Kind = descriptor.Kind;
            IsOpen = true;

            if (descriptor.Kind == PreviewKind.Image && !string.IsNullOrWhiteSpace(descriptor.ResolvedPath))
            {
                LoadFullImageOffUiThread(descriptor.ResolvedPath);
            }

            PreviewTargetChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _notifications.ReportCrash("Quick Preview", ex);
            Kind = PreviewKind.None;
            StatusMessage = "Could not open preview safely. Try opening in your default application.";
            IsOpen = true;
        }
    }

    public void Close()
    {
        CancelPendingImageLoad();
        StartAtSeconds = null;
        IsOpen = false;
        IsMediaPlaying = false;
        PreviewImage = null;
        WebViewFallbackMessage = null;
        StatusMessage = null;
        CurrentItem = null;
        ClearOcrOverlay();
        ClearMediaOverlays();
        Kind = PreviewKind.None;
        PreviewTargetChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ReportMediaFailure(string userMessage, Exception? ex = null)
    {
        if (ex is not null)
        {
            _logger.LogWarning(ex, "Preview media playback failed: {Message}", userMessage);
        }
        else
        {
            _logger.LogWarning("Preview media playback failed: {Message}", userMessage);
        }

        IsMediaPlaying = false;
        StatusMessage = userMessage;
        Kind = PreviewKind.None;

        _notifications.Publish(
            "Media Preview Unavailable",
            userMessage,
            ToastSeverity.Warning,
            NotificationCategory.System,
            ex?.Message);
    }

    public void ReportWebViewFailure(string userMessage, Exception? ex = null)
    {
        if (ex is not null)
        {
            _logger.LogWarning(ex, "WebView2 PDF preview failed: {Message}", userMessage);
        }
        else
        {
            _logger.LogWarning("WebView2 PDF preview failed: {Message}", userMessage);
        }

        WebViewFallbackMessage = userMessage;
        StatusMessage = userMessage;
        OnPropertyChanged(nameof(IsPdfPreview));
        OnPropertyChanged(nameof(IsWebPreview));
        OnPropertyChanged(nameof(IsWebViewHostVisible));
        OnPropertyChanged(nameof(IsFallbackPreview));
    }

    private async Task OpenInDefaultAppAsync()
    {
        if (CurrentItem is FolderShortcutElementViewModel folder)
        {
            folder.OpenFolderCommand.Execute(null); // asks the disk in the background
            return;
        }

        string? target = HasFileOnDisk
            ? ResolvedPath
            : CurrentItem?.CanOpenLink == true
                ? CurrentItem.LinkTarget
                : null;

        if (string.IsNullOrWhiteSpace(target))
        {
            _notifications.Publish("Open Failed", "No valid file or link is available.", ToastSeverity.Warning);
            return;
        }

        if (!await _shellLauncher.OpenInDefaultAppAsync(target))
        {
            _notifications.Publish("Open Failed", "Windows could not launch the default application.", ToastSeverity.Warning, details: target);
        }
    }

    private async Task RevealInExplorerAsync()
    {
        if (CurrentItem is FolderShortcutElementViewModel folder)
        {
            folder.RevealFolderCommand.Execute(null); // asks the disk in the background
            return;
        }

        if (string.IsNullOrWhiteSpace(ResolvedPath) || !HasFileOnDisk)
        {
            _notifications.Publish("File Missing", "The file could not be found on disk.", ToastSeverity.Warning);
            return;
        }

        if (!await _shellLauncher.RevealInExplorerAsync(ResolvedPath))
        {
            _notifications.Publish("Explorer Failed", "Could not highlight the file in Windows Explorer.", ToastSeverity.Warning);
        }
    }

    private void LoadFullImageOffUiThread(string filePath)
    {
        _imageLoadCts = new CancellationTokenSource();
        CancellationToken ct = _imageLoadCts.Token;

        _ = Task.Run(async () =>
        {
            ImageSource? loaded = null;
            string? error = null;

            try
            {
                if (!File.Exists(filePath))
                {
                    error = "Image file was not found on disk.";
                }
                else
                {
                    using FileStream stream = ImageElementViewModel.OpenPicture(filePath); // given a path, a picture that cannot be read keeps its file open
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    loaded = bitmap;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Full image preview decode failed for {Path}.", filePath);
                error = "Image file appears corrupted or unsupported.";
            }

            if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                await _deliveryBus.RunOnUiAsync(() =>
                {
                    if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }

                    if (loaded is not null)
                    {
                        PreviewImage = loaded;
                    }
                    else
                    {
                        StatusMessage = error;
                        Kind = PreviewKind.None;
                    }
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignored cleanly.
            }
        }, ct);
    }

    private async Task ApplyImageEnhancementAsync(string? presetName)
    {
        if (!IsImagePreview || ResolvedPath is not { Length: > 0 } path || !await QuickDisk.FileExistsAsync(path) || path != ResolvedPath)
        {
            return;
        }

        if (!Enum.TryParse(presetName, ignoreCase: true, out ImageEnhancementPreset preset))
        {
            preset = ImageEnhancementPreset.Reset;
        }

        if (preset == ImageEnhancementPreset.Reset || _imageEnhancement is null)
        {
            ActiveEnhancement = ImageEnhancementPreset.Reset;
            LoadFullImageOffUiThread(path);
            if (_imageEnhancement is null && preset != ImageEnhancementPreset.Reset)
            {
                _notifications.Publish("Enhancement Unavailable", "Image enhancement filter service is not wired.", ToastSeverity.Info);
            }

            return;
        }

        string filePath = path;
        IsEnhancingImage = true;
        try
        {
            AiResult<byte[]> result = await Task.Run(() => _imageEnhancement.ApplyEnhancementAsync(filePath, preset)).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                await _deliveryBus.RunOnUiAsync(() =>
                {
                    _notifications.Publish("Enhancement Failed", result.Message ?? "Could not apply filter.", ToastSeverity.Warning);
                });
                return;
            }

            ImageSource? enhancedImage = await Task.Run(() =>
            {
                using var ms = new MemoryStream(result.Value!);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();
                return (ImageSource)bitmap;
            }).ConfigureAwait(false);

            await _deliveryBus.RunOnUiAsync(() =>
            {
                if (IsOpen && string.Equals(ResolvedPath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    PreviewImage = enhancedImage;
                    ActiveEnhancement = preset;
                }
            });
        }
        finally
        {
            await _deliveryBus.RunOnUiAsync(() => IsEnhancingImage = false);
        }
    }

    private void CancelPendingImageLoad()
    {
        _imageLoadCts?.Cancel();
        _imageLoadCts?.Dispose();
        _imageLoadCts = null;
    }

    private static string FormatSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            return "00:00";
        }

        TimeSpan span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? span.ToString(@"hh\:mm\:ss") : span.ToString(@"mm\:ss");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelPendingImageLoad();
    }

    /// <summary>Runs line-by-line interactive OCR bounding-box detection on the previewed image (L2.04).</summary>
    public async Task DetectOcrLinesAsync()
    {
        if (!IsImagePreview || ResolvedPath is not { Length: > 0 } path || !await QuickDisk.FileExistsAsync(path) || path != ResolvedPath)
        {
            return;
        }

        if (_spatialVision is null)
        {
            _notifications.Publish("OCR Overlay Unavailable", "Interactive line OCR service is not wired.", ToastSeverity.Info);
            return;
        }

        using IOperationHandle? op = _operations?.Begin("Interactive OCR Overlay", Title);
        AiResult<OcrLineOverlayResult> result = await Task.Run(() => _spatialVision.ExtractInteractiveOcrLinesAsync(path)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (!result.IsSuccess)
            {
                op?.Fail(result.Message ?? "OCR failed");
                _notifications.Publish("Line OCR", result.Message ?? "Could not detect text lines.", ToastSeverity.Warning);
                return;
            }

            OcrOverlayLines.Clear();
            OcrOverlayImageWidth = result.Value!.ImageWidth;
            OcrOverlayImageHeight = result.Value.ImageHeight;
            foreach (DetectedOcrLine line in result.Value.Lines)
            {
                OcrOverlayLines.Add(new OcrLineOverlayItemViewModel(line));
            }

            OnPropertyChanged(nameof(HasOcrOverlayLines));
            op?.Complete($"Found {OcrOverlayLines.Count} line(s)");
            _notifications.Publish("OCR Overlay Ready", $"Detected {OcrOverlayLines.Count} clickable text line(s).", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private void SpawnCardFromOcrLine(OcrLineOverlayItemViewModel? lineVm)
    {
        if (lineVm is null || string.IsNullOrWhiteSpace(lineVm.Text))
        {
            return;
        }

        string title = lineVm.Text.Length <= 32 ? lineVm.Text : $"{lineVm.Text[..29]}...";
        SpawnTextCardRequested?.Invoke(this, new SpawnCardFromPreviewRequest(title, lineVm.Text, lineVm.IsRightToLeft));
    }

    private void ClearOcrOverlay()
    {
        OcrOverlayLines.Clear();
        OnPropertyChanged(nameof(HasOcrOverlayLines));
    }

    /// <summary>Loads timestamped Whisper transcript segments for click-to-seek scrubbing (L2.16).</summary>
    public async Task LoadTimestampedTranscriptAsync()
    {
        if (!IsMediaPreview || ResolvedPath is not { Length: > 0 } path || !await QuickDisk.FileExistsAsync(path) || path != ResolvedPath)
        {
            return;
        }

        if (_spatialAudio is null)
        {
            _notifications.Publish("Whisper Scrubber Unavailable", "Timestamped transcription service is not wired.", ToastSeverity.Info);
            return;
        }

        using IOperationHandle? op = _operations?.Begin("Timestamped Whisper Scrubber", Title);
        AiResult<IReadOnlyList<TimestampedTranscriptSegment>> result = await Task.Run(() => _spatialAudio.TranscribeWithTimestampsAsync(path)).ConfigureAwait(false);
        IReadOnlyList<double> waveform = result.IsSuccess
            ? await Task.Run(() => AudioSpectrumBuilder.BuildSpectrum(_elementTools?.AudioCodec, path, ScrubberWaveformBarCount)).ConfigureAwait(false)
            : [];

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (!result.IsSuccess)
            {
                op?.Fail(result.Message ?? "Transcription failed");
                _notifications.Publish("Timestamped Transcript", result.Message ?? "Could not transcribe media.", ToastSeverity.Warning);
                return;
            }

            TranscriptSegments.Clear();
            foreach (TimestampedTranscriptSegment seg in result.Value!)
            {
                TranscriptSegments.Add(new TranscriptSegmentItemViewModel(seg));
            }

            ScrubberWaveformBars.Clear();
            foreach (double height in waveform)
            {
                ScrubberWaveformBars.Add(new SpectrumBarViewModel(height));
            }

            OnPropertyChanged(nameof(HasTranscriptSegments));
            SyncActivePlaybackOverlays(MediaPositionSeconds);
            op?.Complete($"{TranscriptSegments.Count} segment(s)");
        });
    }

    private void SeekToSegment(TranscriptSegmentItemViewModel? seg)
    {
        if (seg is null)
        {
            return;
        }

        MediaPositionSeconds = seg.StartSeconds;
        MediaSeekRequested?.Invoke(this, seg.StartSeconds);
    }

    /// <summary>Generates .srt or .vtt subtitles and populates live caption overlay (L2.17).</summary>
    public async Task GenerateSubtitlesAsync(string? formatArg)
    {
        if (!IsMediaPreview || ResolvedPath is not { Length: > 0 } path || !await QuickDisk.FileExistsAsync(path) || path != ResolvedPath)
        {
            return;
        }

        if (_spatialAudio is null)
        {
            _notifications.Publish("Subtitles Unavailable", "Subtitle generator service is not wired.", ToastSeverity.Info);
            return;
        }

        bool vtt = string.Equals(formatArg, "vtt", StringComparison.OrdinalIgnoreCase);

        // Transcribe once into the scrubber list first, so the same timed segments drive the live caption overlay.
        if (TranscriptSegments.Count == 0)
        {
            await LoadTimestampedTranscriptAsync().ConfigureAwait(false);
            if (TranscriptSegments.Count == 0)
            {
                return;
            }
        }

        IReadOnlyList<TimestampedTranscriptSegment> existing = TranscriptSegments.Select(t => t.Segment).ToList();

        AiResult<SubtitleExportResult> result = await Task.Run(() =>
            _spatialAudio.GenerateSubtitlesAsync(path, existing, vtt))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (!result.IsSuccess)
            {
                _notifications.Publish("Subtitles Failed", result.Message ?? "Could not generate subtitles.", ToastSeverity.Warning);
                return;
            }

            _lastSubtitlesExtension = result.Value!.SuggestedExtension;
            LastSubtitlesContent = result.Value.Content;
            _notifications.Publish("Subtitles Ready", $"Generated {result.Value.Format} ({result.Value.SuggestedExtension}) subtitles.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private async Task ExportSubtitlesAsync()
    {
        if (string.IsNullOrWhiteSpace(LastSubtitlesContent))
        {
            return;
        }

        string safeTitle = string.IsNullOrWhiteSpace(Title) ? "captions" : Title;
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            safeTitle = safeTitle.Replace(c, '_');
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Subtitles",
            Filter = _lastSubtitlesExtension == ".vtt"
                ? "WebVTT Subtitles (*.vtt)|*.vtt|SubRip Subtitles (*.srt)|*.srt"
                : "SubRip Subtitles (*.srt)|*.srt|WebVTT Subtitles (*.vtt)|*.vtt",
            FileName = $"{safeTitle}{_lastSubtitlesExtension}"
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            await File.WriteAllTextAsync(dialog.FileName, LastSubtitlesContent);
            _notifications.Publish("Subtitles Saved", $"Exported {Path.GetFileName(dialog.FileName)}.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    /// <summary>Runs forced audio-to-script word alignment for live word highlighting (L2.19).</summary>
    public async Task AlignScriptAsync()
    {
        if (!IsMediaPreview || ResolvedPath is not { Length: > 0 } path || !await QuickDisk.FileExistsAsync(path) || path != ResolvedPath)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(AlignmentScriptInput))
        {
            _notifications.Publish("Script Required", "Paste or enter the spoken script text to align words.", ToastSeverity.Info);
            return;
        }

        if (_spatialAudio is null)
        {
            _notifications.Publish("Alignment Unavailable", "Speech alignment service is not wired.", ToastSeverity.Info);
            return;
        }

        string script = AlignmentScriptInput.Trim();
        AiResult<IReadOnlyList<AlignedScriptWord>> result = await Task.Run(() =>
            _spatialAudio.AlignAudioToScriptAsync(path, script))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (!result.IsSuccess)
            {
                _notifications.Publish("Alignment Failed", result.Message ?? "Could not align script.", ToastSeverity.Warning);
                return;
            }

            AlignedWords.Clear();
            foreach (AlignedScriptWord word in result.Value!)
            {
                AlignedWords.Add(new AlignedWordViewModel(word));
            }

            OnPropertyChanged(nameof(HasAlignedWords));
            SyncActivePlaybackOverlays(MediaPositionSeconds);
            _notifications.Publish("Script Aligned", $"Aligned {AlignedWords.Count} word(s) to audio.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private void SyncActivePlaybackOverlays(double positionSeconds)
    {
        string? subtitle = null;
        foreach (TranscriptSegmentItemViewModel seg in TranscriptSegments)
        {
            bool active = positionSeconds >= seg.StartSeconds && positionSeconds <= Math.Max(seg.StartSeconds + 0.1, seg.EndSeconds);
            seg.IsActive = active;
            if (active && subtitle is null)
            {
                subtitle = seg.Text;
            }
        }

        ActiveSubtitleText = subtitle ?? string.Empty;

        double duration = MediaDurationSeconds > 0
            ? MediaDurationSeconds
            : TranscriptSegments.Count > 0 ? TranscriptSegments[^1].EndSeconds : 0;
        for (int i = 0; i < ScrubberWaveformBars.Count; i++)
        {
            ScrubberWaveformBars[i].IsActive = duration > 0 && positionSeconds >= duration * i / ScrubberWaveformBars.Count;
        }

        foreach (AlignedWordViewModel word in AlignedWords)
        {
            word.IsActive = positionSeconds >= word.StartSeconds && positionSeconds <= Math.Max(word.StartSeconds + 0.08, word.EndSeconds);
        }
    }

    private void ClearMediaOverlays()
    {
        ResetAudioTools();
        TranscriptSegments.Clear();
        AlignedWords.Clear();
        ScrubberWaveformBars.Clear();
        ActiveSubtitleText = string.Empty;
        LastSubtitlesContent = string.Empty;
        OnPropertyChanged(nameof(HasTranscriptSegments));
        OnPropertyChanged(nameof(HasAlignedWords));
    }
}
