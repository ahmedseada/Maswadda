using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// ViewModel wrapping a <see cref="CanvasItem"/> with live spatial bounds, off-UI-thread thumbnail loading,
/// RTL/LTR switching, contextual capabilities, and crash-safe inline audio playback.
/// </summary>
public sealed class CanvasItemViewModel : ObservableObject, IDisposable
{
    private const int ThumbnailDecodeWidth = 480;

    private readonly IVaultStorageService _vault;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger _logger;

    private CanvasItem _model;
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    private int _zIndex;
    private string _title;
    private string? _textContent;
    private string? _accentColor;
    private bool _isSelected;
    private bool _isEditing;
    private FlowDirection _direction;
    private ImageSource? _thumbnailSource;
    private string? _imageLoadError;
    private bool _isThumbnailLoading;
    private bool _isPlayingAudio;
    private MediaPlayer? _audioPlayer;
    private CancellationTokenSource? _thumbnailCts;
    private int _disposed;

    public CanvasItemViewModel(
        CanvasItem model,
        IVaultStorageService vault,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger logger)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _deliveryBus = deliveryBus ?? throw new ArgumentNullException(nameof(deliveryBus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _x = model.Bounds.X;
        _y = model.Bounds.Y;
        _width = model.Bounds.Width;
        _height = model.Bounds.Height;
        _zIndex = model.ZIndex;
        _title = model.Title;
        _textContent = model.TextContent;
        _accentColor = model.AccentColor;
        _direction = DetectPreferredFlowDirection(model.Title, model.TextContent);

        ToggleDirectionCommand = new RelayCommand(ToggleDirection, onError: ex => _notifications.ReportCrash("Toggle Direction", ex));
        TogglePlayAudioCommand = new RelayCommand(TogglePlayAudio, () => CanPlayAudio, ex => _notifications.ReportCrash("Audio Playback", ex));

        if (model.ItemType == CanvasItemType.Image)
        {
            StartAsyncThumbnailDecode();
        }
    }

    public CanvasItem Model => _model;
    public Guid Id => _model.Id;
    public Guid BoardId => _model.BoardId;
    public CanvasItemType ItemType => _model.ItemType;
    public StorageMode StorageMode => _model.StorageMode;
    public bool IsMinimal => _model.IsMinimal;
    public bool ShowStandardHeader => !_model.IsMinimal;
    public bool IsExternalLinked => _model.StorageMode == StorageMode.ExternalLinked;
    public bool IsVaultManaged => _model.StorageMode == StorageMode.VaultManaged;
    public string? OriginalFileName => _model.OriginalFileName;
    public string? MimeType => _model.MimeType;

    public ICommand ToggleDirectionCommand { get; }
    public ICommand TogglePlayAudioCommand { get; }

    public double X
    {
        get => _x;
        private set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        private set => SetProperty(ref _y, value);
    }

    public double Width
    {
        get => _width;
        private set => SetProperty(ref _width, value);
    }

    public double Height
    {
        get => _height;
        private set => SetProperty(ref _height, value);
    }

    public int ZIndex
    {
        get => _zIndex;
        set => SetProperty(ref _zIndex, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string? TextContent
    {
        get => _textContent;
        set => SetProperty(ref _textContent, value);
    }

    public string? AccentColor
    {
        get => _accentColor;
        set => SetProperty(ref _accentColor, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        set => SetProperty(ref _isEditing, value);
    }

    public FlowDirection Direction
    {
        get => _direction;
        set
        {
            if (SetProperty(ref _direction, value))
            {
                OnPropertyChanged(nameof(IsRtl));
                OnPropertyChanged(nameof(DirectionBadge));
            }
        }
    }

    public bool IsRtl => Direction == FlowDirection.RightToLeft;
    public string DirectionBadge => IsRtl ? "RTL" : "LTR";

    public ImageSource? ThumbnailSource
    {
        get => _thumbnailSource;
        private set => SetProperty(ref _thumbnailSource, value);
    }

    public string? ImageLoadError
    {
        get => _imageLoadError;
        private set => SetProperty(ref _imageLoadError, value);
    }

    public bool IsThumbnailLoading
    {
        get => _isThumbnailLoading;
        private set => SetProperty(ref _isThumbnailLoading, value);
    }

    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        private set => SetProperty(ref _isPlayingAudio, value);
    }

    public string? ResolvedFilePath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_model.FilePath))
            {
                return null;
            }

            try
            {
                return _vault.ResolveAbsolutePath(_model.FilePath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to resolve file path for item {ItemId}.", Id);
                return null;
            }
        }
    }

    public bool HasFileOnDisk
    {
        get
        {
            string? path = ResolvedFilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }
    }

    public string FormattedSize
    {
        get
        {
            long? bytes = _model.FileSizeBytes;
            if (bytes is null or <= 0)
            {
                return string.Empty;
            }

            return bytes.Value switch
            {
                < 1024 => $"{bytes.Value} B",
                < 1024 * 1024 => $"{bytes.Value / 1024.0:0.#} KB",
                < 1024L * 1024 * 1024 => $"{bytes.Value / (1024.0 * 1024.0):0.#} MB",
                _ => $"{bytes.Value / (1024.0 * 1024.0 * 1024.0):0.##} GB"
            };
        }
    }

    public string FormattedDuration
    {
        get
        {
            if (_model.DurationMs is null or <= 0)
            {
                return string.Empty;
            }

            TimeSpan span = TimeSpan.FromMilliseconds(_model.DurationMs.Value);
            return span.TotalHours >= 1
                ? span.ToString(@"hh\:mm\:ss")
                : span.ToString(@"mm\:ss");
        }
    }

    public string TypeBadge => ItemType switch
    {
        CanvasItemType.Text => "NOTE",
        CanvasItemType.Image => "IMAGE",
        CanvasItemType.Audio => "AUDIO",
        CanvasItemType.Video => "VIDEO",
        CanvasItemType.Pdf => "PDF",
        CanvasItemType.Link => "LINK",
        _ => "FILE"
    };

    // Contextual capability flags
    public bool IsTextCard => ItemType == CanvasItemType.Text;
    public bool IsImageCard => ItemType == CanvasItemType.Image;
    public bool IsAudioCard => ItemType == CanvasItemType.Audio;
    public bool IsVideoCard => ItemType == CanvasItemType.Video;
    public bool IsPdfCard => ItemType == CanvasItemType.Pdf;
    public bool IsFileCard => ItemType == CanvasItemType.File;
    public bool IsLinkCard => ItemType == CanvasItemType.Link;
    public bool IsOcrCapableCard => ItemType is CanvasItemType.Image or CanvasItemType.Pdf;

    public bool CanEditText => ItemType == CanvasItemType.Text;
    public bool CanEditCaption => ItemType != CanvasItemType.Text && ItemType != CanvasItemType.Link;
    public bool CanPreviewInApp => ItemType is CanvasItemType.Text or CanvasItemType.Image or CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf or CanvasItemType.Link;
    public bool CanPlayAudio => ItemType == CanvasItemType.Audio && HasFileOnDisk;
    public bool CanOpenLink => ItemType == CanvasItemType.Link && !string.IsNullOrWhiteSpace(TextContent);
    public bool CanEmbedToVault => IsExternalLinked && HasFileOnDisk;
    public bool CanTranscribeWithIdrak => IsAudioCard && HasFileOnDisk;
    public bool CanOcrWithIdrak => IsOcrCapableCard && HasFileOnDisk;
    public string IdrakTooltip => "Run Idrak AI (configure in Settings)";

    /// <summary>Updates in-memory spatial coordinates immediately during smooth canvas drags.</summary>
    public void UpdatePositionFromDrag(double x, double y, DateTimeOffset now)
    {
        _model.MoveTo(x, y, now);
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
    }

    /// <summary>Updates in-memory card dimensions immediately during corner thumb resize.</summary>
    public void UpdateSizeFromResize(double width, double height, DateTimeOffset now)
    {
        _model.Resize(width, height, now);
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
    }

    /// <summary>Synchronizes all observable properties from an updated domain entity.</summary>
    public void RefreshFromModel(CanvasItem updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        _model = updated;

        X = updated.Bounds.X;
        Y = updated.Bounds.Y;
        Width = updated.Bounds.Width;
        Height = updated.Bounds.Height;
        ZIndex = updated.ZIndex;
        Title = updated.Title;
        TextContent = updated.TextContent;
        AccentColor = updated.AccentColor;

        OnPropertyChanged(nameof(StorageMode));
        OnPropertyChanged(nameof(IsExternalLinked));
        OnPropertyChanged(nameof(IsVaultManaged));
        OnPropertyChanged(nameof(ResolvedFilePath));
        OnPropertyChanged(nameof(HasFileOnDisk));
        OnPropertyChanged(nameof(FormattedSize));
        OnPropertyChanged(nameof(FormattedDuration));
        OnPropertyChanged(nameof(CanPlayAudio));
        OnPropertyChanged(nameof(CanEmbedToVault));
        ((RelayCommand)TogglePlayAudioCommand).NotifyCanExecuteChanged();

        if (ItemType == CanvasItemType.Image && ThumbnailSource is null && ImageLoadError is null)
        {
            StartAsyncThumbnailDecode();
        }
    }

    public void RefreshFromModel()
    {
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
        ZIndex = _model.ZIndex;
        Title = _model.Title;
        TextContent = _model.TextContent;
        AccentColor = _model.AccentColor;
        OnPropertyChanged(nameof(IsMinimal));
        OnPropertyChanged(nameof(ShowStandardHeader));
        OnPropertyChanged(nameof(IsExternalLinked));
        OnPropertyChanged(nameof(CanEmbedToVault));
        OnPropertyChanged(nameof(HasFileOnDisk));
    }

    public void ToggleDirection() =>
        Direction = Direction == FlowDirection.RightToLeft
            ? FlowDirection.LeftToRight
            : FlowDirection.RightToLeft;

    public void StopAudio()
    {
        try
        {
            if (_audioPlayer is not null)
            {
                _audioPlayer.Stop();
                _audioPlayer.Close();
                _audioPlayer.MediaFailed -= OnAudioMediaFailed;
                _audioPlayer.MediaEnded -= OnAudioMediaEnded;
                _audioPlayer = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignored error stopping inline audio player for {ItemId}.", Id);
        }
        finally
        {
            IsPlayingAudio = false;
        }
    }

    private void TogglePlayAudio()
    {
        if (IsPlayingAudio)
        {
            StopAudio();
            return;
        }

        string? path = ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _notifications.Publish(
                "Audio Missing",
                "The audio file could not be found on disk.",
                ToastSeverity.Warning,
                NotificationCategory.System,
                path);
            return;
        }

        try
        {
            StopAudio();
            var player = new MediaPlayer();
            player.MediaFailed += OnAudioMediaFailed;
            player.MediaEnded += OnAudioMediaEnded;
            player.Open(new Uri(path, UriKind.Absolute));
            player.Play();
            _audioPlayer = player;
            IsPlayingAudio = true;
        }
        catch (Exception ex)
        {
            StopAudio();
            _logger.LogWarning(ex, "Inline audio playback failed for {Path}.", path);
            _notifications.Publish(
                "Audio Playback Unavailable",
                "Unable to play this audio file inline. Try opening it in your default app.",
                ToastSeverity.Warning,
                NotificationCategory.System,
                ex.Message);
        }
    }

    private void OnAudioMediaFailed(object? sender, ExceptionEventArgs e)
    {
        _logger.LogWarning(e.ErrorException, "MediaPlayer failed for item {ItemId}.", Id);
        StopAudio();
        _notifications.Publish(
            "Audio Playback Failed",
            e.ErrorException?.Message ?? "The media file could not be decoded.",
            ToastSeverity.Warning,
            NotificationCategory.System);
    }

    private void OnAudioMediaEnded(object? sender, EventArgs e) => StopAudio();

    private void StartAsyncThumbnailDecode()
    {
        string? path = ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            ImageLoadError = "No image path attached.";
            return;
        }

        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = new CancellationTokenSource();
        CancellationToken ct = _thumbnailCts.Token;

        IsThumbnailLoading = true;
        ImageLoadError = null;

        _ = Task.Run(async () =>
        {
            ImageSource? decoded = null;
            string? error = null;

            try
            {
                if (!File.Exists(path))
                {
                    error = "Image file not found on disk.";
                }
                else
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bitmap.DecodePixelWidth = ThumbnailDecodeWidth;
                    bitmap.UriSource = new Uri(path, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    decoded = bitmap;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to decode thumbnail off-UI-thread for {Path}.", path);
                error = "Could not decode image preview.";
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

                    IsThumbnailLoading = false;
                    ThumbnailSource = decoded;
                    ImageLoadError = error;
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignored when disposed or cancelled.
            }
        }, ct);
    }

    private static FlowDirection DetectPreferredFlowDirection(string? title, string? content)
    {
        if (ContainsArabicCharacters(content) || ContainsArabicCharacters(title))
        {
            return FlowDirection.RightToLeft;
        }

        return FlowDirection.LeftToRight;
    }

    private static bool ContainsArabicCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (char ch in text)
        {
            if (ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF')
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
        StopAudio();
    }
}
