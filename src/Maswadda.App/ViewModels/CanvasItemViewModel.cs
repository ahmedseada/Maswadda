using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Maswadda.App.Services;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>Single bar in an audio card's waveform spectrum visualization.</summary>
public sealed class SpectrumBarViewModel : ObservableObject
{
    private bool _isActive;

    public SpectrumBarViewModel(double height)
    {
        Height = height;
    }

    public double Height { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

/// <summary>
/// ViewModel wrapping a <see cref="CanvasItem"/> with live spatial bounds, off-UI-thread image/video poster loading,
/// PCM audio spectrum visualization, RTL/LTR, alignment, typography &amp; color customization, inline title renaming, and inline audio playback.
/// </summary>
public sealed class CanvasItemViewModel : ObservableObject, IDisposable
{
    private const int ThumbnailDecodeWidth = 480;
    private static readonly FontFamily DefaultAppFontFamily = new("Segoe UI Variable, Segoe UI, Tahoma, Arial");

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
    private bool _isRenamingTitle;
    private FlowDirection _direction;
    private System.Windows.TextAlignment _textAlign;
    private string? _fontFamilyName;
    private double? _fontSize;
    private bool _isBold;
    private bool _isItalic;
    private string? _textColor;
    private string? _backgroundColor;
    private string? _borderColor;
    private bool _isCollapsed;
    private bool _isTask;
    private bool _isTaskDone;
    private string? _codeLanguage;
    private bool? _showCodeLineNumbersOverride;
    private bool _boardShowCodeLineNumbers = true;
    private string? _bulletMarkerStyle;
    private bool _syncingStructured;
    private ImageSource? _thumbnailSource;
    private string? _imageLoadError;
    private bool _isThumbnailLoading;
    private bool _isPlayingAudio;
    private MediaPlayer? _audioPlayer;
    private DispatcherTimer? _audioProgressTimer;
    private CancellationTokenSource? _thumbnailCts;
    private CancellationTokenSource? _spectrumCts;
    private string? _syntaxStatusText;
    private bool _isSyntaxValid = true;
    private string? _syntaxSuggestedUsingsText;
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
        _direction = DetectPreferredFlowDirection(model.ItemType, model.Title, model.TextContent);
        SyncTypographyFromModel(model);
        RebuildStructuredRowsFromText();

        ToggleDirectionCommand = new RelayCommand(ToggleDirection, onError: ex => _notifications.ReportCrash("Toggle Direction", ex));
        TogglePlayAudioCommand = new RelayCommand(TogglePlayAudio, () => CanPlayAudio, ex => _notifications.ReportCrash("Audio Playback", ex));

        if (model.ItemType is CanvasItemType.Image or CanvasItemType.Video or CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut)
        {
            StartAsyncThumbnailDecode();
        }

        if (model.ItemType == CanvasItemType.Audio)
        {
            SeedPlaceholderSpectrum();
            StartAsyncSpectrumLoad();
        }
    }

    public ObservableCollection<SpectrumBarViewModel> SpectrumBars { get; } = [];
    public ObservableCollection<StructuredListRowViewModel> BulletRows { get; } = [];
    public ObservableCollection<StructuredListRowViewModel> TaskListRows { get; } = [];
    public ObservableCollection<TreeNodeRowViewModel> TreeRows { get; } = [];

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
        private set
        {
            if (SetProperty(ref _height, value))
            {
                OnPropertyChanged(nameof(EffectiveHeight));
            }
        }
    }

    public double EffectiveHeight => IsCollapsed ? (ShowStandardHeader ? 38.0 : 34.0) : Height;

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
        set
        {
            if (SetProperty(ref _textContent, value))
            {
                OnPropertyChanged(nameof(CodeLineNumbersText));
                if (!_syncingStructured)
                {
                    RebuildStructuredRowsFromText();
                }

                // Auto-fix direction when code/Latin functions replace Arabic placeholder cleanly
                if (IsCodeCard || (!IsRtl && ContainsCodeSyntax(value)))
                {
                    Direction = FlowDirection.LeftToRight;
                }

                if (IsCodeCard && HasSyntaxDiagnostics)
                {
                    ClearSyntaxDiagnostics();
                }
            }
        }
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

    public bool IsRenamingTitle
    {
        get => _isRenamingTitle;
        set => SetProperty(ref _isRenamingTitle, value);
    }

    public System.Windows.TextAlignment TextAlign
    {
        get => _textAlign;
        set
        {
            if (SetProperty(ref _textAlign, value))
            {
                OnPropertyChanged(nameof(IsAlignLeft));
                OnPropertyChanged(nameof(IsAlignCenter));
                OnPropertyChanged(nameof(IsAlignRight));
                OnPropertyChanged(nameof(IsAlignJustify));
            }
        }
    }

    public bool IsAlignLeft => TextAlign == System.Windows.TextAlignment.Left;
    public bool IsAlignCenter => TextAlign == System.Windows.TextAlignment.Center;
    public bool IsAlignRight => TextAlign == System.Windows.TextAlignment.Right;
    public bool IsAlignJustify => TextAlign == System.Windows.TextAlignment.Justify;

    public string? FontFamilyName
    {
        get => _fontFamilyName;
        set
        {
            if (SetProperty(ref _fontFamilyName, value))
            {
                OnPropertyChanged(nameof(EffectiveFontFamily));
                OnPropertyChanged(nameof(FontFamilyLabel));
            }
        }
    }

    public FontFamily EffectiveFontFamily
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_fontFamilyName))
            {
                return DefaultAppFontFamily;
            }

            try
            {
                return new FontFamily(_fontFamilyName);
            }
            catch
            {
                return DefaultAppFontFamily;
            }
        }
    }

    public string FontFamilyLabel => string.IsNullOrWhiteSpace(_fontFamilyName) ? "Default Font" : _fontFamilyName;

    public double? FontSize
    {
        get => _fontSize;
        set
        {
            if (SetProperty(ref _fontSize, value))
            {
                OnPropertyChanged(nameof(BodyFontSize));
                OnPropertyChanged(nameof(CaptionFontSize));
                OnPropertyChanged(nameof(FontSizeLabel));
            }
        }
    }

    public double BodyFontSize => _fontSize ?? 13.0;
    public double CaptionFontSize => _fontSize.HasValue ? Math.Max(10.0, _fontSize.Value - 1.5) : 11.5;
    public string FontSizeLabel => _fontSize.HasValue ? $"{Math.Round(_fontSize.Value):0} pt" : "Auto";

    public bool IsBold
    {
        get => _isBold;
        set
        {
            if (SetProperty(ref _isBold, value))
            {
                OnPropertyChanged(nameof(EffectiveFontWeight));
            }
        }
    }

    public FontWeight EffectiveFontWeight => _isBold ? FontWeights.Bold : FontWeights.Normal;

    public bool IsItalic
    {
        get => _isItalic;
        set
        {
            if (SetProperty(ref _isItalic, value))
            {
                OnPropertyChanged(nameof(EffectiveFontStyle));
            }
        }
    }

    public FontStyle EffectiveFontStyle => _isItalic ? FontStyles.Italic : FontStyles.Normal;

    public string? TextColor
    {
        get => _textColor;
        set
        {
            if (SetProperty(ref _textColor, value))
            {
                OnPropertyChanged(nameof(HasCustomTextColor));
            }
        }
    }

    public bool HasCustomTextColor => !string.IsNullOrWhiteSpace(_textColor);

    public string? BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            if (SetProperty(ref _backgroundColor, value))
            {
                OnPropertyChanged(nameof(HasCustomBackground));
            }
        }
    }

    public bool HasCustomBackground => !string.IsNullOrWhiteSpace(_backgroundColor);

    public string? BorderColor
    {
        get => _borderColor;
        set
        {
            if (SetProperty(ref _borderColor, value))
            {
                OnPropertyChanged(nameof(HasCustomBorderColor));
            }
        }
    }

    public bool HasCustomBorderColor => !string.IsNullOrWhiteSpace(_borderColor);

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetProperty(ref _isCollapsed, value))
            {
                OnPropertyChanged(nameof(EffectiveHeight));
                OnPropertyChanged(nameof(IsBodyExpanded));
                OnPropertyChanged(nameof(FoldChevron));
            }
        }
    }

    public bool IsBodyExpanded => !IsCollapsed;
    public string FoldChevron => IsCollapsed ? "▸" : "▾";

    public bool IsTask
    {
        get => _isTask;
        set => SetProperty(ref _isTask, value);
    }

    public bool IsTaskDone
    {
        get => _isTaskDone;
        set => SetProperty(ref _isTaskDone, value);
    }

    public string? CodeLanguage
    {
        get => _codeLanguage;
        set
        {
            if (SetProperty(ref _codeLanguage, value))
            {
                OnPropertyChanged(nameof(EffectiveCodeLanguage));
            }
        }
    }

    public string EffectiveCodeLanguage => string.IsNullOrWhiteSpace(_codeLanguage) ? "csharp" : _codeLanguage;

    public bool? ShowCodeLineNumbersOverride
    {
        get => _showCodeLineNumbersOverride;
        set
        {
            if (SetProperty(ref _showCodeLineNumbersOverride, value))
            {
                OnPropertyChanged(nameof(EffectiveShowCodeLineNumbers));
                OnPropertyChanged(nameof(CodeLineNumbersOverrideLabel));
            }
        }
    }

    public bool BoardShowCodeLineNumbers
    {
        get => _boardShowCodeLineNumbers;
        set
        {
            if (SetProperty(ref _boardShowCodeLineNumbers, value))
            {
                OnPropertyChanged(nameof(EffectiveShowCodeLineNumbers));
            }
        }
    }

    public bool EffectiveShowCodeLineNumbers => ShowCodeLineNumbersOverride ?? BoardShowCodeLineNumbers;

    public string CodeLineNumbersOverrideLabel => ShowCodeLineNumbersOverride switch
    {
        true => "Line #: On (Card)",
        false => "Line #: Off (Card)",
        _ => "Line #: Inherit Pad"
    };

    public string CodeLineNumbersText
    {
        get
        {
            string raw = TextContent ?? string.Empty;
            int lineCount = Math.Max(1, raw.Split('\n').Length);
            return string.Join('\n', Enumerable.Range(1, lineCount));
        }
    }

    public string BulletMarkerStyle
    {
        get => string.IsNullOrWhiteSpace(_bulletMarkerStyle) ? "Disc" : _bulletMarkerStyle;
        set
        {
            if (SetProperty(ref _bulletMarkerStyle, value))
            {
                OnPropertyChanged(nameof(BulletMarkerLabel));
                foreach (StructuredListRowViewModel row in BulletRows)
                {
                    row.MarkerStyle = value;
                }
            }
        }
    }

    public string BulletMarkerLabel => BulletMarkerStyle switch
    {
        "Circle" => "◦ Circle",
        "Square" => "▪ Square",
        "Dash" => "— Dash",
        "Arrow" => "▸ Arrow",
        "Numbered" => "1. Numbered",
        "Check" => "✓ Check",
        _ => "• Disc"
    };

    public string TaskListSummary
    {
        get
        {
            int total = TaskListRows.Count;
            int done = TaskListRows.Count(r => r.IsChecked);
            return total == 0 ? "0 tasks" : $"{done}/{total} done";
        }
    }

    public bool HasVideoPoster => IsVideoCard && ThumbnailSource is not null;
    public bool IsVideoWithoutPoster => IsVideoCard && ThumbnailSource is null;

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
        private set
        {
            if (SetProperty(ref _thumbnailSource, value))
            {
                OnPropertyChanged(nameof(HasVideoPoster));
                OnPropertyChanged(nameof(IsVideoWithoutPoster));
            }
        }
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
        CanvasItemType.Code => "CODE",
        CanvasItemType.BulletList => "LIST",
        CanvasItemType.TreeView => "TREE",
        CanvasItemType.TaskList => "TASKS",
        CanvasItemType.FolderShortcut => "FOLDER",
        CanvasItemType.AppShortcut => "APP",
        CanvasItemType.BoardPortal => "PAD",
        CanvasItemType.Markdown => "MD",
        CanvasItemType.SectionHeader => "SECTION",
        CanvasItemType.Callout => "CALLOUT",
        CanvasItemType.EmbedBrowser => "BROWSER",
        CanvasItemType.Gif => "GIF",
        CanvasItemType.Sticker => "STICKER",
        CanvasItemType.VideoSticker => "VIDEO",
        _ => "FILE"
    };

    // Contextual capability flags
    public bool IsTextCard => ItemType is CanvasItemType.Text or CanvasItemType.Markdown or CanvasItemType.SectionHeader or CanvasItemType.Callout;
    public bool IsPlainTextNoteCard => ItemType == CanvasItemType.Text;
    public bool IsCodeCard => ItemType == CanvasItemType.Code;
    public bool IsBulletListCard => ItemType == CanvasItemType.BulletList;
    public bool IsTreeViewCard => ItemType == CanvasItemType.TreeView;
    public bool IsTaskListCard => ItemType == CanvasItemType.TaskList;
    public bool IsFolderShortcutCard => ItemType == CanvasItemType.FolderShortcut;
    public bool IsAppShortcutCard => ItemType == CanvasItemType.AppShortcut;
    public bool IsBoardPortalCard => ItemType == CanvasItemType.BoardPortal;
    public bool IsMarkdownCard => ItemType == CanvasItemType.Markdown;
    public bool IsSectionHeaderCard => ItemType == CanvasItemType.SectionHeader;
    public bool IsCalloutCard => ItemType == CanvasItemType.Callout;
    public bool IsEmbedBrowserCard => ItemType == CanvasItemType.EmbedBrowser;
    public bool IsImageCard => ItemType == CanvasItemType.Image;
    public bool IsAudioCard => ItemType == CanvasItemType.Audio;
    public bool IsVideoCard => ItemType == CanvasItemType.Video;
    public bool IsPdfCard => ItemType == CanvasItemType.Pdf;
    public bool IsFileCard => ItemType == CanvasItemType.File;
    public bool IsLinkCard => ItemType == CanvasItemType.Link;
    public bool IsOcrCapableCard => ItemType is CanvasItemType.Image or CanvasItemType.Pdf;
    public bool IsAnyTextOrCodeCard => IsTextCard || IsCodeCard || IsBulletListCard || IsTreeViewCard || IsTaskListCard;

    public bool CanEditText => IsTextCard || IsCodeCard;
    // WAVE2-MERGE (agent H): GIF / Sticker / Video sticker keep metadata JSON in TextContent, so they have no caption.
    public bool CanEditCaption => !CanEditText && ItemType is not CanvasItemType.Link and not CanvasItemType.EmbedBrowser and not CanvasItemType.BoardPortal
        and not CanvasItemType.Gif and not CanvasItemType.Sticker and not CanvasItemType.VideoSticker;
    public bool CanPreviewInApp => ItemType is CanvasItemType.Text or CanvasItemType.Markdown or CanvasItemType.Code
        or CanvasItemType.BulletList or CanvasItemType.TreeView or CanvasItemType.TaskList
        or CanvasItemType.SectionHeader or CanvasItemType.Callout
        or CanvasItemType.Image or CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf
        or CanvasItemType.Link or CanvasItemType.EmbedBrowser;
    public bool CanPlayAudio => ItemType == CanvasItemType.Audio && HasFileOnDisk;
    public bool CanOpenLink => ItemType is CanvasItemType.Link or CanvasItemType.EmbedBrowser && !string.IsNullOrWhiteSpace(TextContent);
    public bool CanOpenFolderOrApp =>
        (IsFolderShortcutCard && Directory.Exists(ResolvedFilePath ?? TextContent ?? string.Empty)) ||
        (IsAppShortcutCard && File.Exists(ResolvedFilePath ?? TextContent ?? string.Empty));
    public bool CanEmbedToVault => IsExternalLinked && HasFileOnDisk && !IsFolderShortcutCard && !IsAppShortcutCard;
    public bool CanTranscribeWithIdrak => IsAudioCard && HasFileOnDisk;
    public bool CanOcrWithIdrak => IsOcrCapableCard && HasFileOnDisk;
    public bool CanOptimizeImage => IsImageCard && HasFileOnDisk;
    public bool CanProcessAudio => IsAudioCard && HasFileOnDisk;
    public string IdrakTooltip => "Run Idrak AI (configure in Settings)";

    public string? SyntaxStatusText
    {
        get => _syntaxStatusText;
        private set
        {
            if (SetProperty(ref _syntaxStatusText, value))
            {
                OnPropertyChanged(nameof(HasSyntaxDiagnostics));
            }
        }
    }

    public bool HasSyntaxDiagnostics => !string.IsNullOrWhiteSpace(SyntaxStatusText);

    public bool IsSyntaxValid
    {
        get => _isSyntaxValid;
        private set => SetProperty(ref _isSyntaxValid, value);
    }

    public string? SyntaxSuggestedUsingsText
    {
        get => _syntaxSuggestedUsingsText;
        private set
        {
            if (SetProperty(ref _syntaxSuggestedUsingsText, value))
            {
                OnPropertyChanged(nameof(HasSyntaxSuggestedUsings));
            }
        }
    }

    public bool HasSyntaxSuggestedUsings => !string.IsNullOrWhiteSpace(SyntaxSuggestedUsingsText);

    public void SetSyntaxDiagnostics(CodeSyntaxCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        IsSyntaxValid = result.IsValid;
        SyntaxStatusText = result.Summary;
        SyntaxSuggestedUsingsText = result.SuggestedUsings.Count > 0
            ? "Suggested: " + string.Join(" ", result.SuggestedUsings)
            : null;
    }

    public void ClearSyntaxDiagnostics()
    {
        SyntaxStatusText = null;
        SyntaxSuggestedUsingsText = null;
        IsSyntaxValid = true;
    }

    public void ApplyDirectionFromText(string? text)
    {
        bool isArabic = ScriptDriftGuard.IsPrimarilyArabic(text);
        Direction = isArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    public void RefreshAudioWaveform()
    {
        if (ItemType != CanvasItemType.Audio)
        {
            return;
        }

        StopAudio();
        StartAsyncSpectrumLoad();
    }

    public void ReloadThumbnail()
    {
        if (ItemType is not (CanvasItemType.Image or CanvasItemType.Video))
        {
            return;
        }

        ThumbnailSource = null;
        ImageLoadError = null;
        StartAsyncThumbnailDecode();
    }

    /// <summary>Updates in-memory spatial coordinates immediately during smooth canvas drags.</summary>
    public void UpdatePositionFromDrag(double x, double y, DateTimeOffset now)
    {
        _model.MoveTo(x, y, now);
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
    }

    /// <summary>Updates in-memory card position and dimensions together during 8-direction edge/corner resize.</summary>
    public void UpdateBoundsFromResize(double x, double y, double width, double height, DateTimeOffset now)
    {
        _model.MoveTo(x, y, now);
        _model.Resize(width, height, now);
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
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
        SyncTypographyFromModel(updated);

        OnPropertyChanged(nameof(IsMinimal));
        OnPropertyChanged(nameof(ShowStandardHeader));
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

        if (ItemType is CanvasItemType.Image or CanvasItemType.Video && ThumbnailSource is null && ImageLoadError is null)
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
        SyncTypographyFromModel(_model);
        OnPropertyChanged(nameof(IsMinimal));
        OnPropertyChanged(nameof(ShowStandardHeader));
        OnPropertyChanged(nameof(IsExternalLinked));
        OnPropertyChanged(nameof(IsVaultManaged));
        OnPropertyChanged(nameof(ResolvedFilePath));
        OnPropertyChanged(nameof(CanEmbedToVault));
        OnPropertyChanged(nameof(HasFileOnDisk));
        OnPropertyChanged(nameof(FormattedSize));
        OnPropertyChanged(nameof(CanPlayAudio));
        OnPropertyChanged(nameof(CanOptimizeImage));
        OnPropertyChanged(nameof(CanProcessAudio));
        ((RelayCommand)TogglePlayAudioCommand).NotifyCanExecuteChanged();
    }

    private void SyncTypographyFromModel(CanvasItem source)
    {
        TextAlign = MapTextAlignment(source.TextAlignment);
        FontFamilyName = source.FontFamily;
        FontSize = source.FontSize;
        IsBold = source.IsBold;
        IsItalic = source.IsItalic;
        TextColor = source.TextColor;
        BackgroundColor = source.BackgroundColor;
        BorderColor = source.BorderColor;
        IsCollapsed = source.IsCollapsed;
        IsTask = source.IsTask;
        IsTaskDone = source.IsTaskDone;
        CodeLanguage = source.CodeLanguage;
        ShowCodeLineNumbersOverride = source.ShowCodeLineNumbers;
        BulletMarkerStyle = source.BulletMarkerStyle ?? "Disc";
        OnPropertyChanged(nameof(CodeLineNumbersText));
    }

    public void AddStructuredRow(string text)
    {
        if (IsBulletListCard)
        {
            BulletRows.Add(new StructuredListRowViewModel(text, false, BulletRows.Count, BulletMarkerStyle));
            CommitBulletRows();
        }
        else if (IsTaskListCard)
        {
            TaskListRows.Add(new StructuredListRowViewModel(text, false, TaskListRows.Count, "Check"));
            CommitTaskListRows();
        }
    }

    public void RemoveStructuredRow(StructuredListRowViewModel row)
    {
        if (IsBulletListCard && BulletRows.Remove(row))
        {
            for (int i = 0; i < BulletRows.Count; i++)
            {
                BulletRows[i].RowIndex = i;
            }

            CommitBulletRows();
        }
        else if (IsTaskListCard && TaskListRows.Remove(row))
        {
            for (int i = 0; i < TaskListRows.Count; i++)
            {
                TaskListRows[i].RowIndex = i;
            }

            CommitTaskListRows();
        }
    }

    public void CommitBulletRows()
    {
        if (!IsBulletListCard)
        {
            return;
        }

        _syncingStructured = true;
        TextContent = string.Join('\n', BulletRows.Select(r => r.Text));
        _syncingStructured = false;
    }

    public void CommitTaskListRows()
    {
        if (!IsTaskListCard)
        {
            return;
        }

        _syncingStructured = true;
        TextContent = string.Join('\n', TaskListRows.Select(r => $"{(r.IsChecked ? "[x]" : "[ ]")} {r.Text}"));
        _syncingStructured = false;
        OnPropertyChanged(nameof(TaskListSummary));
    }

    public void ToggleTreeNodeExpand(TreeNodeRowViewModel node)
    {
        node.IsExpanded = !node.IsExpanded;
        RefreshTreeNodeVisibility();
    }

    public void AddTreeNode(TreeNodeRowViewModel? parent, string title)
    {
        int insertIndex = parent is null ? TreeRows.Count : TreeRows.IndexOf(parent) + 1;
        int depth = parent is null ? 0 : Math.Min(5, parent.Depth + 1);
        if (parent is not null)
        {
            parent.IsExpanded = true;
            parent.HasChildren = true;
            while (insertIndex < TreeRows.Count && TreeRows[insertIndex].Depth > parent.Depth)
            {
                insertIndex++;
            }
        }

        TreeRows.Insert(insertIndex, new TreeNodeRowViewModel(title, depth));
        RefreshTreeNodeHierarchy();
        CommitTreeRows();
    }

    public void RemoveTreeNode(TreeNodeRowViewModel node)
    {
        int idx = TreeRows.IndexOf(node);
        if (idx < 0)
        {
            return;
        }

        int targetDepth = node.Depth;
        TreeRows.RemoveAt(idx);
        while (idx < TreeRows.Count && TreeRows[idx].Depth > targetDepth)
        {
            TreeRows.RemoveAt(idx);
        }

        RefreshTreeNodeHierarchy();
        CommitTreeRows();
    }

    public void CommitTreeRows()
    {
        if (!IsTreeViewCard)
        {
            return;
        }

        _syncingStructured = true;
        TextContent = string.Join('\n', TreeRows.Select(n => $"{new string(' ', n.Depth * 2)}{n.Title}"));
        _syncingStructured = false;
    }

    private void RebuildStructuredRowsFromText()
    {
        if (IsBulletListCard)
        {
            BulletRows.Clear();
            string[] lines = (TextContent ?? string.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string clean = StripLeadingBulletMarker(lines[i].TrimEnd('\r'));
                if (lines.Length == 1 && string.IsNullOrWhiteSpace(clean))
                {
                    continue;
                }

                BulletRows.Add(new StructuredListRowViewModel(clean, false, BulletRows.Count, BulletMarkerStyle));
            }
        }
        else if (IsTaskListCard)
        {
            TaskListRows.Clear();
            string[] lines = (TextContent ?? string.Empty).Split('\n');
            foreach (string rawLine in lines)
            {
                string trimmed = rawLine.TrimEnd('\r').TrimStart();
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    continue;
                }

                bool done = trimmed.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
                string label = trimmed.StartsWith("[x]", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("[ ]", StringComparison.Ordinal)
                    ? trimmed[3..].TrimStart()
                    : StripLeadingBulletMarker(trimmed);
                TaskListRows.Add(new StructuredListRowViewModel(label, done, TaskListRows.Count, "Check"));
            }

            OnPropertyChanged(nameof(TaskListSummary));
        }
        else if (IsTreeViewCard)
        {
            TreeRows.Clear();
            string[] lines = (TextContent ?? string.Empty).Split('\n');
            foreach (string rawLine in lines)
            {
                string trimmedEnd = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(trimmedEnd))
                {
                    continue;
                }

                int spaces = 0;
                while (spaces < trimmedEnd.Length && (trimmedEnd[spaces] == ' ' || trimmedEnd[spaces] == '\t'))
                {
                    spaces++;
                }

                int depth = Math.Clamp(spaces / 2, 0, 5);
                string label = trimmedEnd[spaces..].Trim();
                TreeRows.Add(new TreeNodeRowViewModel(label, depth));
            }

            RefreshTreeNodeHierarchy();
        }
    }

    private void RefreshTreeNodeHierarchy()
    {
        for (int i = 0; i < TreeRows.Count; i++)
        {
            bool hasChild = i + 1 < TreeRows.Count && TreeRows[i + 1].Depth > TreeRows[i].Depth;
            TreeRows[i].HasChildren = hasChild;
        }

        RefreshTreeNodeVisibility();
    }

    private void RefreshTreeNodeVisibility()
    {
        int? collapsedParentDepth = null;
        foreach (TreeNodeRowViewModel node in TreeRows)
        {
            if (collapsedParentDepth.HasValue && node.Depth > collapsedParentDepth.Value)
            {
                node.IsVisible = false;
                continue;
            }

            collapsedParentDepth = null;
            node.IsVisible = true;
            if (node.HasChildren && !node.IsExpanded)
            {
                collapsedParentDepth = node.Depth;
            }
        }
    }

    private static string StripLeadingBulletMarker(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("• ", StringComparison.Ordinal) ||
            trimmed.StartsWith("- ", StringComparison.Ordinal) ||
            trimmed.StartsWith("* ", StringComparison.Ordinal) ||
            trimmed.StartsWith("◦ ", StringComparison.Ordinal) ||
            trimmed.StartsWith("▪ ", StringComparison.Ordinal) ||
            trimmed.StartsWith("▸ ", StringComparison.Ordinal) ||
            trimmed.StartsWith("✓ ", StringComparison.Ordinal))
        {
            return trimmed[2..];
        }

        return trimmed;
    }

    public void ToggleDirection() =>
        Direction = Direction == FlowDirection.RightToLeft
            ? FlowDirection.LeftToRight
            : FlowDirection.RightToLeft;

    public void StopAudio()
    {
        try
        {
            _audioProgressTimer?.Stop();
            _audioProgressTimer = null;
            ResetSpectrumActivity();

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

            _audioProgressTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };
            _audioProgressTimer.Tick += (_, _) => UpdateSpectrumProgress();
            _audioProgressTimer.Start();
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

    private void UpdateSpectrumProgress()
    {
        if (_audioPlayer is null || SpectrumBars.Count == 0)
        {
            return;
        }

        double totalMs = _audioPlayer.NaturalDuration.HasTimeSpan
            ? _audioPlayer.NaturalDuration.TimeSpan.TotalMilliseconds
            : (_model.DurationMs ?? 0);
        if (totalMs <= 0)
        {
            return;
        }

        double ratio = Math.Clamp(_audioPlayer.Position.TotalMilliseconds / totalMs, 0.0, 1.0);
        int activeLimit = (int)Math.Round(ratio * SpectrumBars.Count);
        for (int i = 0; i < SpectrumBars.Count; i++)
        {
            SpectrumBars[i].IsActive = i < activeLimit;
        }
    }

    private void ResetSpectrumActivity()
    {
        foreach (SpectrumBarViewModel bar in SpectrumBars)
        {
            bar.IsActive = false;
        }
    }

    private void SeedPlaceholderSpectrum()
    {
        SpectrumBars.Clear();
        foreach (double height in AudioSpectrumBuilder.BuildSpectrum(null, AudioSpectrumBuilder.DefaultBarCount))
        {
            SpectrumBars.Add(new SpectrumBarViewModel(height));
        }
    }

    private void StartAsyncSpectrumLoad()
    {
        string? path = ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _spectrumCts?.Cancel();
        _spectrumCts?.Dispose();
        _spectrumCts = new CancellationTokenSource();
        CancellationToken ct = _spectrumCts.Token;

        _ = Task.Run(async () =>
        {
            IReadOnlyList<double> bars = AudioSpectrumBuilder.BuildSpectrum(path, AudioSpectrumBuilder.DefaultBarCount);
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

                    SpectrumBars.Clear();
                    foreach (double h in bars)
                    {
                        SpectrumBars.Add(new SpectrumBarViewModel(h));
                    }
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignored when disposed.
            }
        }, ct);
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
        string? path = ResolvedFilePath ?? TextContent;
        if (string.IsNullOrWhiteSpace(path))
        {
            ImageLoadError = ItemType == CanvasItemType.Image ? "No image path attached." : null;
            return;
        }

        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = new CancellationTokenSource();
        CancellationToken ct = _thumbnailCts.Token;

        IsThumbnailLoading = ItemType == CanvasItemType.Image;
        ImageLoadError = null;

        _ = Task.Run(async () =>
        {
            ImageSource? decoded = null;
            string? error = null;

            try
            {
                if (ItemType is CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut)
                {
                    decoded = ShellIconExtractor.TryExtractIcon(path, ItemType == CanvasItemType.FolderShortcut);
                }
                else if (!File.Exists(path))
                {
                    error = ItemType == CanvasItemType.Image ? "Image file not found on disk." : null;
                }
                else if (ItemType == CanvasItemType.Video)
                {
                    decoded = VideoThumbnailExtractor.TryExtractPoster(path, ThumbnailDecodeWidth, 300);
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
                error = ItemType == CanvasItemType.Image ? "Could not decode image preview." : null;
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

    private static System.Windows.TextAlignment MapTextAlignment(ItemTextAlignment alignment) =>
        alignment switch
        {
            ItemTextAlignment.Center => System.Windows.TextAlignment.Center,
            ItemTextAlignment.Right => System.Windows.TextAlignment.Right,
            ItemTextAlignment.Justify => System.Windows.TextAlignment.Justify,
            _ => System.Windows.TextAlignment.Left
        };

    private static FlowDirection DetectPreferredFlowDirection(CanvasItemType itemType, string? title, string? content)
    {
        if (itemType is CanvasItemType.Code or CanvasItemType.BulletList or CanvasItemType.TreeView
            or CanvasItemType.TaskList or CanvasItemType.Link or CanvasItemType.EmbedBrowser
            or CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut)
        {
            return FlowDirection.LeftToRight;
        }

        if (ContainsCodeSyntax(content))
        {
            return FlowDirection.LeftToRight;
        }

        (int arabicContent, int latinContent) = CountScripts(content);
        if (arabicContent > 0 && arabicContent >= latinContent)
        {
            return FlowDirection.RightToLeft;
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            (int arabicTitle, int latinTitle) = CountScripts(title);
            if (arabicTitle > 0 && arabicTitle > latinTitle)
            {
                return FlowDirection.RightToLeft;
            }
        }

        return FlowDirection.LeftToRight;
    }

    private static (int ArabicCount, int LatinCount) CountScripts(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (0, 0);
        }

        int arabic = 0;
        int latin = 0;
        foreach (char ch in text)
        {
            if (ch is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF')
            {
                arabic++;
            }
            else if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            {
                latin++;
            }
        }

        return (arabic, latin);
    }

    private static bool ContainsCodeSyntax(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return text.Contains("=>", StringComparison.Ordinal) ||
               text.Contains("()", StringComparison.Ordinal) ||
               text.Contains('{') && text.Contains('}') ||
               text.Contains("function ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("return ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("def ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("public ", StringComparison.OrdinalIgnoreCase);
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
        _spectrumCts?.Cancel();
        _spectrumCts?.Dispose();
        _spectrumCts = null;
        StopAudio();
    }
}
