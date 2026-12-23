using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The base element view model: every card on the canvas is a subclass. It owns everything elements share
/// (identity, title and inline rename, bounds, fold, task, colours with a readable automatic foreground,
/// typography, direction, selection, z-order, thumbnails, the common actions and persistence of the common columns)
/// and exposes virtual members with sensible defaults that each element overrides or extends.
/// See <c>src/Maswadda.App/Elements/README.md</c>.
/// </summary>
public abstract class CanvasItemViewModel : ObservableObject, IDisposable
{
    private static readonly FontFamily DefaultAppFontFamily = new("Segoe UI Variable, Segoe UI, Tahoma, Arial");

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
    private ImageSource? _thumbnailSource;
    private string? _imageLoadError;
    private bool _isThumbnailLoading;
    private CancellationTokenSource? _thumbnailCts;
    private CardMetadata _metadata = CardMetadata.Empty;
    private IPersistedElementCore? _persistedCore;
    private bool _writingCore;
    private int _disposed;

    protected CanvasItemViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        ArgumentNullException.ThrowIfNull(services);
        Vault = services.Vault;
        DeliveryBus = services.DeliveryBus;
        Notifications = services.Notifications;
        Logger = services.Logger;

        _x = model.Bounds.X;
        _y = model.Bounds.Y;
        _width = model.Bounds.Width;
        _height = model.Bounds.Height;
        _zIndex = model.ZIndex;
        _title = model.Title;
        _textContent = model.TextContent;
        _accentColor = model.AccentColor;

        ToggleDirectionCommand = new RelayCommand(ToggleDirection, () => SupportsDirection, ex => Notifications.ReportCrash("Toggle Direction", ex));
        CommitCommand = new AsyncRelayCommand(CommitEditsAsync, onError: ex => Notifications.ReportCrash("Save Card", ex), allowReentrancy: true);
        PrimaryActionCommand = new RelayCommand(ActivatePrimary, onError: ex => Notifications.ReportCrash("Open Card", ex));
        AddReactionCommand = new AsyncRelayCommand<string>(e => UpdateMetadataAsync(m => m.AddReaction(e ?? string.Empty)), onError: ex => Notifications.ReportCrash("Add Reaction", ex), allowReentrancy: true);
        RemoveReactionCommand = new AsyncRelayCommand<string>(e => UpdateMetadataAsync(m => m.RemoveReaction(e ?? string.Empty)), onError: ex => Notifications.ReportCrash("Remove Reaction", ex), allowReentrancy: true);
        ToggleReactionsHiddenCommand = new AsyncRelayCommand(() => UpdateMetadataAsync(m => m with { ReactionsHidden = !m.ReactionsHidden }), onError: ex => Notifications.ReportCrash("Hide Reactions", ex));
        AddCustomReactionCommand = new AsyncRelayCommand(AddCustomReactionAsync, onError: ex => Notifications.ReportCrash("Add Reaction", ex));
    }

    // ---------------------------------------------------------------- services and identity

    /// <summary>The registry entry this element was created from.</summary>
    public ElementDefinition Definition { get; }

    /// <summary>The board hosting this element (null when built standalone, e.g. in tests).</summary>
    public IElementHost? Host { get; set; }

    protected IVaultStorageService Vault { get; }
    protected IUiDeliveryBus DeliveryBus { get; }
    protected INotificationCenter Notifications { get; }
    protected ILogger Logger { get; }
    protected bool IsDisposed => Volatile.Read(ref _disposed) != 0;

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

    /// <summary>Header badge text from the registry ("NOTE").</summary>
    public virtual string TypeBadge => Definition.BadgeText;

    /// <summary>Header badge colour from the registry.</summary>
    public string BadgeColor => Definition.BadgeColor;

    public string IconKey => Definition.IconKey;

    public ICommand ToggleDirectionCommand { get; }

    /// <summary>Saves the element's current edits (rows, text) through the host; bound by body templates.</summary>
    public ICommand CommitCommand { get; }

    /// <summary>Runs <see cref="GetPrimaryAction"/> (Open / Edit / Preview); bound by body buttons and double-click.</summary>
    public ICommand PrimaryActionCommand { get; }

    // ---------------------------------------------------------------- reactions (common to every element)

    /// <summary>The quick-pick reactions offered by the React action and the strip's "+" button.</summary>
    public static IReadOnlyList<string> QuickReactions { get; } = ["😂", "👍", "❤️", "🔥", "🎉", "✅", "❓", "👀"];

    /// <summary>The "More…" reactions.</summary>
    public static IReadOnlyList<string> MoreReactions { get; } =
    [
        "😀", "😊", "😍", "🤔", "😮", "😢", "😡", "🙏", "👏", "🙌", "💯", "⭐",
        "⚠️", "❌", "📌", "💡", "🚀", "🐛", "📝", "⏰", "🎯", "🧠", "👎", "🤝"
    ];

    /// <summary>Emoji reactions on this card (stored in the common metadata column).</summary>
    public IReadOnlyList<CardReaction> Reactions => _metadata.Reactions;

    public bool HasReactions => _metadata.HasReactions;

    /// <summary>True when the user hid this card's reaction strip.</summary>
    public bool ReactionsHidden => _metadata.ReactionsHidden;

    /// <summary>The strip shows when the card has reactions and they are not hidden.</summary>
    public bool ShowReactionStrip => HasReactions && !ReactionsHidden;

    /// <summary>Adds one reaction (parameter: the emoji).</summary>
    public ICommand AddReactionCommand { get; }

    /// <summary>Removes one reaction (parameter: the emoji); clicking a chip in the strip runs it.</summary>
    public ICommand RemoveReactionCommand { get; }

    public ICommand ToggleReactionsHiddenCommand { get; }

    /// <summary>Prompts for any emoji and adds it.</summary>
    public ICommand AddCustomReactionCommand { get; }

    /// <summary>The "React" action: quick picks, a "More…" submenu and a custom-emoji prompt.</summary>
    public ActionDescriptor BuildReactAction(ActionPlacement placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette) =>
        new("card.react", "React")
        {
            ShortLabel = "React",
            Group = ActionGroups.Card,
            Order = 50,
            Placement = placement,
            ToolTip = "Add an emoji reaction to this card",
            Children =
            [
                .. QuickReactions.Select(e => new ActionDescriptor($"card.react.{e}", e, AddReactionCommand, e)),
                new ActionDescriptor("card.react.more", "More…")
                {
                    Children =
                    [
                        .. MoreReactions.Select(e => new ActionDescriptor($"card.react.{e}", e, AddReactionCommand, e)),
                        new ActionDescriptor("card.react.custom", "Custom emoji…", AddCustomReactionCommand)
                    ]
                }
            ]
        };

    private async Task UpdateMetadataAsync(Func<CardMetadata, CardMetadata> change)
    {
        CardMetadata next = change(_metadata);
        if (ReferenceEquals(next, _metadata))
        {
            return;
        }

        Model.SetMetadata(next.ToJson(), DateTimeOffset.UtcNow);
        ApplyMetadata(CardMetadata.Parse(Model.Metadata));
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }

    private async Task AddCustomReactionAsync()
    {
        if (Host is null)
        {
            return;
        }

        string? emoji = await Host.PromptAsync("Add Reaction", "Type or paste any emoji (Win + . opens the emoji panel):");
        if (!string.IsNullOrWhiteSpace(emoji))
        {
            await UpdateMetadataAsync(m => m.AddReaction(emoji.Trim()));
        }
    }

    private void ApplyMetadata(CardMetadata metadata)
    {
        _metadata = metadata;
        OnPropertyChanged(nameof(Reactions));
        OnPropertyChanged(nameof(HasReactions));
        OnPropertyChanged(nameof(ReactionsHidden));
        OnPropertyChanged(nameof(ShowReactionStrip));
    }

    // ---------------------------------------------------------------- capabilities

    public bool SupportsTextFormatting => Definition.Has(ElementCapabilities.TextFormatting);
    public bool SupportsDirection => Definition.Has(ElementCapabilities.Direction);
    public bool SupportsMinimal => Definition.Has(ElementCapabilities.Minimal);

    /// <summary>True for elements drawn without frame (stickers): see <see cref="ElementChromeMode.Frameless"/>.</summary>
    public bool IsFrameless => Definition.ChromeMode == ElementChromeMode.Frameless;

    /// <summary>The RTL/LTR badge appears in the header only where direction means something.</summary>
    public bool ShowDirectionToggle => SupportsDirection && ShowStandardHeader;

    /// <summary>Body text editable in place (Edit command, double-click).</summary>
    public virtual bool CanEditText => Definition.Has(ElementCapabilities.EditableText);

    /// <summary>The card has a caption editor.</summary>
    public virtual bool CanEditCaption => Definition.Has(ElementCapabilities.Caption);

    /// <summary>The popup/maximized preview is available (default: yes, it hosts the body template).</summary>
    public virtual bool CanPreviewInApp => true;

    /// <summary>
    /// True when the preview drawer shows a richer dedicated view (zoomable image, media player, web/PDF viewer)
    /// instead of the element's body template.
    /// </summary>
    public virtual bool UsesSpecializedPreview => false;

    /// <summary>True when <see cref="TextContent"/> is a URL that opens in the browser.</summary>
    public virtual bool CanOpenLink => false;

    // Type flags kept for the floating popover until it renders from actions (B1). Prefer capabilities and overrides.
    public bool IsTextCard => ItemType == CanvasItemType.Text;
    public bool IsPlainTextNoteCard => ItemType == CanvasItemType.Text;
    public bool IsCodeCard => ItemType == CanvasItemType.Code;
    public bool IsBulletListCard => ItemType == CanvasItemType.BulletList;
    public bool IsTreeViewCard => ItemType == CanvasItemType.TreeView;
    public bool IsTaskListCard => ItemType == CanvasItemType.TaskList;
    public bool IsFolderShortcutCard => ItemType == CanvasItemType.FolderShortcut;
    public bool IsAppShortcutCard => ItemType == CanvasItemType.AppShortcut;
    public bool IsBoardPortalCard => ItemType == CanvasItemType.BoardPortal;
    public bool IsImageCard => ItemType == CanvasItemType.Image;
    public bool IsAudioCard => ItemType == CanvasItemType.Audio;
    public bool IsVideoCard => ItemType == CanvasItemType.Video;
    public bool IsPdfCard => ItemType == CanvasItemType.Pdf;
    public bool IsFileCard => ItemType == CanvasItemType.File;
    public bool IsLinkCard => ItemType == CanvasItemType.Link;
    public bool IsOcrCapableCard => ItemType is CanvasItemType.Image or CanvasItemType.Pdf;
    public bool IsAnyTextOrCodeCard => IsTextCard || IsCodeCard || IsBulletListCard || IsTreeViewCard || IsTaskListCard;

    public bool CanEmbedToVault => IsExternalLinked && HasFileOnDisk && Definition.Has(ElementCapabilities.FileBacked) && !IsFolderShortcutCard && !IsAppShortcutCard;
    public bool CanTranscribeWithIdrak => IsAudioCard && HasFileOnDisk;
    public bool CanOcrWithIdrak => IsOcrCapableCard && HasFileOnDisk;
    public bool CanOptimizeImage => IsImageCard && HasFileOnDisk;
    public bool CanProcessAudio => IsAudioCard && HasFileOnDisk;
    public string IdrakTooltip => "Run Idrak AI (configure in Settings)";

    // ---------------------------------------------------------------- bounds and z-order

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

    /// <summary>Height of the folded card (header only).</summary>
    public virtual double FoldedHeight => ShowStandardHeader ? 40.0 : 34.0;

    /// <summary>The height actually drawn: <see cref="FoldedHeight"/> when folded. Use it for every geometry calculation.</summary>
    public double EffectiveHeight => IsCollapsed ? FoldedHeight : Height;

    public int ZIndex
    {
        get => _zIndex;
        set => SetProperty(ref _zIndex, value);
    }

    // ---------------------------------------------------------------- title and text

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    /// <summary>The raw stored text (note body, caption, URL, serialized rows, element JSON).</summary>
    public string? TextContent
    {
        get => _textContent;
        set
        {
            if (SetProperty(ref _textContent, value))
            {
                if (!_writingCore)
                {
                    _persistedCore = Definition.LoadCore(_textContent);
                }

                OnTextContentChanged();
            }
        }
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

    // ---------------------------------------------------------------- typography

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
                OnPropertyChanged(nameof(RowFontSize));
                OnPropertyChanged(nameof(FontSizeLabel));
            }
        }
    }

    public double BodyFontSize => _fontSize ?? 13.0;
    public double CaptionFontSize => _fontSize.HasValue ? Math.Max(10.0, _fontSize.Value - 1.5) : 11.5;

    /// <summary>Font size of list, task and tree rows (the card's size, default 12).</summary>
    public double RowFontSize => _fontSize ?? 12.0;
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

    // ---------------------------------------------------------------- colours

    public string? AccentColor
    {
        get => _accentColor;
        set
        {
            if (SetProperty(ref _accentColor, value))
            {
                OnPropertyChanged(nameof(HasCustomAccent));
            }
        }
    }

    public bool HasCustomAccent => !string.IsNullOrWhiteSpace(_accentColor);

    public string? TextColor
    {
        get => _textColor;
        set
        {
            if (SetProperty(ref _textColor, value))
            {
                OnPropertyChanged(nameof(HasCustomTextColor));
                OnColoursChanged();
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
                OnColoursChanged();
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

    /// <summary>
    /// The text colour actually used: the custom text colour, otherwise a readable ink picked from the custom
    /// background's luminance, otherwise null (theme text colour).
    /// </summary>
    public string? EffectiveTextColor =>
        HasCustomTextColor
            ? _textColor
            : ColorValue.TryParse(_backgroundColor, out ColorValue background) ? background.ReadableForeground().ToHex() : null;

    public bool HasEffectiveTextColor => !string.IsNullOrWhiteSpace(EffectiveTextColor);

    // ---------------------------------------------------------------- fold and task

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

    // ---------------------------------------------------------------- direction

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

    public void ToggleDirection()
    {
        if (!SupportsDirection)
        {
            return;
        }

        Direction = Direction == FlowDirection.RightToLeft ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
    }

    public void ApplyDirectionFromText(string? text)
    {
        if (!SupportsDirection)
        {
            Direction = FlowDirection.LeftToRight;
            return;
        }

        Direction = ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    // ---------------------------------------------------------------- file metadata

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
                return Vault.ResolveAbsolutePath(_model.FilePath);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to resolve file path for item {ItemId}.", Id);
                return null;
            }
        }
    }

    /// <summary>True when the attached file exists (folders override this).</summary>
    public virtual bool HasFileOnDisk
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
            return span.TotalHours >= 1 ? span.ToString(@"hh\:mm\:ss") : span.ToString(@"mm\:ss");
        }
    }

    // ---------------------------------------------------------------- thumbnail (shared by image, video, shortcuts)

    public ImageSource? ThumbnailSource
    {
        get => _thumbnailSource;
        private set
        {
            if (SetProperty(ref _thumbnailSource, value))
            {
                OnPropertyChanged(nameof(HasThumbnail));
                OnThumbnailChanged();
            }
        }
    }

    public bool HasThumbnail => _thumbnailSource is not null;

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

    /// <summary>True for elements that show a thumbnail decoded off the UI thread.</summary>
    protected virtual bool LoadsThumbnail => false;

    /// <summary>True when load errors should be shown on the card (images).</summary>
    protected virtual bool ReportsThumbnailErrors => false;

    /// <summary>Decodes the thumbnail on a background thread; return a frozen image or null.</summary>
    protected virtual ImageSource? DecodeThumbnail(string path) => null;

    /// <summary>Called after <see cref="ThumbnailSource"/> changes.</summary>
    protected virtual void OnThumbnailChanged()
    {
    }

    /// <summary>Re-decodes the thumbnail (after the file changed on disk). No-op for elements without one.</summary>
    public void ReloadThumbnail()
    {
        if (!LoadsThumbnail)
        {
            return;
        }

        ThumbnailSource = null;
        ImageLoadError = null;
        StartThumbnailLoad();
    }

    private void StartThumbnailLoad()
    {
        string? path = ResolvedFilePath ?? TextContent;
        if (string.IsNullOrWhiteSpace(path))
        {
            ImageLoadError = ReportsThumbnailErrors ? "No image path attached." : null;
            return;
        }

        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = new CancellationTokenSource();
        CancellationToken ct = _thumbnailCts.Token;

        IsThumbnailLoading = ReportsThumbnailErrors;
        ImageLoadError = null;

        _ = Task.Run(async () =>
        {
            ImageSource? decoded = null;
            string? error = null;
            try
            {
                decoded = DecodeThumbnail(path);
                if (decoded is null && ReportsThumbnailErrors && !File.Exists(path))
                {
                    error = "Image file not found on disk.";
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to decode thumbnail off-UI-thread for {Path}.", path);
                error = ReportsThumbnailErrors ? "Could not decode image preview." : null;
            }

            if (ct.IsCancellationRequested || IsDisposed)
            {
                return;
            }

            try
            {
                await DeliveryBus.RunOnUiAsync(() =>
                {
                    if (ct.IsCancellationRequested || IsDisposed)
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

    // ---------------------------------------------------------------- lifecycle

    /// <summary>Called once by <see cref="ElementDefinition.CreateViewModel"/> after construction.</summary>
    internal void InitializeElement()
    {
        _persistedCore = Definition.LoadCore(_textContent);
        SyncCommonColumnsFromModel(_model);
        LoadElementData();
        _direction = DetectInitialDirection(_model.Title, _model.TextContent);
        if (LoadsThumbnail)
        {
            StartThumbnailLoad();
        }
    }

    /// <summary>
    /// Reads element-specific state from <see cref="Model"/> (its columns or the JSON/text in <see cref="TextContent"/>).
    /// Called after construction and after the model is refreshed.
    /// </summary>
    protected virtual void LoadElementData()
    {
    }

    /// <summary>
    /// Writes element-specific state back into <see cref="TextContent"/> (in the format the element stores)
    /// before it is persisted. Called by <see cref="CommitEditsAsync"/>. Default: saves the element's core, if any.
    /// </summary>
    protected virtual void WriteElementData()
    {
        if (_persistedCore is null)
        {
            return;
        }

        _writingCore = true;
        try
        {
            TextContent = _persistedCore.Save();
        }
        finally
        {
            _writingCore = false;
        }
    }

    /// <summary>Called whenever <see cref="TextContent"/> changes (typing, AI rewrite, refresh).</summary>
    protected virtual void OnTextContentChanged()
    {
        if (!SupportsDirection)
        {
            Direction = FlowDirection.LeftToRight;
        }
        else if (!IsRtl && ContainsCodeSyntax(_textContent))
        {
            Direction = FlowDirection.LeftToRight;
        }
    }

    /// <summary>Picks the initial direction; elements without the Direction capability are always LTR.</summary>
    protected virtual FlowDirection DetectInitialDirection(string? title, string? content)
    {
        if (!SupportsDirection || ContainsCodeSyntax(content))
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

    /// <summary>Ends editing, writes element data and asks the host to persist it.</summary>
    public virtual async Task CommitEditsAsync()
    {
        IsEditing = false;
        WriteElementData();
        if (Host is not null)
        {
            await Host.CommitElementEditAsync(this);
        }
    }

    /// <summary>Applies board-wide settings (e.g. the pad's line-number default).</summary>
    public virtual void ApplyBoardSettings(ElementBoardSettings settings)
    {
    }

    /// <summary>Stops inline playback (audio); called before the preview opens.</summary>
    public virtual void StopMedia()
    {
    }

    /// <summary>Reloads media derived from the file (thumbnail, waveform) after it changed on disk.</summary>
    public virtual void ReloadMedia() => ReloadThumbnail();

    // ---------------------------------------------------------------- text renderings

    /// <summary>
    /// The UI-free core that owns this element's data and renderings, when it has one. Default: the core loaded by
    /// <see cref="ElementDefinition.LoadCore"/> (reloaded whenever <see cref="TextContent"/> changes from outside).
    /// </summary>
    protected virtual IElementCore? Core => _persistedCore;

    /// <summary>The persisted core (same instance as <see cref="Core"/> by default); mutate it, then commit.</summary>
    protected IPersistedElementCore? PersistedCore => _persistedCore;

    /// <summary>Plain text for "Copy plain", search and AI context. Default: the core's, else the stored text.</summary>
    public virtual string ToPlainText() => Core?.ToPlainText() ?? (TextContent ?? string.Empty);

    /// <summary>Markdown for "Copy with format". Default: the core's, else the title as a heading plus the plain text.</summary>
    public virtual string ToMarkdown() => Core?.ToMarkdown(Title) ?? MarkdownBlocks.Heading(Title) + ToPlainText();

    /// <summary>Everything Quick Open should match: title, plain text and file name.</summary>
    public virtual string SearchText =>
        string.Join('\n', new[] { Title, ToPlainText(), OriginalFileName }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>Text handed to AI features; null keeps the element out of AI context (Secret).</summary>
    public virtual string? AiContextText
    {
        get
        {
            string body = ToPlainText();
            return string.IsNullOrWhiteSpace(body) ? Title : $"{Title}\n{body}";
        }
    }

    // ---------------------------------------------------------------- actions

    /// <summary>
    /// The action run by double-click and by the body's main button. Default: Edit for editable text when
    /// double-click editing applies, otherwise Preview when allowed, otherwise Edit Caption.
    /// </summary>
    public virtual ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (CanEditText && !UsesSpecializedPreview && ItemType == CanvasItemType.Text)
        {
            return new ActionDescriptor("card.edit", "Edit", context.Board.EditPrimaryCommand);
        }

        if (CanPreviewInApp && context.OpenPreviewOnDoubleClick)
        {
            return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
        }

        if (CanEditText || CanEditCaption)
        {
            return new ActionDescriptor("card.edit", "Edit", context.Board.EditPrimaryCommand);
        }

        return CanPreviewInApp ? new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand) : null;
    }

    /// <summary>Selects this element and runs its primary action.</summary>
    public void ActivatePrimary()
    {
        if (Host is null)
        {
            return;
        }

        if (!IsSelected)
        {
            Host.SelectElement(this);
        }

        ActionDescriptor? action = GetPrimaryAction(Host.CreateActionContext());
        if (action?.Id == "card.edit")
        {
            IsEditing = CanEditText || CanEditCaption;
            return;
        }

        action?.TryExecute();
    }

    /// <summary>
    /// Every action for this element, sorted, for every placement (popover, context menu, palette), after the
    /// popover / context-menu split of <see cref="CardActionLayout"/> (AI actions gathered under one Idrak entry).
    /// </summary>
    public IReadOnlyList<ActionDescriptor> GetActions(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var list = new ActionList();
        ContributeActions(list, context);
        foreach (ICardActionProvider provider in context.Board.CardActionProviders)
        {
            provider.ContributeCardActions(this, list, context);
        }

        // AI actions that cannot run here are disabled with the reason (E1), then the popover / menu split is applied.
        return CardActionLayout.Arrange(context.Board.AiActions.Apply(list.Build(), ItemType), GetPrimaryAction(context)?.Id, context.IsAiEnabled);
    }

    /// <summary>The actions for one placement.</summary>
    public IReadOnlyList<ActionDescriptor> GetActions(ElementActionContext context, ActionPlacement placement) =>
        GetActions(context).Where(a => (a.Placement & placement) != 0).ToList();

    /// <summary>
    /// Adds this element's actions. The base adds the common ones (open, rename, fold, task, link, direction,
    /// formatting, colours, arrange, common AI, delete); override, call base, then add, replace (same id) or remove.
    /// </summary>
    protected virtual void ContributeActions(ActionList actions, ElementActionContext context)
    {
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        // Copy ▸, Duplicate, Move to pad ▸, Convert ▸ / Split / Combine and organise (the board's shell actions).
        b.ContributeShellCardActions(actions, this);

        if (CanPreviewInApp)
        {
            actions.Add(new ActionDescriptor("card.preview", "Quick Preview", b.PreviewPrimaryCommand)
            {
                ShortLabel = "Preview", Group = ActionGroups.Open, Order = 0, Placement = Everywhere, IconKey = "IconPreview",
                ToolTip = "Open the popup preview (maximize from its title bar)"
            });
        }

        if (CanEditText)
        {
            actions.Add(new ActionDescriptor("card.edit", "Edit Text", b.EditPrimaryCommand)
            {
                ShortLabel = "Edit", Group = ActionGroups.Open, Order = 10, Placement = Everywhere, IconKey = "IconEdit", ToolTip = "Edit the text in place"
            });
        }
        else if (CanEditCaption)
        {
            actions.Add(new ActionDescriptor("card.edit", "Edit Caption", b.EditPrimaryCommand)
            {
                ShortLabel = "Caption", Group = ActionGroups.Open, Order = 10, Placement = Everywhere, IconKey = "IconEdit", ToolTip = "Edit the caption"
            });
        }

        actions.Add("card.rename", "Rename Card", b.RenamePrimaryCommand, ActionGroups.Open, 20, Everywhere, shortcut: "F2");

        if (HasFileOnDisk || CanOpenLink)
        {
            actions.Add("card.openExternal", "Open in Default App", b.OpenPrimaryExternalCommand, ActionGroups.Open, 30, Everywhere, iconKey: "IconExternal");
        }

        if (HasFileOnDisk)
        {
            actions.Add("card.reveal", "Open in Explorer", b.RevealPrimaryCommand, ActionGroups.Open, 40, Everywhere, iconKey: "IconFolder");
        }

        if (CanEmbedToVault)
        {
            actions.Add("card.embed", "Copy to Local Vault", b.EmbedPrimaryCommand, ActionGroups.Open, 50, Everywhere,
                toolTip: "Copy the linked file into Maswadda's local vault");
        }

        actions.Add(new ActionDescriptor("card.fold", "Fold / Unfold", b.TogglePrimaryFoldCommand)
        {
            ShortLabel = FoldChevron, Group = ActionGroups.Card, Order = 0, Placement = Everywhere, IsChecked = IsCollapsed,
            ToolTip = IsCollapsed ? "Unfold the card" : "Fold the card down to its header"
        });
        actions.Add(new ActionDescriptor("card.task", "Mark as Task", b.TogglePrimaryTaskCommand)
        {
            ShortLabel = "✓ Task", Group = ActionGroups.Card, Order = 10, Placement = Everywhere, IsChecked = IsTask,
            ToolTip = "Mark as a task: a checkbox appears in the header and the tasks dashboard counts it"
        });
        actions.Add(BuildReactAction());
        if (HasReactions)
        {
            actions.Add(new ActionDescriptor("card.reactions.hide", "Hide Reactions", ToggleReactionsHiddenCommand)
            {
                Group = ActionGroups.Card, Order = 51, IsChecked = ReactionsHidden, ToolTip = "Hide or show this card's reaction strip"
            });
        }

        actions.Add(new ActionDescriptor("card.connect", "Connect to Another Card", b.StartConnectFromPrimaryCommand)
        {
            ShortLabel = "Connect", Group = ActionGroups.Card, Order = 20, Placement = Everywhere, IconKey = "IconLink",
            ToolTip = "Draw a mind-map line from this card: click Connect, then the other card (Esc cancels)"
        });

        if (SupportsMinimal)
        {
            actions.Add("card.minimal", "Toggle Minimal / Full Card", b.TogglePrimaryMinimalCommand, ActionGroups.Card, 30);
        }

        if (SupportsDirection)
        {
            actions.Add(new ActionDescriptor("card.direction", "Toggle Arabic RTL / LTR", ToggleDirectionCommand)
            {
                ShortLabel = Direction == FlowDirection.RightToLeft ? "RTL" : "LTR", Group = ActionGroups.Format, Order = 60, Placement = Everywhere,
                ToolTip = "Switch the text direction between Arabic (right to left) and English (left to right)"
            });
        }

        if (SupportsTextFormatting)
        {
            actions.Add(new ActionDescriptor("format.bold", "Bold", b.TogglePrimaryBoldCommand)
            {
                ShortLabel = "B", Group = ActionGroups.Format, Order = 0, Placement = Everywhere, IsChecked = IsBold, Shortcut = "Ctrl+B", ToolTip = "Bold (Ctrl+B)"
            });
            actions.Add(new ActionDescriptor("format.italic", "Italic", b.TogglePrimaryItalicCommand)
            {
                ShortLabel = "I", Group = ActionGroups.Format, Order = 1, Placement = Everywhere, IsChecked = IsItalic, Shortcut = "Ctrl+I", ToolTip = "Italic (Ctrl+I)"
            });
            actions.Add(new ActionDescriptor("format.fontSize", "Text Size")
            {
                ShortLabel = FontSizeLabel, Group = ActionGroups.Format, Order = 2, Placement = Everywhere, ToolTip = "Text size",
                Children =
                [
                    new ActionDescriptor("format.fontSize.inc", "Larger", b.SetPrimaryFontSizeCommand, "Inc") { Shortcut = "A+" },
                    new ActionDescriptor("format.fontSize.dec", "Smaller", b.SetPrimaryFontSizeCommand, "Dec") { Shortcut = "A−" },
                    .. BuildOptions("format.fontSize", b.SetPrimaryFontSizeCommand, CardStylePalettes.FontSizes).Select(o => o with { Group = "Sizes" })
                ]
            });
            actions.Add(new ActionDescriptor("format.fontFamily", "Font")
            {
                ShortLabel = FontFamilyLabel, Group = ActionGroups.Format, Order = 3, Placement = Everywhere, ToolTip = "Font",
                Children = BuildOptions("format.fontFamily", b.SetPrimaryFontFamilyCommand, CardStylePalettes.FontFamilies)
            });
            actions.Add(new ActionDescriptor("format.align", "Text Alignment")
            {
                Presentation = ActionPresentation.Icon,
                IconKey = IsAlignCenter ? "IconAlignCenter" : IsAlignRight ? "IconAlignRight" : IsAlignJustify ? "IconAlignJustify" : "IconAlignLeft",
                ToolTip = "Text alignment",
                Group = ActionGroups.Format, Order = 4, Placement = Everywhere,
                Children =
                [
                    Child("format.align.left", "Align Left", b.SetPrimaryAlignmentCommand, "Left", IsAlignLeft),
                    Child("format.align.center", "Align Center", b.SetPrimaryAlignmentCommand, "Center", IsAlignCenter),
                    Child("format.align.right", "Align Right", b.SetPrimaryAlignmentCommand, "Right", IsAlignRight),
                    Child("format.align.justify", "Justify", b.SetPrimaryAlignmentCommand, "Justify", IsAlignJustify)
                ]
            });
        }

        // Colour pickers (presets plus RGB / hex) live in the popover only; one place each.
        actions.Add(Picker("format.textColor", "Text colour", b.SetPrimaryTextColorCommand, TextColor, 20));

        actions.Add(Picker("format.background", "Card background", b.SetPrimaryBackgroundColorCommand, BackgroundColor, 21));
        actions.Add(Picker("format.border", "Border colour", b.SetPrimaryBorderColorCommand, BorderColor, 22));
        actions.Add(Picker("format.accent", "Accent bar colour", b.SetAccentColorCommand, AccentColor, 23));

        actions.Add("card.front", "Bring to Front", b.BringPrimaryToFrontCommand, ActionGroups.Arrange, 0, Everywhere, iconKey: "IconFront");
        actions.Add("card.back", "Send to Back", b.SendPrimaryToBackCommand, ActionGroups.Arrange, 10, Everywhere, iconKey: "IconBack");

        actions.Add("ai.autoClassify", "Auto-Classify & Tag (Idrak)", b.AutoClassifySelectedCommand, ActionGroups.Ai, 900, Everywhere,
            toolTip: "Auto-classify selected cards into Task/Decision/Risk/Idea & apply colors", requiresAi: true);
        actions.Add("ai.branch", "Branch AI Thread + Reasoning Trace", b.BranchConversationFromPrimaryCommand, ActionGroups.Ai, 910,
            toolTip: "Branch DAG conversation + collapsible Reasoning Trace (L2.02/L2.03)", requiresAi: true);
        actions.Add("ai.batchEnrich", "Extract Text from Selected (Background)", b.BatchEnrichSelectedCommand, ActionGroups.Ai, 920, requiresAi: true);

        actions.Add(new ActionDescriptor("card.delete", "Delete Card", b.DeleteSelectedCommand)
        {
            Group = ActionGroups.Danger, Order = 0, Placement = Everywhere, IsDestructive = true, Shortcut = "Del", IconKey = "IconTrash",
            ToolTip = "Delete the selected cards (Ctrl+Z brings them back)"
        });
    }

    private static ActionDescriptor Picker(string id, string label, ICommand command, string? current, int order) =>
        new(id, label, command)
        {
            Presentation = ActionPresentation.ColorPicker,
            Value = current,
            ToolTip = label,
            Group = ActionGroups.Format,
            Order = order,
            Placement = ActionPlacement.Popover
        };

    /// <summary>
    /// A command for body buttons that runs a board command on this element: selects the element (if needed),
    /// then executes the command the board exposes for the selected card.
    /// </summary>
    protected ICommand BoardCommand(Func<BoardViewModel, ICommand> pick, object? parameter = null) =>
        new RelayCommand(
            () =>
            {
                if (Host is null)
                {
                    return;
                }

                if (!IsSelected)
                {
                    Host.SelectElement(this);
                }

                ICommand command = pick(Host.CreateActionContext().Board);
                if (command.CanExecute(parameter))
                {
                    command.Execute(parameter);
                }
            },
            onError: ex => Notifications.ReportCrash(Definition.DisplayName, ex));

    /// <summary>A checkable child action (submenu option).</summary>
    protected static ActionDescriptor Child(string id, string label, ICommand command, object? parameter, bool isChecked = false) =>
        new(id, label, command, parameter) { IsChecked = isChecked ? true : null };

    /// <summary>Builds one child per (label, parameter) option.</summary>
    protected static IReadOnlyList<ActionDescriptor> BuildOptions(string idPrefix, ICommand command, IReadOnlyList<(string Label, string Value)> options) =>
        options.Select(o => new ActionDescriptor($"{idPrefix}.{(string.IsNullOrEmpty(o.Value) ? "default" : o.Value)}", o.Label, command, o.Value)).ToList();

    // ---------------------------------------------------------------- model synchronisation

    /// <summary>Updates in-memory coordinates during a drag.</summary>
    public void UpdatePositionFromDrag(double x, double y, DateTimeOffset now)
    {
        _model.MoveTo(x, y, now);
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
    }

    /// <summary>Updates position and size together during an 8-direction resize.</summary>
    public void UpdateBoundsFromResize(double x, double y, double width, double height, DateTimeOffset now)
    {
        _model.MoveTo(x, y, now);
        _model.Resize(width, height, now);
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
    }

    /// <summary>Updates the size during a corner resize.</summary>
    public void UpdateSizeFromResize(double width, double height, DateTimeOffset now)
    {
        _model.Resize(width, height, now);
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
    }

    /// <summary>Replaces the model with an updated entity (same id) and refreshes everything.</summary>
    public void RefreshFromModel(CanvasItem updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        _model = updated;
        RefreshFromModel();
        if (LoadsThumbnail && ThumbnailSource is null && ImageLoadError is null)
        {
            StartThumbnailLoad();
        }
    }

    /// <summary>Re-reads every observable property from <see cref="Model"/> after it was mutated.</summary>
    public void RefreshFromModel()
    {
        X = _model.Bounds.X;
        Y = _model.Bounds.Y;
        Width = _model.Bounds.Width;
        Height = _model.Bounds.Height;
        ZIndex = _model.ZIndex;
        Title = _model.Title;
        if (!IsEditing)
        {
            TextContent = _model.TextContent;
        }

        AccentColor = _model.AccentColor;
        SyncCommonColumnsFromModel(_model);
        LoadElementData();
        OnPropertyChanged(nameof(IsMinimal));
        OnPropertyChanged(nameof(ShowStandardHeader));
        OnPropertyChanged(nameof(ShowDirectionToggle));
        OnPropertyChanged(nameof(FoldedHeight));
        OnPropertyChanged(nameof(EffectiveHeight));
        OnPropertyChanged(nameof(StorageMode));
        OnPropertyChanged(nameof(IsExternalLinked));
        OnPropertyChanged(nameof(IsVaultManaged));
        OnPropertyChanged(nameof(ResolvedFilePath));
        OnPropertyChanged(nameof(HasFileOnDisk));
        OnPropertyChanged(nameof(CanEmbedToVault));
        OnPropertyChanged(nameof(FormattedSize));
        OnPropertyChanged(nameof(FormattedDuration));
        OnPropertyChanged(nameof(CanOptimizeImage));
        OnPropertyChanged(nameof(CanProcessAudio));
        OnPropertyChanged(nameof(CanTranscribeWithIdrak));
        OnPropertyChanged(nameof(CanOcrWithIdrak));
        OnModelRefreshed();
    }

    /// <summary>Called at the end of <see cref="RefreshFromModel()"/> for element-specific notifications.</summary>
    protected virtual void OnModelRefreshed()
    {
    }

    private void SyncCommonColumnsFromModel(CanvasItem source)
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
        ApplyMetadata(CardMetadata.Parse(source.Metadata));
    }

    private void OnColoursChanged()
    {
        OnPropertyChanged(nameof(EffectiveTextColor));
        OnPropertyChanged(nameof(HasEffectiveTextColor));
    }

    private static System.Windows.TextAlignment MapTextAlignment(ItemTextAlignment alignment) =>
        alignment switch
        {
            ItemTextAlignment.Center => System.Windows.TextAlignment.Center,
            ItemTextAlignment.Right => System.Windows.TextAlignment.Right,
            ItemTextAlignment.Justify => System.Windows.TextAlignment.Justify,
            _ => System.Windows.TextAlignment.Left
        };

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

    protected static bool ContainsCodeSyntax(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return text.Contains("=>", StringComparison.Ordinal) ||
               text.Contains("()", StringComparison.Ordinal) ||
               (text.Contains('{') && text.Contains('}')) ||
               text.Contains("function ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("return ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("def ", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("public ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Releases element resources (players, timers); always call base.</summary>
    protected virtual void OnDisposing()
    {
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
        OnDisposing();
        GC.SuppressFinalize(this);
    }
}
