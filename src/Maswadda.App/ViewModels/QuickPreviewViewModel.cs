using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// ViewModel for the slide-over Quick Preview drawer supporting Text, Image, Audio, Video, and PDF
/// with crash-safe fallbacks to the default OS application.
/// </summary>
public sealed class QuickPreviewViewModel : ObservableObject, IDisposable
{
    private readonly QuickPreviewResolver _resolver;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<QuickPreviewViewModel> _logger;
    private readonly IImageEnhancementPort? _imageEnhancement;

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
    private CancellationTokenSource? _imageLoadCts;
    private int _disposed;

    public QuickPreviewViewModel(
        QuickPreviewResolver resolver,
        IShellLauncherPort shellLauncher,
        ISettingsService settings,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<QuickPreviewViewModel> logger,
        IImageEnhancementPort? imageEnhancement = null)
    {
        _resolver = resolver;
        _shellLauncher = shellLauncher;
        _settings = settings;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _logger = logger;
        _imageEnhancement = imageEnhancement;

        CloseCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Preview", ex));
        ToggleExpandCommand = new RelayCommand(() => IsExpandedFullSize = !IsExpandedFullSize, onError: ex => _notifications.ReportCrash("Toggle Full Preview", ex));
        OpenInDefaultAppCommand = new RelayCommand(OpenInDefaultApp, () => CanOpenExternally, ex => _notifications.ReportCrash("Open Default App", ex));
        RevealInExplorerCommand = new RelayCommand(RevealInExplorer, () => HasFileOnDisk, ex => _notifications.ReportCrash("Reveal in Explorer", ex));
        ZoomImageInCommand = new RelayCommand(() => ImageZoom = Math.Min(4.0, Math.Round(ImageZoom + 0.25, 2)), () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        ZoomImageOutCommand = new RelayCommand(() => ImageZoom = Math.Max(0.25, Math.Round(ImageZoom - 0.25, 2)), () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        ResetImageZoomCommand = new RelayCommand(() => ImageZoom = 1.0, () => IsImagePreview, ex => _notifications.ReportCrash("Image Zoom", ex));
        EnhanceImageCommand = new AsyncRelayCommand<string>(ApplyImageEnhancementAsync, _ => IsImagePreview && HasFileOnDisk && !IsEnhancingImage, ex => _notifications.ReportCrash("Image Enhancement", ex));
    }

    public event EventHandler? PreviewTargetChanged;

    public ICommand CloseCommand { get; }
    public ICommand ToggleExpandCommand { get; }
    public ICommand OpenInDefaultAppCommand { get; }
    public ICommand RevealInExplorerCommand { get; }
    public ICommand ZoomImageInCommand { get; }
    public ICommand ZoomImageOutCommand { get; }
    public ICommand ResetImageZoomCommand { get; }
    public ICommand EnhanceImageCommand { get; }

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
        set => SetProperty(ref _browserUrl, value);
    }

    public CanvasItemViewModel? CurrentItem
    {
        get => _currentItem;
        private set
        {
            if (SetProperty(ref _currentItem, value))
            {
                NotifyPreviewKindFlags();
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
            }
        }
    }

    private void NotifyPreviewKindFlags()
    {
        OnPropertyChanged(nameof(IsTextPreview));
        OnPropertyChanged(nameof(IsCodePreview));
        OnPropertyChanged(nameof(IsBulletPreview));
        OnPropertyChanged(nameof(IsTaskListPreview));
        OnPropertyChanged(nameof(IsTreePreview));
        OnPropertyChanged(nameof(IsPlainTextPreview));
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
                ((RelayCommand)OpenInDefaultAppCommand).NotifyCanExecuteChanged();
                ((RelayCommand)RevealInExplorerCommand).NotifyCanExecuteChanged();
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
            }
        }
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
    public bool IsCodePreview => Kind == PreviewKind.Text && CurrentItem?.IsCodeCard == true;
    public bool IsBulletPreview => Kind == PreviewKind.Text && CurrentItem?.IsBulletListCard == true;
    public bool IsTaskListPreview => Kind == PreviewKind.Text && CurrentItem?.IsTaskListCard == true;
    public bool IsTreePreview => Kind == PreviewKind.Text && CurrentItem?.IsTreeViewCard == true;
    public bool IsPlainTextPreview => Kind == PreviewKind.Text && !IsCodePreview && !IsBulletPreview && !IsTaskListPreview && !IsTreePreview;
    public bool IsImagePreview => Kind == PreviewKind.Image;
    public bool IsAudioPreview => Kind == PreviewKind.Audio;
    public bool IsVideoPreview => Kind == PreviewKind.Video;
    public bool IsMediaPreview => Kind is PreviewKind.Audio or PreviewKind.Video;
    public bool IsPdfPreview => Kind == PreviewKind.Pdf && !HasWebViewFallback;
    public bool IsWebPreview => Kind == PreviewKind.Web && !HasWebViewFallback;
    public bool IsWebViewHostVisible => (Kind == PreviewKind.Pdf || Kind == PreviewKind.Web) && !HasWebViewFallback;
    public bool IsFallbackPreview => Kind == PreviewKind.None || HasWebViewFallback;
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

            try
            {
                return File.Exists(ResolvedPath);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool CanOpenExternally =>
        HasFileOnDisk || (CurrentItem?.CanOpenLink ?? false);

    public bool ShouldAutoPlayMedia => _settings.Current.AutoPlayMediaInPreview;

    public void Open(CanvasItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);

        try
        {
            item.StopAudio();
            CancelPendingImageLoad();

            PreviewDescriptor descriptor = _resolver.Resolve(item.Model);

            CurrentItem = item;
            Title = descriptor.Title;
            TextContent = descriptor.TextContent;
            BrowserUrl = descriptor.Kind == PreviewKind.Web ? (descriptor.TextContent ?? string.Empty) : string.Empty;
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
        IsOpen = false;
        IsMediaPlaying = false;
        PreviewImage = null;
        WebViewFallbackMessage = null;
        StatusMessage = null;
        CurrentItem = null;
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

    private void OpenInDefaultApp()
    {
        string? target = HasFileOnDisk
            ? ResolvedPath
            : CurrentItem?.CanOpenLink == true
                ? CurrentItem.TextContent
                : null;

        if (string.IsNullOrWhiteSpace(target))
        {
            _notifications.Publish("Open Failed", "No valid file or link is available.", ToastSeverity.Warning);
            return;
        }

        if (!_shellLauncher.OpenInDefaultApp(target))
        {
            _notifications.Publish("Open Failed", "Windows could not launch the default application.", ToastSeverity.Warning, details: target);
        }
    }

    private void RevealInExplorer()
    {
        if (string.IsNullOrWhiteSpace(ResolvedPath) || !HasFileOnDisk)
        {
            _notifications.Publish("File Missing", "The file could not be found on disk.", ToastSeverity.Warning);
            return;
        }

        if (!_shellLauncher.RevealInExplorer(ResolvedPath))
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
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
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
        if (!IsImagePreview || string.IsNullOrWhiteSpace(ResolvedPath) || !File.Exists(ResolvedPath))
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
            LoadFullImageOffUiThread(ResolvedPath);
            if (_imageEnhancement is null && preset != ImageEnhancementPreset.Reset)
            {
                _notifications.Publish("Enhancement Unavailable", "Image enhancement filter service is not wired.", ToastSeverity.Info);
            }

            return;
        }

        string filePath = ResolvedPath;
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
}
