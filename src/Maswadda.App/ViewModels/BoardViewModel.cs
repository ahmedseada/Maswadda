using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Manages the active scratchpad board's items, mind-map connections, pan/zoom viewport,
/// marquee/multi selection, connect mode, and contextual toolset actions.
/// </summary>
public sealed partial class BoardViewModel : ObservableObject, IElementHost, IDisposable
{
    public const double GridSnapStep = 20.0;

    private readonly BoardWorkspaceService _workspace;
    private readonly ItemCaptureService _capture;
    private readonly SpatialSelectionService _selectionService;
    private readonly IVaultStorageService _vault;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly IDateTimeProvider _clock;
    private readonly ISettingsService _settings;
    private readonly IOperationTracker _operations;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly QuickPreviewViewModel _preview;
    private readonly ILogger<BoardViewModel> _logger;
    private readonly IDialogService? _dialogService;
    private readonly IAiTextAssistant? _textAssistant;
    private readonly IAudioTranscriptionPort? _audioTranscription;
    private readonly IVisionOcrPort? _visionOcr;
    private readonly IBulletSuggestionPort? _bulletSuggestion;
    private readonly IFillInTheMiddlePort? _fimPort;
    private readonly ICardLanguagePort? _cardLanguage;
    private readonly ITokenCounterPort? _tokenCounter;
    private readonly ICardClassifierPort? _cardClassifier;
    private readonly IVaultImageCompactorPort? _imageCompactor;
    private readonly IAudioProcessingPort? _audioProcessing;
    private readonly ICodeSyntaxVerifierPort? _codeSyntaxVerifier;
    private readonly ISpatialConversationPort? _spatialConversation;
    private readonly ISpatialVisionWorkflowPort? _spatialVision;
    private readonly ISpatialAudioWorkflowPort? _spatialAudio;
    private readonly IBatchEnrichmentQueuePort? _batchEnrichment;

    private TokenBudgetEstimate _selectionTokenBudget = new(0, TokenBudgetEstimator.DefaultContextLimit, false, null);

    private Board? _activeBoard;
    private double _panX;
    private double _panY;
    private double _zoom = 1.0;
    private bool _isGridSnapEnabled;
    private bool _boardShowCodeLineNumbers = true;
    private string _canvasBackgroundStyle = "Doodle";
    private bool _isConnectMode;
    private CanvasItemViewModel? _pendingConnectionSource;
    private CanvasItemViewModel? _primarySelectedItem;
    private ConnectionViewModel? _selectedConnection;
    private CancellationTokenSource? _viewportSaveCts;
    private PendingViewportSave? _pendingViewportSave;
    private double _viewportWidth = 1100;
    private double _viewportHeight = 720;
    private int _disposed;
    private readonly Dictionary<Guid, CanvasChangeSet> _quickNoteSteps = [];

    public BoardViewModel(
        BoardWorkspaceService workspace,
        ItemCaptureService capture,
        SpatialSelectionService selectionService,
        IVaultStorageService vault,
        IShellLauncherPort shellLauncher,
        IDateTimeProvider clock,
        ISettingsService settings,
        IOperationTracker operations,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        QuickPreviewViewModel preview,
        ILogger<BoardViewModel> logger,
        IDialogService? dialogService = null,
        IAiTextAssistant? textAssistant = null,
        IAudioTranscriptionPort? audioTranscription = null,
        IVisionOcrPort? visionOcr = null,
        IBulletSuggestionPort? bulletSuggestion = null,
        IFillInTheMiddlePort? fimPort = null,
        ICardLanguagePort? cardLanguage = null,
        ITokenCounterPort? tokenCounter = null,
        ICardClassifierPort? cardClassifier = null,
        IVaultImageCompactorPort? imageCompactor = null,
        IAudioProcessingPort? audioProcessing = null,
        ICodeSyntaxVerifierPort? codeSyntaxVerifier = null,
        ISpatialConversationPort? spatialConversation = null,
        ISpatialVisionWorkflowPort? spatialVision = null,
        ISpatialAudioWorkflowPort? spatialAudio = null,
        IBatchEnrichmentQueuePort? batchEnrichment = null,
        IServiceProvider? appServices = null,
        IAiFeatureReadinessPort? aiReadiness = null,
        ElementTools? elementTools = null,
        ILinkPreviewService? linkPreviews = null,
        IJsonRepairPort? jsonRepair = null,
        ITemplateRenderPort? templateRenderer = null,
        ICardGraphRewriter? cardGraph = null,
        ICanvasChangeHistory? history = null,
        IClipboardPort? clipboard = null,
        IBidiTextPort? bidi = null,
        ITextCleanerPort? cleaner = null)
    {
        AiActions = new AiActionReadiness(aiReadiness);
        _workspace = workspace;
        _capture = capture;
        _selectionService = selectionService;
        _vault = vault;
        _shellLauncher = shellLauncher;
        _clock = clock;
        _settings = settings;
        _operations = operations;
        _deliveryBus = deliveryBus;
        AnswerPreviews = new AnswerPreviewsViewModel(deliveryBus);
        _notifications = notifications;
        _preview = preview;
        _logger = logger;
        _dialogService = dialogService;
        _textAssistant = textAssistant;
        _audioTranscription = audioTranscription;
        _visionOcr = visionOcr;
        _bulletSuggestion = bulletSuggestion;
        _fimPort = fimPort;
        _cardLanguage = cardLanguage;
        _tokenCounter = tokenCounter;
        if (_tokenCounter is not null)
        {
            _tokenCounter.EstimatesChanged += OnTokenEstimatesChanged;
        }

        _cardClassifier = cardClassifier;
        _imageCompactor = imageCompactor;
        _audioProcessing = audioProcessing;
        _codeSyntaxVerifier = codeSyntaxVerifier;
        _spatialConversation = spatialConversation;
        _spatialVision = spatialVision;
        _spatialAudio = spatialAudio;
        _batchEnrichment = batchEnrichment;
        AppServices = appServices;
        _elementTools = elementTools;
        LinkPreviews = linkPreviews;
        JsonRepair = jsonRepair;
        TemplateRenderer = templateRenderer;

        if (_batchEnrichment is not null)
        {
            _batchEnrichment.ItemEnriched += OnBatchItemEnriched;
        }

        _boardShowCodeLineNumbers = settings.Current.DefaultShowCodeLineNumbers;
        _settings.SettingsChanged += OnSettingsChanged;

        ToggleGridSnapCommand = new AsyncRelayCommand(ToggleGridSnapAsync, onError: ex => ReportFault("Toggle Grid Snap", ex));
        SetCanvasBackgroundStyleCommand = new AsyncRelayCommand<string>(SetCanvasBackgroundStyleAsync, onError: ex => ReportFault("Switch Canvas Background", ex));
        ToggleConnectModeCommand = new RelayCommand(ToggleConnectMode, onError: ex => ReportFault("Connect Mode", ex));
        ZoomInCommand = new RelayCommand(ZoomIn, onError: ex => ReportFault("Zoom In", ex));
        ZoomOutCommand = new RelayCommand(ZoomOut, onError: ex => ReportFault("Zoom Out", ex));
        ResetZoomCommand = new RelayCommand(ResetZoom, onError: ex => ReportFault("Reset Zoom", ex));
        FitToContentCommand = new RelayCommand(FitToContent, onError: ex => ReportFault("Fit Pad", ex));
        var fitSelection = new RelayCommand(FitSelection, () => HasSelection, ex => ReportFault("Fit Selection", ex));
        FitSelectionCommand = fitSelection;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HasSelection))
            {
                fitSelection.NotifyCanExecuteChanged();
            }
        };
        SelectAllCommand = new RelayCommand(SelectAll, onError: ex => ReportFault("Select All", ex));
        DeleteSelectedCommand = new AsyncRelayCommand(DeleteSelectedAsync, () => HasSelection || SelectedConnection is not null, ex => ReportFault("Delete Selection", ex));
        DeleteConnectionCommand = new AsyncRelayCommand(p => p is ConnectionViewModel c ? DeleteConnectionAsync(c) : Task.CompletedTask, onError: ex => ReportFault("Delete Connection", ex));

        // Contextual toolset commands for PrimarySelectedItem
        PreviewPrimaryCommand = new RelayCommand(PreviewPrimary, () => PrimarySelectedItem?.CanPreviewInApp ?? false, ex => ReportFault("Preview Item", ex));
        EditPrimaryCommand = new RelayCommand(StartEditingPrimary, () => PrimaryEditAction() is not null, ex => ReportFault("Edit Item", ex));
        RenamePrimaryCommand = new RelayCommand(StartRenamingPrimary, () => PrimarySelectedItem is not null, ex => ReportFault("Rename Item", ex));
        BeginRenameItemCommand = new RelayCommand<CanvasItemViewModel>(BeginRenameItem, onError: ex => ReportFault("Rename Card", ex));
        CommitRenameItemCommand = new AsyncRelayCommand<CanvasItemViewModel>(CommitRenameItemAsync, onError: ex => ReportFault("Rename Card", ex), allowReentrancy: true);
        CancelRenameItemCommand = new RelayCommand<CanvasItemViewModel>(CancelRenameItem, onError: ex => ReportFault("Rename Card", ex));
        OpenPrimaryExternalCommand = new RelayCommand(OpenPrimaryExternal, () => PrimarySelectedItem is not null && (PrimarySelectedItem.HasFileOnDisk || PrimarySelectedItem.CanOpenLink), ex => ReportFault("Open External", ex));
        RevealPrimaryCommand = new RelayCommand(RevealPrimaryInExplorer, () => PrimarySelectedItem?.HasFileOnDisk ?? false, ex => ReportFault("Reveal in Explorer", ex));
        EmbedPrimaryCommand = new AsyncRelayCommand(EmbedPrimaryToVaultAsync, () => PrimarySelectedItem?.CanEmbedToVault ?? false, ex => ReportFault("Embed to Vault", ex));
        BringPrimaryToFrontCommand = new AsyncRelayCommand(BringPrimaryToFrontAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Bring To Front", ex));
        SendPrimaryToBackCommand = new AsyncRelayCommand(SendPrimaryToBackAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Send To Back", ex));
        SetAccentColorCommand = new AsyncRelayCommand(p => SetAccentColorAsync(p as string), _ => PrimarySelectedItem is not null, ex => ReportFault("Set Accent Color", ex));
        SetPrimaryAlignmentCommand = new AsyncRelayCommand<string>(SetPrimaryAlignmentAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Alignment", ex));
        SetPrimaryFontFamilyCommand = new AsyncRelayCommand<string>(SetPrimaryFontFamilyAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Font Family", ex));
        SetPrimaryFontSizeCommand = new AsyncRelayCommand<string>(SetPrimaryFontSizeAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Font Size", ex));
        TogglePrimaryBoldCommand = new AsyncRelayCommand(TogglePrimaryBoldAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Toggle Bold", ex));
        TogglePrimaryItalicCommand = new AsyncRelayCommand(TogglePrimaryItalicAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Toggle Italic", ex));
        SetPrimaryTextColorCommand = new AsyncRelayCommand<string>(SetPrimaryTextColorAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Text Color", ex));
        SetPrimaryBackgroundColorCommand = new AsyncRelayCommand<string>(SetPrimaryBackgroundColorAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Background Color", ex));
        SetPrimaryBorderColorCommand = new AsyncRelayCommand<string>(SetPrimaryBorderColorAsync, _ => PrimarySelectedItem is not null, ex => ReportFault("Set Border Color", ex));
        TogglePrimaryFoldCommand = new AsyncRelayCommand(TogglePrimaryFoldAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Fold Card", ex));
        ToggleItemFoldCommand = new AsyncRelayCommand<CanvasItemViewModel>(ToggleItemFoldAsync, onError: ex => ReportFault("Fold Card", ex));
        FoldAllCommand = new AsyncRelayCommand(() => SetAllCollapsedAsync(true), onError: ex => ReportFault("Fold All", ex));
        UnfoldAllCommand = new AsyncRelayCommand(() => SetAllCollapsedAsync(false), onError: ex => ReportFault("Unfold All", ex));
        TogglePrimaryTaskCommand = new AsyncRelayCommand(TogglePrimaryTaskAsync, () => PrimarySelectedItem is not null, ex => ReportFault("Mark as Task", ex));
        ToggleItemTaskDoneCommand = new AsyncRelayCommand<CanvasItemViewModel>(ToggleItemTaskDoneAsync, onError: ex => ReportFault("Complete Task", ex));
        SetPrimaryCodeLanguageCommand = new AsyncRelayCommand<string>(SetPrimaryCodeLanguageAsync, _ => PrimarySelectedItem?.IsCodeCard ?? false, ex => ReportFault("Set Code Language", ex));
        SetPrimaryCodeLineNumbersOverrideCommand = new AsyncRelayCommand<string>(SetPrimaryCodeLineNumbersOverrideAsync, _ => PrimarySelectedItem?.IsCodeCard ?? false, ex => ReportFault("Toggle Card Line Numbers", ex));
        SetPrimaryBulletMarkerCommand = new AsyncRelayCommand<string>(SetPrimaryBulletMarkerAsync, _ => PrimarySelectedItem?.IsBulletListCard ?? false, ex => ReportFault("Set Bullet Marker", ex));
        OpenPortalCommand = new RelayCommand<CanvasItemViewModel>(OpenPortal, onError: ex => ReportFault("Open Nested Pad", ex));
        StartConnectFromPrimaryCommand = new RelayCommand(StartConnectFromPrimary, () => PrimarySelectedItem is not null, ex => ReportFault("Start Link", ex));
        TogglePrimaryDirectionCommand = new RelayCommand(() => PrimarySelectedItem?.ToggleDirection(), () => PrimarySelectedItem is not null, ex => ReportFault("Toggle RTL/LTR", ex));
        TogglePrimaryMinimalCommand = new AsyncRelayCommand(TogglePrimaryMinimalAsync, () => PrimarySelectedItem?.SupportsMinimal ?? false, ex => ReportFault("Toggle Minimal Card", ex));
        ToggleSelectedFramelessCommand = new AsyncRelayCommand(ToggleSelectedFramelessAsync, () => HasSelection, ex => ReportFault("Frameless Card", ex));
        TranscribePrimaryAudioCommand = new AsyncRelayCommand(TranscribePrimaryAudioAsync, () => PrimarySelectedItem?.CanTranscribeWithIdrak ?? false, ex => ReportFault("Idrak Transcription", ex));
        OcrPrimaryItemCommand = new AsyncRelayCommand(OcrPrimaryItemAsync, () => PrimarySelectedItem?.CanOcrWithIdrak ?? false, ex => ReportFault("Idrak OCR", ex));
        SummarizePrimaryTextCommand = new AsyncRelayCommand(SummarizePrimaryTextAsync, () => PrimarySelectedItem?.IsTextCard ?? false, ex => ReportFault("Idrak Summarize", ex));
        SuggestBulletsForPrimaryCommand = new AsyncRelayCommand(SuggestBulletsForPrimaryAsync, () => PrimarySelectedItem?.IsTextCard ?? false, ex => ReportFault("Idrak Bullet Suggest", ex));
        FimCompletePrimaryCommand = new AsyncRelayCommand(FimCompletePrimaryAsync, () => PrimarySelectedItem is not null && (PrimarySelectedItem.IsTextCard || PrimarySelectedItem.IsCodeCard), ex => ReportFault("Idrak FIM Complete", ex));
        TranslatePrimaryCardCommand = new AsyncRelayCommand<string>(TranslatePrimaryCardAsync, _ => PrimarySelectedItem?.IsTextCard ?? false, ex => ReportFault("Idrak Translate", ex));
        AutoTitlePrimaryCardCommand = new AsyncRelayCommand(AutoTitlePrimaryCardAsync, () => PrimarySelectedItem is not null && (PrimarySelectedItem.IsTextCard || PrimarySelectedItem.IsCodeCard), ex => ReportFault("Idrak Auto-Title", ex));
        RewritePrimaryAsCommand = new AsyncRelayCommand<string>(RewritePrimaryAsAsync, _ => PrimarySelectedItem?.IsTextCard ?? false, ex => ReportFault("Idrak Rewrite Preset", ex));
        AutoClassifySelectedCommand = new AsyncRelayCommand(AutoClassifySelectedAsync, () => HasSelection, ex => ReportFault("Idrak Auto-Classify", ex));
        CompactPrimaryImageCommand = new AsyncRelayCommand(CompactPrimaryImageAsync, () => PrimarySelectedItem?.CanOptimizeImage ?? false, ex => ReportFault("Optimize Vault Image", ex));
        CleanPrimaryAudioCommand = new AsyncRelayCommand(CleanPrimaryAudioAsync, () => PrimarySelectedItem?.CanProcessAudio ?? false, ex => ReportFault("Clean Audio", ex));
        ExportPrimaryAudioAsMp3Command = new AsyncRelayCommand(ExportPrimaryAudioAsMp3Async, () => PrimarySelectedItem?.CanProcessAudio ?? false, ex => ReportFault("Export Audio MP3", ex));
        VerifyPrimaryCodeSyntaxCommand = new RelayCommand(VerifyPrimaryCodeSyntax, () => PrimarySelectedItem is CodeElementViewModel { CanCheckSyntax: true }, ex => ReportFault("Check Syntax", ex));

        // Level 2 Spatial Canvas Workflows
        BranchConversationFromPrimaryCommand = new AsyncRelayCommand(() => PrimarySelectedItem is not null ? BranchConversationAsync(PrimarySelectedItem) : Task.CompletedTask, () => PrimarySelectedItem is not null, ex => ReportFault("Branch Conversation", ex));
        RectifyPrimaryImageCommand = new AsyncRelayCommand(RectifyPrimaryImageAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Deskew Image", ex));
        IsolatePrimaryInkCommand = new AsyncRelayCommand(IsolatePrimaryInkAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Isolate Ink", ex));
        SplitPrimaryImageRegionsCommand = new AsyncRelayCommand(SplitPrimaryImageRegionsAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Split UI Regions", ex));
        CutoutPrimarySubjectCommand = new AsyncRelayCommand(CutoutPrimarySubjectAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Cutout Subject", ex));
        ClassifyPrimaryImageGridCommand = new AsyncRelayCommand(ClassifyPrimaryImageGridAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Classify Grid", ex));
        ApplyPrimaryImagePaletteCommand = new AsyncRelayCommand(ApplyPrimaryImagePaletteAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Apply Palette Harmony", ex));
        NormalizePrimaryScanCommand = new AsyncRelayCommand(NormalizePrimaryScanAsync, () => PrimarySelectedItem?.IsImageCard ?? false, ex => ReportFault("Normalize Scan", ex));
        SplitPrimaryAudioBySilenceCommand = new AsyncRelayCommand(SplitPrimaryAudioBySilenceAsync, () => PrimarySelectedItem?.CanProcessAudio ?? false, ex => ReportFault("Split Audio by Silence", ex));
        SynthesizeSpeechFromPrimaryCommand = new AsyncRelayCommand(SynthesizeSpeechFromPrimaryAsync, () => PrimarySelectedItem is not null && (PrimarySelectedItem.IsTextCard || PrimarySelectedItem.IsCodeCard), ex => ReportFault("Neural TTS", ex));
        BatchEnrichSelectedCommand = new RelayCommand(BatchEnrichSelected, () => HasSelection, ex => ReportFault("Batch Enrich", ex));
        InitializeEditCommands();
        AttachClipboard(clipboard, bidi);
        _cleaner = cleaner;
        AttachHistory(cardGraph, history);
    }

    /// <summary>
    /// Page previews for Link cards (title, description, favicon, image; cached in the vault). Link cards fetch only when
    /// the user creates a link, edits its URL or presses Refresh. Null when unavailable (tests).
    /// </summary>
    public ILinkPreviewService? LinkPreviews { get; }

    /// <summary>"Repair JSON" on Code cards with language json (G's model-free repair); null when unavailable.</summary>
    public IJsonRepairPort? JsonRepair { get; }

    /// <summary>Jinja "Template mode" on Code cards (G's renderer); null when unavailable.</summary>
    public ITemplateRenderPort? TemplateRenderer { get; }

    public event EventHandler? ViewportChanged;
    public event EventHandler? CanvasBackgroundChanged;
    public event EventHandler<Guid>? NavigateToBoardRequested;


    public ObservableCollection<CanvasItemViewModel> Items { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];

    public ICommand ToggleGridSnapCommand { get; }
    public ICommand SetCanvasBackgroundStyleCommand { get; }
    public ICommand ToggleConnectModeCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand ResetZoomCommand { get; }
    /// <summary>Fit Pad: every card in view.</summary>
    public ICommand FitToContentCommand { get; }

    /// <summary>Fit Selection: the selected cards in view.</summary>
    public ICommand FitSelectionCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand DeleteConnectionCommand { get; }

    public ICommand PreviewPrimaryCommand { get; }
    public ICommand EditPrimaryCommand { get; }
    public ICommand RenamePrimaryCommand { get; }

    /// <summary>Card-title inline rename (double-click / Enter / Escape), driven by the shared InlineRename behaviour.</summary>
    public ICommand BeginRenameItemCommand { get; }
    public ICommand CommitRenameItemCommand { get; }
    public ICommand CancelRenameItemCommand { get; }
    public ICommand OpenPrimaryExternalCommand { get; }
    public ICommand RevealPrimaryCommand { get; }
    public ICommand EmbedPrimaryCommand { get; }
    public ICommand BringPrimaryToFrontCommand { get; }
    public ICommand SendPrimaryToBackCommand { get; }
    public ICommand SetAccentColorCommand { get; }
    public ICommand SetPrimaryAlignmentCommand { get; }
    public ICommand SetPrimaryFontFamilyCommand { get; }
    public ICommand SetPrimaryFontSizeCommand { get; }
    public ICommand TogglePrimaryBoldCommand { get; }
    public ICommand TogglePrimaryItalicCommand { get; }
    public ICommand SetPrimaryTextColorCommand { get; }
    public ICommand SetPrimaryBackgroundColorCommand { get; }
    public ICommand SetPrimaryBorderColorCommand { get; }
    public ICommand TogglePrimaryFoldCommand { get; }
    public ICommand ToggleItemFoldCommand { get; }
    public ICommand FoldAllCommand { get; }
    public ICommand UnfoldAllCommand { get; }
    public ICommand TogglePrimaryTaskCommand { get; }
    public ICommand ToggleItemTaskDoneCommand { get; }
    public ICommand SetPrimaryCodeLanguageCommand { get; }
    public ICommand SetPrimaryCodeLineNumbersOverrideCommand { get; }
    public ICommand SetPrimaryBulletMarkerCommand { get; }
    public ICommand OpenPortalCommand { get; }
    public ICommand StartConnectFromPrimaryCommand { get; }
    public ICommand TogglePrimaryDirectionCommand { get; }
    public ICommand TogglePrimaryMinimalCommand { get; }

    /// <summary>Toggles the per-card "Frame" property (Standard | Frameless) on every selected card (Ctrl+Shift+B).</summary>
    public ICommand ToggleSelectedFramelessCommand { get; }
    public ICommand TranscribePrimaryAudioCommand { get; }
    public ICommand OcrPrimaryItemCommand { get; }
    /// <summary>The AI answers being written now (summary, translation, rewrite, thread reply).</summary>
    public AnswerPreviewsViewModel AnswerPreviews { get; }

    private RelatedCards.LinkSuggestionsViewModel? _linkSuggestions;

    /// <summary>The suggested links drawn on the pad (set by the feature; null when it is not registered).</summary>
    public RelatedCards.LinkSuggestionsViewModel? LinkSuggestions
    {
        get => _linkSuggestions;
        internal set => SetProperty(ref _linkSuggestions, value);
    }

    public ICommand SummarizePrimaryTextCommand { get; }
    public ICommand SuggestBulletsForPrimaryCommand { get; }
    public ICommand FimCompletePrimaryCommand { get; }
    public ICommand TranslatePrimaryCardCommand { get; }
    public ICommand AutoTitlePrimaryCardCommand { get; }
    public ICommand RewritePrimaryAsCommand { get; }
    public ICommand AutoClassifySelectedCommand { get; }
    public ICommand CompactPrimaryImageCommand { get; }
    public ICommand CleanPrimaryAudioCommand { get; }
    public ICommand ExportPrimaryAudioAsMp3Command { get; }
    public ICommand VerifyPrimaryCodeSyntaxCommand { get; }
    public ICommand BranchConversationFromPrimaryCommand { get; }
    public ICommand RectifyPrimaryImageCommand { get; }
    public ICommand IsolatePrimaryInkCommand { get; }
    public ICommand SplitPrimaryImageRegionsCommand { get; }
    public ICommand CutoutPrimarySubjectCommand { get; }
    public ICommand ClassifyPrimaryImageGridCommand { get; }
    public ICommand ApplyPrimaryImagePaletteCommand { get; }
    public ICommand NormalizePrimaryScanCommand { get; }
    public ICommand SplitPrimaryAudioBySilenceCommand { get; }
    public ICommand SynthesizeSpeechFromPrimaryCommand { get; }
    public ICommand BatchEnrichSelectedCommand { get; }

    public Board? ActiveBoard
    {
        get => _activeBoard;
        private set
        {
            if (SetProperty(ref _activeBoard, value))
            {
                OnPropertyChanged(nameof(BoardTitle));
                OnPropertyChanged(nameof(HasActiveBoard));
                OnPropertyChanged(nameof(ProjectFolder));
            }
        }
    }

    public string BoardTitle => ActiveBoard?.Title ?? "Maswadda";
    public bool HasActiveBoard => ActiveBoard is not null;

    public double PanX
    {
        get => _panX;
        private set => SetProperty(ref _panX, value);
    }

    public double PanY
    {
        get => _panY;
        private set => SetProperty(ref _panY, value);
    }

    public double Zoom
    {
        get => _zoom;
        private set
        {
            if (SetProperty(ref _zoom, value))
            {
                OnPropertyChanged(nameof(ZoomPercentageText));
            }
        }
    }

    public string ZoomPercentageText => $"{Math.Round(Zoom * 100)}%";

    public bool IsGridSnapEnabled
    {
        get => _isGridSnapEnabled;
        private set => SetProperty(ref _isGridSnapEnabled, value);
    }

    /// <summary>App-wide default for code line numbers (Settings > Elements); cards can still override it.</summary>
    public bool BoardShowCodeLineNumbers
    {
        get => _boardShowCodeLineNumbers;
        private set
        {
            if (SetProperty(ref _boardShowCodeLineNumbers, value))
            {
                ElementBoardSettings settings = CurrentElementSettings;
                foreach (CanvasItemViewModel item in Items)
                {
                    item.ApplyBoardSettings(settings);
                }
            }
        }
    }

    public string CanvasBackgroundStyle
    {
        get => _canvasBackgroundStyle;
        private set
        {
            if (SetProperty(ref _canvasBackgroundStyle, value))
            {
                CanvasBackgroundChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Tasks on this pad under the app's one rule (cards marked as tasks plus Task List rows; see TaskCountService).</summary>
    public int TotalTasksCount => CurrentTaskCount.Total;
    public int FinishedTasksCount => CurrentTaskCount.Done;

    private PadTaskCount CurrentTaskCount => TaskCountService.Count(ActiveBoard?.Id ?? Guid.Empty, Items.Select(i => i.Model));

    /// <summary>The shared task count (set by DI); the open pad's live numbers are pushed into it.</summary>
    public TaskCountService? TaskCounts { get; set; }
    public bool HasTasks => TotalTasksCount > 0;
    public double TaskCompletionPercent => TotalTasksCount == 0 ? 0 : (FinishedTasksCount * 100.0 / TotalTasksCount);
    public string TasksDashboardSummary => TotalTasksCount == 0 ? "0 / 0 Tasks" : $"{FinishedTasksCount} / {TotalTasksCount} Tasks";
    public IReadOnlyList<CanvasItemViewModel> TaskDashboardItems => Items.Where(i => i.IsTask).OrderBy(i => i.IsTaskDone).ThenBy(i => i.Title).ToList();

    public bool IsConnectMode
    {
        get => _isConnectMode;
        private set
        {
            if (SetProperty(ref _isConnectMode, value))
            {
                OnPropertyChanged(nameof(ConnectHintText));
            }
        }
    }

    public CanvasItemViewModel? PendingConnectionSource
    {
        get => _pendingConnectionSource;
        private set
        {
            if (SetProperty(ref _pendingConnectionSource, value))
            {
                OnPropertyChanged(nameof(ConnectHintText));
            }
        }
    }

    public string ConnectHintText => !IsConnectMode
        ? string.Empty
        : PendingConnectionSource is null
            ? "Connect Mode: Click a source card, then click a target card (Esc to cancel)"
            : $"Connect Mode: Linking \"{PendingConnectionSource.Title}\" → click target card (Esc to cancel)";

    public CanvasItemViewModel? PrimarySelectedItem
    {
        get => _primarySelectedItem;
        private set
        {
            if (SetProperty(ref _primarySelectedItem, value))
            {
                OnPropertyChanged(nameof(HasPrimarySelection));
                RefreshSelectionCommandStates();
            }
        }
    }

    public ConnectionViewModel? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            if (_selectedConnection is not null)
            {
                _selectedConnection.IsSelected = false;
            }

            if (SetProperty(ref _selectedConnection, value))
            {
                if (_selectedConnection is not null)
                {
                    _selectedConnection.IsSelected = true;
                }

                ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasPrimarySelection => PrimarySelectedItem is not null;
    public bool HasSelection => Items.Any(i => i.IsSelected);
    public bool IsEmptyBoard => Items.Count == 0;

    // L1.06: Live Selection Token-Budget & Context Fit Pill
    public int SelectionTokenCount => _selectionTokenBudget.TokenCount;
    public int SelectionTokenLimit => _selectionTokenBudget.ContextLimit;
    public bool HasSelectionTokens => SelectionTokenCount > 0;
    public bool IsSelectionNearTokenLimit => _selectionTokenBudget.IsNearLimit;
    public bool IsSelectionOverTokenBudget => _selectionTokenBudget.IsOverLimit;
    public string SelectionTokenBadgeText
    {
        get
        {
            if (SelectionTokenCount <= 0)
            {
                return "0 tok";
            }

            string prefix = _selectionTokenBudget.IsExactTokenizer ? string.Empty : "~";
            return _selectionTokenBudget.ContextLimit > 0
                ? $"{prefix}{SelectionTokenCount} / {_selectionTokenBudget.ContextLimit} tok"
                : $"{prefix}{SelectionTokenCount} tok";
        }
    }

    public string SelectionTokenTooltip
    {
        get
        {
            string source = _selectionTokenBudget.IsExactTokenizer
                ? $"Exact tokenizer ({_selectionTokenBudget.ModelName ?? "Idrak"})"
                : "Estimated token budget";
            return _selectionTokenBudget.IsOverLimit
                ? $"{source}: selection exceeds context limit ({SelectionTokenCount} > {SelectionTokenLimit}). Consider summarizing or selecting fewer cards."
                : $"{source}: {SelectionTokenCount} of {SelectionTokenLimit} tokens ({_selectionTokenBudget.UsageRatio:P0}).";
        }
    }

    public IReadOnlyList<CanvasItemViewModel> GetSelectedItems() =>
        Items.Where(i => i.IsSelected).ToList();

    public int GetNextZIndex() =>
        Items.Count == 0 ? 1 : Items.Max(i => i.ZIndex) + 1;

    public void UpdateViewportSize(double width, double height)
    {
        if (double.IsFinite(width) && width > 50)
        {
            _viewportWidth = width;
        }

        if (double.IsFinite(height) && height > 50)
        {
            _viewportHeight = height;
        }
    }

    public Point GetViewportCenterWorld()
    {
        double safeZoom = Math.Max(ViewportState.MinZoom, Zoom);
        return new Point(
            ((_viewportWidth / 2.0) - PanX) / safeZoom,
            ((_viewportHeight / 2.0) - PanY) / safeZoom);
    }

    public double ActiveGridSize => Math.Clamp(_settings.Current.GridSize, 8.0, 96.0);
    public double ActiveZoomStep => Math.Clamp(_settings.Current.ZoomStep, 0.05, 0.50);
    public bool OpenPreviewOnDoubleClick => _settings.Current.OpenPreviewOnDoubleClick;

    public double SnapCoordinate(double value)
    {
        double step = ActiveGridSize;
        return IsGridSnapEnabled ? Math.Round(value / step) * step : value;
    }

    public void LoadSnapshot(BoardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        FlushPendingViewportSave();
        ClearItemsAndConnections();

        ActiveBoard = snapshot.Board;
        if (_history is not null)
        {
            _history.ActivePadId = snapshot.Board.Id;
        }

        // New pads get the "snap" default when created (BoardWorkspaceService), so the stored flag is the truth here.
        IsGridSnapEnabled = snapshot.Board.IsGridSnapEnabled;
        BoardShowCodeLineNumbers = _settings.Current.DefaultShowCodeLineNumbers;
        CanvasBackgroundStyle = string.IsNullOrWhiteSpace(snapshot.Board.CanvasBackgroundStyle) ? "Doodle" : snapshot.Board.CanvasBackgroundStyle!;
        ApplyViewport(snapshot.Board.Viewport.PanX, snapshot.Board.Viewport.PanY, snapshot.Board.Viewport.Zoom, persist: false);

        var itemLookup = new Dictionary<Guid, CanvasItemViewModel>(snapshot.Items.Count);
        foreach (CanvasItem entity in snapshot.Items.OrderBy(i => i.ZIndex))
        {
            CanvasItemViewModel vm = CreateItemViewModel(entity);
            Items.Add(vm);
            itemLookup[entity.Id] = vm;
        }

        foreach (CanvasConnection conn in snapshot.Connections)
        {
            if (itemLookup.TryGetValue(conn.SourceItemId, out CanvasItemViewModel? src) &&
                itemLookup.TryGetValue(conn.TargetItemId, out CanvasItemViewModel? tgt))
            {
                Connections.Add(new ConnectionViewModel(conn, src, tgt));
            }
        }

        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        ClearSelection();

        // Portal cards follow pads renamed while this pad was closed.
        if (BoardTitleResolver is not null && Items.Any(i => i is BoardPortalElementViewModel))
        {
            _ = RunGuardedAsync("Portal Titles", RefreshPortalTitlesAsync);
        }
    }

    /// <summary>Clears the canvas when no pad is open (every tab was closed); the pad itself is untouched.</summary>
    public void Unload()
    {
        FlushPendingViewportSave();
        ClearItemsAndConnections();
        ActiveBoard = null;
        if (_history is not null)
        {
            _history.ActivePadId = null;
        }

        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        ClearSelection();
    }

    public void SelectItem(CanvasItemViewModel item, bool additive)
    {
        ArgumentNullException.ThrowIfNull(item);
        SelectedConnection = null;

        if (!additive)
        {
            foreach (CanvasItemViewModel existing in Items)
            {
                if (!ReferenceEquals(existing, item))
                {
                    existing.IsSelected = false;
                    existing.IsEditing = false;
                }
            }

            item.IsSelected = true;
            PrimarySelectedItem = item;
        }
        else
        {
            item.IsSelected = !item.IsSelected;
            if (!item.IsSelected)
            {
                item.IsEditing = false;
            }

            PrimarySelectedItem = item.IsSelected
                ? item
                : Items.LastOrDefault(i => i.IsSelected);
        }

        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoClassifySelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }

    public void SelectItemsInMarquee(CanvasRect marqueeWorld, bool additive)
    {
        SelectedConnection = null;
        // Hit-test what is drawn: folded cards only occupy their header (EffectiveHeight).
        var hitIds = Items
            .Where(i => CanvasRect.Create(i.X, i.Y, i.Width, Math.Max(CanvasRect.MinHeight, i.EffectiveHeight)).Intersects(marqueeWorld))
            .Select(i => i.Id)
            .ToHashSet();

        foreach (CanvasItemViewModel vm in Items)
        {
            if (hitIds.Contains(vm.Id))
            {
                vm.IsSelected = true;
            }
            else if (!additive)
            {
                vm.IsSelected = false;
                vm.IsEditing = false;
            }
        }

        PrimarySelectedItem = Items.LastOrDefault(i => i.IsSelected);
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoClassifySelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }

    public void SelectAll()
    {
        SelectedConnection = null;
        foreach (CanvasItemViewModel vm in Items)
        {
            vm.IsSelected = true;
        }

        PrimarySelectedItem = Items.LastOrDefault();
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoClassifySelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }

    public void ClearSelection()
    {
        SelectedConnection = null;
        foreach (CanvasItemViewModel vm in Items)
        {
            vm.IsSelected = false;
            vm.IsEditing = false;
        }

        PrimarySelectedItem = null;
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoClassifySelectedCommand).NotifyCanExecuteChanged();
        RefreshSelectionTokenBudget();
    }

    public void CancelConnectMode()
    {
        IsConnectMode = false;
        PendingConnectionSource = null;
    }

    public async Task HandleConnectClickAsync(CanvasItemViewModel clickedItem)
    {
        if (ActiveBoard is null)
        {
            return;
        }

        if (PendingConnectionSource is null)
        {
            PendingConnectionSource = clickedItem;
            SelectItem(clickedItem, additive: false);
            return;
        }

        if (PendingConnectionSource.Id == clickedItem.Id)
        {
            _notifications.Publish("Link Cancelled", "Select a different card to complete the link.", ToastSeverity.Info);
            PendingConnectionSource = null;
            return;
        }

        // Prevent duplicate edge in same direction.
        bool duplicate = Connections.Any(c =>
            c.Source.Id == PendingConnectionSource.Id && c.Target.Id == clickedItem.Id);
        if (duplicate)
        {
            _notifications.Publish("Already Linked", "These two cards are already connected.", ToastSeverity.Info);
            CancelConnectMode();
            return;
        }

        CanvasConnection conn = await _capture.ConnectItemsAsync(
            ActiveBoard.Id,
            PendingConnectionSource.Id,
            clickedItem.Id);

        Connections.Add(new ConnectionViewModel(conn, PendingConnectionSource, clickedItem));
        RecordCreated("Link two cards", [], [conn]);
        CancelConnectMode();
        _notifications.Publish("Cards Linked", "Mind-map connection saved.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    public async Task SaveMovedItemsAsync(IReadOnlyList<CanvasItemViewModel> movedItems)
    {
        if (movedItems.Count == 0)
        {
            return;
        }

        try
        {
            List<CanvasItem> entities = movedItems.Select(vm => vm.Model).ToList();
            await SaveCardsAsync(entities.Count == 1 ? $"Move “{movedItems[0].Title}”" : $"Move {entities.Count} cards", entities);
        }
        catch (Exception ex)
        {
            ReportFault("Save Card Positions", ex);
        }
    }

    public async Task SaveResizedItemAsync(CanvasItemViewModel item)
    {
        try
        {
            item.Model.Resize(item.Width, item.Height, _clock.UtcNow);
            await SaveCardsAsync($"Resize “{item.Title}”", [item.Model]);
        }
        catch (Exception ex)
        {
            ReportFault("Resize Card", ex);
        }
    }

    public async Task SaveItemTextAsync(CanvasItemViewModel item)
    {
        try
        {
            bool changed = !string.Equals(item.Model.TextContent ?? string.Empty, item.TextContent ?? string.Empty, StringComparison.Ordinal);
            CanvasItem before = CanvasItemCopy.Clone(item.Model);
            item.Model.UpdateText(item.TextContent, _clock.UtcNow);
            await _capture.UpdateItemTextAsync(item.Id, item.TextContent);
            if (changed)
            {
                RecordUpdated($"Edit “{item.Title}”", [before], [CanvasItemCopy.Clone(item.Model)]);
            }
            if (item.IsSelected)
            {
                RefreshSelectionTokenBudget();
            }

            if (item.Model.ItemType == CanvasItemType.TaskList)
            {
                NotifyTaskStatsChanged();
            }
        }
        catch (Exception ex)
        {
            ReportFault("Save Note Text", ex);
        }
    }

    public async Task SaveItemTitleAsync(CanvasItemViewModel item)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(item.Title))
            {
                item.Title = item.Model.Title;
                return;
            }

            CanvasItem before = CanvasItemCopy.Clone(item.Model);
            await _capture.RenameItemAsync(item.Id, item.Title);
            item.Model.Rename(item.Title, _clock.UtcNow);
            RecordUpdated($"Rename to “{item.Title}”", [before], [CanvasItemCopy.Clone(item.Model)]);
        }
        catch (Exception ex)
        {
            ReportFault("Rename Card", ex);
        }
    }

    public async Task<CanvasItemViewModel?> CreateTextNoteWithContentAsync(
        double x,
        double y,
        string title,
        string textContent,
        bool select = true)
    {
        if (ActiveBoard is null)
        {
            return null;
        }

        double snappedX = SnapCoordinate(x);
        double snappedY = SnapCoordinate(y);
        string safeTitle = string.IsNullOrWhiteSpace(title) ? "AI Note" : title.Trim();
        CanvasItem item = await _capture.CreateTextNoteAsync(
            ActiveBoard.Id,
            snappedX,
            snappedY,
            text: textContent,
            title: safeTitle,
            zIndex: GetNextZIndex());

        CanvasItemViewModel vm = AddItemViewModel(item);
        RecordCreated($"Add “{item.Title}”", [item]);
        if (select)
        {
            SelectItem(vm, additive: false);
        }

        return vm;
    }

    public async Task<CanvasItemViewModel?> CreateTextNoteAtAsync(
        double x,
        double y,
        bool enterEditMode = true,
        bool isMinimal = false,
        string? initialText = null,
        string? title = null,
        string? fontFamily = null)
    {
        if (ActiveBoard is null)
        {
            return null;
        }

        double snappedX = SnapCoordinate(x);
        double snappedY = SnapCoordinate(y);
        ItemTextAlignment defaultAlign = _settings.Current.DefaultRtlText
            ? ItemTextAlignment.Right
            : ItemTextAlignment.Left;
        string resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title
            : isMinimal ? "Quick Text" : "Note";

        CanvasItem item = await _capture.CreateTextNoteAsync(
            ActiveBoard.Id,
            snappedX,
            snappedY,
            text: initialText ?? string.Empty,
            title: resolvedTitle,
            zIndex: GetNextZIndex(),
            isMinimal: isMinimal,
            textAlignment: defaultAlign,
            fontFamily: fontFamily,
            fontSize: DefaultNoteFontSize);

        CanvasItemViewModel vm = AddItemViewModel(item);
        if (RecordCreated(isMinimal ? "Add quick text" : $"Add “{item.Title}”", [item]) is { } step && isMinimal)
        {
            // An empty quick note is discarded when editing ends; its creation step goes with it.
            _quickNoteSteps[item.Id] = step;
        }

        if (_settings.Current.DefaultRtlText)
        {
            // The chosen direction is stored on the card, so an empty RTL note still reloads RTL (D09).
            vm.Direction = FlowDirection.RightToLeft;
        }

        SelectItem(vm, additive: false);
        vm.IsEditing = enterEditMode;
        return vm;
    }

    /// <summary>Settings > Elements "Default code language" for new Code elements (csharp when unset).</summary>
    public string DefaultCodeLanguage =>
        string.IsNullOrWhiteSpace(_settings.Current.DefaultCodeLanguage) ? "csharp" : _settings.Current.DefaultCodeLanguage;

    /// <summary>Settings > Appearance "Font size of new notes"; null keeps the card's built-in 13 pt.</summary>
    private double? DefaultNoteFontSize =>
        Math.Abs(_settings.Current.DefaultFontSize - 13.0) < 0.05 ? null : Math.Clamp(_settings.Current.DefaultFontSize, 10.0, 28.0);

    public async Task<CanvasItemViewModel?> CreateLinkAtAsync(double x, double y, string url, string? title = null)
    {
        if (ActiveBoard is null || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        CanvasItem item = await _capture.CreateLinkAsync(
            ActiveBoard.Id,
            url,
            SnapCoordinate(x),
            SnapCoordinate(y),
            zIndex: GetNextZIndex(),
            title: title);

        CanvasItemViewModel vm = AddItemViewModel(item);
        RecordCreated($"Add link “{item.Title}”", [item]);
        SelectItem(vm, additive: false);
        FetchPreviewsForNewLinks([vm]);
        return vm;
    }

    /// <summary>A link the user just created (Link button, paste) fetches its page preview once, visibly on the card.</summary>
    private static void FetchPreviewsForNewLinks(IEnumerable<CanvasItemViewModel> created)
    {
        foreach (LinkElementViewModel link in created.OfType<LinkElementViewModel>())
        {
            _ = link.RefreshPreviewAsync(isNewLink: true);
        }
    }

    public async Task<CanvasItemViewModel?> CreateElementAtAsync(
        CanvasItemType type,
        double x,
        double y,
        string? title = null,
        string? textContent = null,
        string? filePath = null,
        string? originalFileName = null,
        string? codeLanguage = null,
        string? bulletMarkerStyle = null,
        string? fontFamily = null,
        string? borderColor = null,
        string? backgroundColor = null,
        bool enterEditMode = true,
        Size? size = null)
    {
        if (ActiveBoard is null)
        {
            return null;
        }

        Size resolvedSize = size ?? ElementRegistry.Default.Get(type).DefaultSize;
        CanvasItem item = await _capture.CreateElementAsync(
            ActiveBoard.Id,
            type,
            SnapCoordinate(x),
            SnapCoordinate(y),
            zIndex: GetNextZIndex(),
            title: title,
            textContent: textContent,
            filePath: filePath,
            originalFileName: originalFileName,
            codeLanguage: codeLanguage,
            bulletMarkerStyle: bulletMarkerStyle,
            fontFamily: fontFamily,
            borderColor: borderColor,
            backgroundColor: backgroundColor,
            width: resolvedSize.Width,
            height: resolvedSize.Height);

        CanvasItemViewModel vm = AddItemViewModel(item);
        RecordCreated($"Add {ElementRegistry.Default.Get(item.ItemType).DisplayName} “{item.Title}”", [item]);
        SelectItem(vm, additive: false);
        if (enterEditMode && vm.CanEditText)
        {
            vm.IsEditing = true;
        }

        return vm;
    }

    /// <summary>Creates a new element of <paramref name="type"/> at the given world centre through its registry definition.</summary>
    public Task<CanvasItemViewModel?> CreateRegisteredElementAsync(CanvasItemType type, Point center, IElementCreationServices services)
    {
        ElementDefinition definition = ElementRegistry.Default.Get(type);
        return definition.CreateNewAsync(new ElementCreationContext(this, center, services));
    }

    public async Task DiscardEmptyMinimalNoteAsync(CanvasItemViewModel item)
    {
        if (!item.IsMinimal || !string.IsNullOrWhiteSpace(item.TextContent))
        {
            await SaveItemTextAsync(item);
            return;
        }

        if (_preview.CurrentItem?.Id == item.Id)
        {
            _preview.Close();
        }

        await _selectionService.DeleteItemsAsync([item.Model]);
        if (_quickNoteSteps.Remove(item.Id, out CanvasChangeSet? step))
        {
            _history?.Withdraw(step);
            NotifyHistoryState();
        }

        Items.Remove(item);
        item.Dispose();
        if (ReferenceEquals(PrimarySelectedItem, item))
        {
            PrimarySelectedItem = null;
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmptyBoard));
    }

    public async Task CommitAllEditsAsync()
    {
        List<CanvasItemViewModel> editing = Items.Where(i => i.IsEditing).ToList();
        foreach (CanvasItemViewModel item in editing)
        {
            item.IsEditing = false;
            if (item.IsMinimal && string.IsNullOrWhiteSpace(item.TextContent))
            {
                await DiscardEmptyMinimalNoteAsync(item);
            }
            else
            {
                await SaveItemTitleAsync(item);
                await SaveItemTextAsync(item);
            }
        }
    }

    public async Task PasteAtAsync(double x, double y, bool clean = false)
    {
        if (ActiveBoard is null)
        {
            return;
        }

        IReadOnlyList<CanvasItem> created = await _capture.PasteFromClipboardAsync(
            ActiveBoard.Id,
            SnapCoordinate(x),
            SnapCoordinate(y),
            GetNextZIndex());

        if (created.Count == 0)
        {
            _notifications.Publish("Clipboard Empty", "Nothing pasteable (text, image, or files) was found in the clipboard.", ToastSeverity.Info);
            return;
        }

        SelectCreatedItems(created);
        RecordCreated(created.Count == 1 ? $"Paste “{created[0].Title}”" : $"Paste {created.Count} items", created);
        FetchPreviewsForNewLinks(Items.Where(i => created.Any(c => c.Id == i.Id)));
        if ((clean || _settings.Current.CleanTextOnPaste) && await CleanPastedTextAsync(created) is { } cleaned)
        {
            _notifications.Publish("Pasted clean text", $"{cleaned}. Ctrl+Z restores the text exactly as pasted.", ToastSeverity.Success);
            return;
        }

        _notifications.Publish("Pasted", $"Added {created.Count} item(s) to board.", ToastSeverity.Success);
    }

    public async Task ImportFilesAtAsync(IReadOnlyList<string> filePaths, double x, double y, bool? copyToVault = null)
    {
        if (ActiveBoard is null || filePaths.Count == 0)
        {
            return;
        }

        bool useVault = copyToVault ?? (_settings.Current.DefaultDroppedFileStorage == StorageMode.VaultManaged);
        IReadOnlyList<CanvasItem> created = await _capture.ImportFilesAsync(
            ActiveBoard.Id,
            filePaths,
            SnapCoordinate(x),
            SnapCoordinate(y),
            useVault,
            GetNextZIndex());

        if (created.Count == 0)
        {
            _notifications.Publish("Import Skipped", "No readable files were selected.", ToastSeverity.Warning);
            return;
        }

        SelectCreatedItems(created);
        RecordCreated(created.Count == 1 ? $"Add “{created[0].Title}”" : $"Add {created.Count} files", created);
        _notifications.Publish("Files Added", $"Added {created.Count} file(s) onto the canvas.", ToastSeverity.Success);

        if (_settings.Current.EnableAiFeatures && _settings.Current.AutoCompactLargeVaultImages)
        {
            // Settings > AI & Models "Shrink large dropped images": recompress big images copied into the vault.
            foreach (CanvasItem image in created.Where(c => c.ItemType == CanvasItemType.Image
                && c.StorageMode == StorageMode.VaultManaged
                && c.FileSizeBytes is > AutoCompactThresholdBytes))
            {
                if (Items.FirstOrDefault(i => i.Id == image.Id) is { } imageVm)
                {
                    await CompactImageItemAsync(imageVm);
                }
            }
        }

        if (created.Count(IsBatchEnrichable) >= 3
            && _batchEnrichment is not null
            && _settings.Current.EnableAiFeatures
            && _settings.Current.EnableBatchDropEnrichment)
        {
            EnqueueForBatchEnrichment(created);
        }
    }

    public async Task AddVoiceNoteAsync(string vaultRelativeWavPath, long durationMs, double x, double y)
    {
        if (ActiveBoard is null)
        {
            return;
        }

        CanvasItem item = await _capture.SaveVoiceNoteAsync(
            ActiveBoard.Id,
            vaultRelativeWavPath,
            durationMs,
            SnapCoordinate(x),
            SnapCoordinate(y),
            GetNextZIndex());

        CanvasItemViewModel vm = AddItemViewModel(item);
        RecordCreated("Add voice note", [item]);
        SelectItem(vm, additive: false);
        _notifications.Publish("Voice Note Saved", $"Recorded {vm.FormattedDuration} voice note.", ToastSeverity.Success);
    }

    public void ApplyViewport(double panX, double panY, double zoom, bool persist)
    {
        ViewportState clamped = ViewportState.Create(panX, panY, zoom);
        PanX = clamped.PanX;
        PanY = clamped.PanY;
        Zoom = clamped.Zoom;
        ViewportChanged?.Invoke(this, EventArgs.Empty);

        if (persist)
        {
            ScheduleViewportSave();
        }
    }

    public void ZoomAroundScreenPoint(double newZoom, Point screenAnchor)
    {
        double oldZoom = Math.Max(ViewportState.MinZoom, Zoom);
        double clampedZoom = Math.Clamp(newZoom, ViewportState.MinZoom, ViewportState.MaxZoom);
        if (Math.Abs(clampedZoom - oldZoom) < 0.0001)
        {
            return;
        }

        double worldX = (screenAnchor.X - PanX) / oldZoom;
        double worldY = (screenAnchor.Y - PanY) / oldZoom;

        double newPanX = screenAnchor.X - (worldX * clampedZoom);
        double newPanY = screenAnchor.Y - (worldY * clampedZoom);

        ApplyViewport(newPanX, newPanY, clampedZoom, persist: true);
    }

    public void ZoomIn() => ZoomAroundScreenPoint(Zoom * (1.0 + ActiveZoomStep), new Point(_viewportWidth / 2.0, _viewportHeight / 2.0));
    public void ZoomOut() => ZoomAroundScreenPoint(Zoom / (1.0 + ActiveZoomStep), new Point(_viewportWidth / 2.0, _viewportHeight / 2.0));
    /// <summary>Back to 100 % around the centre of the view, keeping your place (it does not jump to the origin).</summary>
    public void ResetZoom() => ZoomAroundScreenPoint(1.0, new Point(_viewportWidth / 2.0, _viewportHeight / 2.0));

    public void FitToContent()
    {
        if (Items.Count == 0)
        {
            ResetZoom();
            return;
        }

        FitCards(Items);
    }

    /// <summary>
    /// Zooms and pans so the selected cards fill the view (up to the same 125 % as Fit Pad, so a small card is not blown
    /// up). An open frame brings the cards inside it. The selection stays.
    /// </summary>
    public void FitSelection()
    {
        IReadOnlyList<CanvasItemViewModel> selected = GetSelectedItems();
        if (selected.Count > 0)
        {
            FitCards([.. selected, .. selected.OfType<FrameElementViewModel>().Where(f => !f.IsCollapsed).SelectMany(f => f.GetMembers())]);
        }
    }

    private void FitCards(IReadOnlyCollection<CanvasItemViewModel> cards)
    {
        double minX = cards.Min(i => i.X);
        double minY = cards.Min(i => i.Y);
        double maxX = cards.Max(i => i.X + i.Width);
        double maxY = cards.Max(i => i.Y + i.EffectiveHeight);

        double contentWidth = Math.Max(100.0, maxX - minX);
        double contentHeight = Math.Max(100.0, maxY - minY);
        const double padding = 80.0; // also leaves room for the card popover above the cards

        double scaleX = (_viewportWidth - (padding * 2)) / contentWidth;
        double scaleY = (_viewportHeight - (padding * 2)) / contentHeight;
        double targetZoom = Math.Clamp(Math.Min(scaleX, scaleY), ViewportState.MinZoom, 1.25);

        double contentCenterX = minX + (contentWidth / 2.0);
        double contentCenterY = minY + (contentHeight / 2.0);

        double targetPanX = (_viewportWidth / 2.0) - (contentCenterX * targetZoom);
        double targetPanY = (_viewportHeight / 2.0) - (contentCenterY * targetZoom);

        ApplyViewport(targetPanX, targetPanY, targetZoom, persist: true);
    }

    public void CenterOnItem(Guid itemId)
    {
        CanvasItemViewModel? target = Items.FirstOrDefault(i => i.Id == itemId);
        if (target is null)
        {
            return;
        }

        double targetZoom = Math.Max(0.85, Zoom);
        double centerX = target.X + (target.Width / 2.0);
        double centerY = target.Y + (target.EffectiveHeight / 2.0);
        double panX = (_viewportWidth / 2.0) - (centerX * targetZoom);
        double panY = (_viewportHeight / 2.0) - (centerY * targetZoom);

        ApplyViewport(panX, panY, targetZoom, persist: true);
        SelectItem(target, additive: false);
    }

    public async Task RefreshItemAsync(Guid itemId)
    {
        CanvasItemViewModel? existing = Items.FirstOrDefault(i => i.Id == itemId);
        if (existing is null || ActiveBoard is null)
        {
            return;
        }

        BoardSnapshot? snap = await _workspace.LoadBoardAsync(ActiveBoard.Id);
        CanvasItem? fresh = snap?.Items.FirstOrDefault(i => i.Id == itemId);
        if (fresh is not null)
        {
            existing.RefreshFromModel(fresh);
        }
    }

    private Task ToggleGridSnapAsync() => SetGridSnapAsync(!IsGridSnapEnabled);

    /// <summary>Turns grid snapping on or off for the open pad (saved to that pad only).</summary>
    public async Task SetGridSnapAsync(bool enabled)
    {
        if (ActiveBoard is null)
        {
            return;
        }

        await _workspace.SetGridSnapAsync(ActiveBoard.Id, enabled);
        ActiveBoard.SetGridSnap(enabled, _clock.UtcNow);
        IsGridSnapEnabled = enabled;
    }

    private void ToggleConnectMode()
    {
        if (IsConnectMode)
        {
            CancelConnectMode();
        }
        else
        {
            IsConnectMode = true;
            PendingConnectionSource = null;
        }
    }

    private void StartConnectFromPrimary()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        IsConnectMode = true;
        PendingConnectionSource = PrimarySelectedItem;
    }

    private void PreviewPrimary()
    {
        if (PrimarySelectedItem is not null)
        {
            _preview.Open(PrimarySelectedItem);
        }
    }

    /// <summary>
    /// D15: Edit does what the selected element's own "card.edit" action does (edit text, caption or URL, change a
    /// folder/app/portal target); null (Edit disabled) for elements with nothing to edit, such as lists edited in place.
    /// </summary>
    private ActionDescriptor? PrimaryEditAction() =>
        PrimarySelectedItem?.GetActions(CreateActionContext()).FirstOrDefault(a => a.Id == "card.edit" && a.IsEnabled);

    private void StartEditingPrimary()
    {
        if (PrimarySelectedItem is not { } item || PrimaryEditAction() is not { } action)
        {
            return;
        }

        if (ReferenceEquals(action.Command, EditPrimaryCommand))
        {
            item.IsEditing = item.CanEditText || item.CanEditCaption;
        }
        else
        {
            action.TryExecute();
        }
    }

    private void StartRenamingPrimary()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        if (PrimarySelectedItem.IsMinimal)
        {
            PrimarySelectedItem.Model.SetMinimal(false, _clock.UtcNow);
            PrimarySelectedItem.RefreshFromModel();
            _ = SaveCardsAsync($"Show header of “{PrimarySelectedItem.Title}”", [PrimarySelectedItem.Model]);
        }

        PrimarySelectedItem.IsRenamingTitle = true;
    }

    private void BeginRenameItem(CanvasItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectItem(item, additive: false);
        StartRenamingPrimary();
    }

    private async Task CommitRenameItemAsync(CanvasItemViewModel? item)
    {
        if (item is null || !item.IsRenamingTitle)
        {
            return;
        }

        item.IsRenamingTitle = false;
        if (!string.Equals(item.Title, item.Model.Title, StringComparison.Ordinal))
        {
            await SaveItemTitleAsync(item);
        }
    }

    private static void CancelRenameItem(CanvasItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.Title = item.Model.Title;
        item.IsRenamingTitle = false;
    }

    /// <summary>Mutates every selected card and saves them as ONE undo step named <paramref name="description"/>.</summary>
    private async Task ApplyToSelectedItemsAsync(Action<CanvasItem, DateTimeOffset> mutate, string description)
    {
        IReadOnlyList<CanvasItemViewModel> targets = GetSelectedItems();
        if (targets.Count == 0)
        {
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        List<CanvasItem> models = [];
        foreach (CanvasItemViewModel vm in targets)
        {
            mutate(vm.Model, now);
            vm.RefreshFromModel();
            models.Add(vm.Model);
        }

        await SaveCardsAsync(models.Count == 1 ? $"{description}: “{targets[0].Title}”" : $"{description} ({models.Count} cards)", models);
    }

    private Task SetPrimaryAlignmentAsync(string? alignmentName)
    {
        if (string.IsNullOrWhiteSpace(alignmentName) ||
            !Enum.TryParse<ItemTextAlignment>(alignmentName, ignoreCase: true, out ItemTextAlignment parsed))
        {
            return Task.CompletedTask;
        }

        return ApplyToSelectedItemsAsync((model, now) => model.SetTextAlignment(parsed, now), "Align text");
    }

    private Task SetPrimaryFontFamilyAsync(string? fontFamily)
    {
        if (string.Equals(fontFamily, "Cycle", StringComparison.OrdinalIgnoreCase))
        {
            string[] fonts = ["Default", "Segoe UI", "Tahoma", "Georgia", "Consolas", "Arial"];
            string current = PrimarySelectedItem?.FontFamilyName ?? "Default";
            int idx = Array.FindIndex(fonts, f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
            string next = fonts[(idx + 1) % fonts.Length];
            return ApplyToSelectedItemsAsync((model, now) => model.SetFontFamily(next, now), "Change font");
        }

        return ApplyToSelectedItemsAsync((model, now) => model.SetFontFamily(fontFamily, now), "Change font");
    }

    private Task SetPrimaryFontSizeAsync(string? sizeSpec)
    {
        double? parsedSize = null;
        if (string.Equals(sizeSpec, "Inc", StringComparison.OrdinalIgnoreCase))
        {
            double current = PrimarySelectedItem?.BodyFontSize ?? 13.0;
            parsedSize = Math.Min(48.0, current + 2.0);
        }
        else if (string.Equals(sizeSpec, "Dec", StringComparison.OrdinalIgnoreCase))
        {
            double current = PrimarySelectedItem?.BodyFontSize ?? 13.0;
            parsedSize = Math.Max(9.0, current - 2.0);
        }
        else if (!string.IsNullOrWhiteSpace(sizeSpec) &&
            !string.Equals(sizeSpec, "Auto", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(sizeSpec, out double size))
        {
            parsedSize = size;
        }

        return ApplyToSelectedItemsAsync((model, now) => model.SetFontSize(parsedSize, now), "Change text size");
    }

    private Task TogglePrimaryBoldAsync()
    {
        bool next = !(PrimarySelectedItem?.IsBold ?? false);
        return ApplyToSelectedItemsAsync((model, now) => model.SetBold(next, now), "Bold");
    }

    private Task TogglePrimaryItalicAsync()
    {
        bool next = !(PrimarySelectedItem?.IsItalic ?? false);
        return ApplyToSelectedItemsAsync((model, now) => model.SetItalic(next, now), "Italic");
    }

    private Task SetPrimaryTextColorAsync(string? hexColor) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetTextColor(hexColor, now), "Text colour");

    private Task SetPrimaryBackgroundColorAsync(string? hexColor) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetBackgroundColor(hexColor, now), "Card background");

    private Task SetPrimaryBorderColorAsync(string? hexColor) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetBorderColor(hexColor, now), "Border colour");

    private Task TogglePrimaryFoldAsync()
    {
        bool targetCollapsed = !(PrimarySelectedItem?.IsCollapsed ?? false);
        return ApplyToSelectedItemsAsync((model, now) => model.SetCollapsed(targetCollapsed, now), "Fold / unfold");
    }

    private async Task ToggleItemFoldAsync(CanvasItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.Model.SetCollapsed(!item.IsCollapsed, _clock.UtcNow);
        item.RefreshFromModel();
        await SaveCardsAsync($"{(item.IsCollapsed ? "Fold" : "Unfold")} “{item.Title}”", [item.Model]);
    }

    private async Task SetAllCollapsedAsync(bool collapsed)
    {
        if (Items.Count == 0)
        {
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        List<CanvasItem> models = [];
        foreach (CanvasItemViewModel item in Items)
        {
            item.Model.SetCollapsed(collapsed, now);
            item.RefreshFromModel();
            models.Add(item.Model);
        }

        await SaveCardsAsync(collapsed ? "Fold all cards" : "Unfold all cards", models);
    }

    private async Task TogglePrimaryTaskAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        bool next = !PrimarySelectedItem.IsTask;
        await ApplyToSelectedItemsAsync((model, now) => model.SetTask(next, now), "Mark as task");
        NotifyTaskStatsChanged();
    }

    private async Task ToggleItemTaskDoneAsync(CanvasItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        item.Model.SetTaskDone(!item.IsTaskDone, _clock.UtcNow);
        item.RefreshFromModel();
        await SaveCardsAsync($"{(item.IsTaskDone ? "Complete" : "Reopen")} task “{item.Title}”", [item.Model]);
        NotifyTaskStatsChanged();
    }

    private Task SetPrimaryCodeLanguageAsync(string? language) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetCodeLanguage(language, now), "Code language");

    private Task SetPrimaryCodeLineNumbersOverrideAsync(string? mode)
    {
        bool? value = mode?.ToLowerInvariant() switch
        {
            "show" or "true" => true,
            "hide" or "false" => false,
            "cycle" => (PrimarySelectedItem as CodeElementViewModel)?.ShowCodeLineNumbersOverride switch
            {
                null => !BoardShowCodeLineNumbers,
                true => false,
                false => null
            },
            _ => null
        };

        return ApplyToSelectedItemsAsync((model, now) => model.SetShowCodeLineNumbers(value, now), "Line numbers");
    }

    private Task SetPrimaryBulletMarkerAsync(string? markerStyle) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetBulletMarkerStyle(markerStyle, now), "Bullet marker");

    private async Task SetCanvasBackgroundStyleAsync(string? style)
    {
        if (ActiveBoard is null || string.IsNullOrWhiteSpace(style))
        {
            return;
        }

        CanvasBackgroundStyle = style;
        ActiveBoard.SetCanvasBackgroundStyle(style, _clock.UtcNow);

        // Targeted save: only the background column changes, so folder, pin, order and snap are never overwritten.
        await _workspace.SetCanvasBackgroundAsync(ActiveBoard.Id, style);
    }

    /// <summary>The open pad's linked project folder as saved; it may no longer exist (see ProjectFolderOrder).</summary>
    public string? ProjectFolder => ActiveBoard?.ProjectFolder;

    /// <summary>Links any pad to a project folder (null: unlinks it). Only that column is saved.</summary>
    public async Task SetProjectFolderAsync(Guid boardId, string? folder)
    {
        await _workspace.SetProjectFolderAsync(boardId, folder);
        if (ActiveBoard is { } open && open.Id == boardId)
        {
            open.SetProjectFolder(folder, _clock.UtcNow);
            OnPropertyChanged(nameof(ProjectFolder));
        }
    }

    private void OnSettingsChanged(AppSettings updated) =>
        _ = _deliveryBus.RunOnUiAsync(() =>
        {
            BoardShowCodeLineNumbers = updated.DefaultShowCodeLineNumbers;
            OnPropertyChanged(nameof(ActiveGridSize));
            OnPropertyChanged(nameof(ActiveZoomStep));
        });

    private void OpenPortal(CanvasItemViewModel? portalItem)
    {
        if (portalItem is null || !portalItem.IsBoardPortalCard)
        {
            return;
        }

        if (Guid.TryParse(portalItem.TextContent, out Guid targetBoardId))
        {
            NavigateToBoardRequested?.Invoke(this, targetBoardId);
        }
    }

    public void NotifyTaskStatsChanged()
    {
        if (ActiveBoard is { } board)
        {
            TaskCounts?.UpdatePad(board.Id, Items.Select(i => i.Model));
        }

        OnPropertyChanged(nameof(TotalTasksCount));
        OnPropertyChanged(nameof(FinishedTasksCount));
        OnPropertyChanged(nameof(HasTasks));
        OnPropertyChanged(nameof(TaskCompletionPercent));
        OnPropertyChanged(nameof(TasksDashboardSummary));
        OnPropertyChanged(nameof(TaskDashboardItems));
    }

    private void OpenPrimaryExternal()
    {
        CanvasItemViewModel? item = PrimarySelectedItem;
        if (item is null)
        {
            return;
        }

        string? target = item.HasFileOnDisk
            ? item.ResolvedFilePath
            : item.CanOpenLink
                ? item.TextContent
                : null;

        if (string.IsNullOrWhiteSpace(target) || !_shellLauncher.OpenInDefaultApp(target))
        {
            _notifications.Publish("Could Not Open", "Target file or link could not be opened in its default application.", ToastSeverity.Warning);
        }
    }

    private void RevealPrimaryInExplorer()
    {
        string? path = PrimarySelectedItem?.ResolvedFilePath;
        if (string.IsNullOrWhiteSpace(path) || !_shellLauncher.RevealInExplorer(path))
        {
            _notifications.Publish("Could Not Reveal", "File was not found on disk.", ToastSeverity.Warning);
        }
    }

    private async Task EmbedPrimaryToVaultAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItem? updated = await _capture.EmbedLinkedFileAsync(PrimarySelectedItem.Id);
        if (updated is not null)
        {
            PrimarySelectedItem.RefreshFromModel(updated);
            RefreshSelectionCommandStates();
            _notifications.Publish("Embedded to Vault", "File copied safely into Maswadda's local vault.", ToastSeverity.Success);
        }
    }

    private async Task TogglePrimaryMinimalAsync()
    {
        if (PrimarySelectedItem is null || !PrimarySelectedItem.SupportsMinimal)
        {
            return;
        }

        PrimarySelectedItem.Model.SetMinimal(!PrimarySelectedItem.IsMinimal, _clock.UtcNow);
        await SaveCardsAsync($"Toggle header of “{PrimarySelectedItem.Title}”", [PrimarySelectedItem.Model]);
        PrimarySelectedItem.RefreshFromModel();
    }

    /// <summary>
    /// Frameless on/off for the selection: the primary card decides the new state (frameless unless it already is), and
    /// every selected card takes it, so a mixed selection becomes uniform. Saved in one batch.
    /// </summary>
    public async Task ToggleSelectedFramelessAsync()
    {
        IReadOnlyList<CanvasItemViewModel> targets = GetSelectedItems();
        if (targets.Count == 0)
        {
            return;
        }

        CanvasItemViewModel lead = PrimarySelectedItem is { } primary && targets.Contains(primary) ? primary : targets[0];
        CardFrame next = lead.IsFrameless ? CardFrame.Standard : CardFrame.Frameless;
        DateTimeOffset now = _clock.UtcNow;
        foreach (CanvasItemViewModel item in targets)
        {
            item.ApplyFrame(next, now);
        }

        // One undo step (Ctrl+Z restores the previous frame of every card toggled).
        string what = targets.Count == 1 ? $"“{targets[0].Title}”" : $"{targets.Count} cards";
        await SaveCardsAsync(next == CardFrame.Frameless ? $"Frameless {what}" : $"Standard frame for {what}", targets.Select(t => t.Model).ToList());
    }

    private async Task BringPrimaryToFrontAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        item.Model.SetZIndex(Items.Max(i => i.Model.ZIndex) + 1, _clock.UtcNow);
        item.ZIndex = item.Model.ZIndex;
        await SaveCardsAsync($"Bring “{item.Title}” to front", [item.Model]);
    }

    private async Task SendPrimaryToBackAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        item.Model.SetZIndex(Items.Min(i => i.Model.ZIndex) - 1, _clock.UtcNow);
        item.ZIndex = item.Model.ZIndex;
        await SaveCardsAsync($"Send “{item.Title}” to back", [item.Model]);
    }

    private Task SetAccentColorAsync(string? hexColor) =>
        ApplyToSelectedItemsAsync((model, now) => model.SetAccentColor(hexColor, now), "Accent bar colour");

    private async Task DeleteSelectedAsync()
    {
        if (SelectedConnection is not null)
        {
            await DeleteConnectionAsync(SelectedConnection);
            return;
        }

        IReadOnlyList<CanvasItemViewModel> selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        if (_settings.Current.ConfirmBeforeDelete && _dialogService is not null)
        {
            bool confirmed = await _dialogService.ConfirmAsync(
                "Confirm Delete",
                $"Delete {selected.Count} selected card(s)?",
                confirmLabel: "Delete",
                cancelLabel: "Cancel",
                tone: DialogTone.Danger);
            if (!confirmed)
            {
                return;
            }
        }

        using IOperationHandle op = _operations.Begin("Deleting cards", $"{selected.Count} selected item(s)");
        HashSet<Guid> deletedIds = selected.Select(s => s.Id).ToHashSet();
        if (_preview.CurrentItem is not null && deletedIds.Contains(_preview.CurrentItem.Id))
        {
            _preview.Close();
        }

        // Deleting through the shared rewriter keeps vault files until the undo step expires (Ctrl+Z brings cards back intact).
        string deleteLabel = selected.Count == 1 ? $"Delete “{selected[0].Title}”" : $"Delete {selected.Count} cards";
        if (_cardGraph is not null)
        {
            await CommitGraphEditAsync(new CardGraphEdit(deleteLabel, [], deletedIds.ToList(), [], []), syncView: false);
        }
        else
        {
            await _selectionService.DeleteItemsAsync(selected.Select(s => s.Model).ToList());
        }

        op.Complete($"Deleted {selected.Count} item(s)");

        for (int i = Connections.Count - 1; i >= 0; i--)
        {
            ConnectionViewModel conn = Connections[i];
            if (deletedIds.Contains(conn.Source.Id) || deletedIds.Contains(conn.Target.Id))
            {
                conn.Dispose();
                Connections.RemoveAt(i);
            }
        }

        foreach (CanvasItemViewModel vm in selected)
        {
            vm.Dispose();
            Items.Remove(vm);
        }

        if (PendingConnectionSource is not null && deletedIds.Contains(PendingConnectionSource.Id))
        {
            CancelConnectMode();
        }

        PrimarySelectedItem = null;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        _notifications.Publish("Deleted", $"Removed {selected.Count} item(s) from the pad. Ctrl+Z brings them back.", ToastSeverity.Info);
    }

    private async Task DeleteConnectionAsync(ConnectionViewModel conn)
    {
        if (_cardGraph is not null)
        {
            await CommitGraphEditAsync(new CardGraphEdit("Remove link", [], [], [], [conn.Model]), syncView: false);
        }
        else
        {
            await _capture.DeleteConnectionAsync(conn.Id);
        }

        if (ReferenceEquals(SelectedConnection, conn))
        {
            SelectedConnection = null;
        }

        conn.Dispose();
        Connections.Remove(conn);
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
    }

    private bool EnsureAiEnabled()
    {
        if (_settings.Current.EnableAiFeatures)
        {
            return true;
        }

        _notifications.Publish(
            "AI is off",
            Maswadda.Application.Ai.AiGuidance.AiOff("This AI action"),
            ToastSeverity.Info,
            NotificationCategory.Feature);
        return false;
    }

    // Rule 8: no AI result reaches a card unseen. The user reviews it, then Apply or Discard.
    private async Task<bool> ReviewAiResultAsync(string feature, string cardTitle, string proposed)
    {
        if (_dialogService is null)
        {
            return true;
        }

        string shown = proposed.Length > 1500 ? proposed[..1500] + "…" : proposed;
        bool apply = await _dialogService.ConfirmAsync(
            $"{feature}: review the result",
            $"For \"{cardTitle}\":\n\n{shown}",
            "Apply",
            "Discard",
            DialogTone.Info);
        if (!apply)
        {
            _notifications.Publish(feature, "Discarded: the card was not changed.", ToastSeverity.Info, NotificationCategory.Feature);
        }

        return apply;
    }

    private void ReportAiFailure<T>(string feature, AiResult<T> result)
    {
        ToastSeverity severity = result.Status == AiCapabilityStatus.NotConfigured
            ? ToastSeverity.Info
            : ToastSeverity.Warning;
        _notifications.Publish(
            feature,
            result.Message ?? Maswadda.Application.Ai.AiGuidance.Unavailable,
            severity,
            NotificationCategory.Feature);
    }

    private async Task TranscribePrimaryAudioAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        CanvasItemViewModel? item = PrimarySelectedItem;
        string? path = item?.ResolvedFilePath;
        if (item is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (_audioTranscription is null)
        {
            ReportAiFailure("Audio Transcription", AiResult<string>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Transcribing audio (Idrak)", item.Title);
        AiResult<string> result = await Task.Run(() => _audioTranscription.TranscribeAsync(path)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                if (!await ReviewAiResultAsync("Transcription", item.Title, result.Value!.Trim()))
                {
                    op.Complete("Discarded");
                    return;
                }

                item.TextContent = result.Value!.Trim();
                await SaveItemTextAsync(item);
                op.Complete("Transcript saved");
                _notifications.Publish("Transcription Complete", $"Saved transcript under \"{item.Title}\".", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Transcription not available");
                ReportAiFailure("Audio Transcription", result);
            }
        });
    }

    private async Task OcrPrimaryItemAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        CanvasItemViewModel? item = PrimarySelectedItem;
        string? path = item?.ResolvedFilePath;
        if (item is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (_visionOcr is null)
        {
            ReportAiFailure("Vision OCR / Caption", AiResult<string>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Running OCR / Caption (Idrak)", item.Title);
        AiResult<string> result = await Task.Run(() => _visionOcr.ExtractTextOrDescribeAsync(path)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                if (!await ReviewAiResultAsync("OCR", item.Title, result.Value!.Trim()))
                {
                    op.Complete("Discarded");
                    return;
                }

                item.TextContent = result.Value!.Trim();
                await SaveItemTextAsync(item);
                op.Complete("OCR caption saved");
                _notifications.Publish("OCR Complete", $"Saved extracted text/caption under \"{item.Title}\".", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "OCR not available");
                ReportAiFailure("Vision OCR / Caption", result);
            }
        });
    }

    private async Task SummarizePrimaryTextAsync()
    {
        if (!EnsureAiEnabled() || PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel source = PrimarySelectedItem;
        string content = string.IsNullOrWhiteSpace(source.TextContent) ? source.Title : source.TextContent!;
        if (_textAssistant is null)
        {
            ReportAiFailure("Idrak Summarize", AiResult<string>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Summarizing card (Idrak)", source.Title);
        AiResult<string> result = await AnswerPreviews.RunAsync(
            "Summarize", (preview, ct) => _textAssistant.SummarizeAsync([content], preview, ct)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                if (!await ReviewAiResultAsync("Summarize", source.Title, result.Value!.Trim()))
                {
                    op.Complete("Discarded");
                    return;
                }

                CanvasItemViewModel? summaryCard = await CreateTextNoteWithContentAsync(
                    source.X + source.Width + 40,
                    source.Y,
                    $"Summary: {source.Title}",
                    result.Value!.Trim());

                if (summaryCard is not null && ActiveBoard is not null)
                {
                    CanvasConnection conn = await _capture.ConnectItemsAsync(ActiveBoard.Id, source.Id, summaryCard.Id);
                    Connections.Add(new ConnectionViewModel(conn, source, summaryCard));
                }

                op.Complete("Summary card created");
                _notifications.Publish("Summary Ready", "Created linked summary card.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Summarization not available");
                ReportAiFailure("Idrak Summarize", result);
            }
        });
    }

    private async Task SuggestBulletsForPrimaryAsync()
    {
        if (!EnsureAiEnabled() || PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        if (_bulletSuggestion is null)
        {
            ReportAiFailure("Suggest Bullets", AiResult<IReadOnlyList<string>>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Suggesting bullets (Idrak)", item.Title);
        AiResult<IReadOnlyList<string>> result = await Task.Run(() => _bulletSuggestion.SuggestBulletsAsync(item.Title)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess && result.Value!.Count > 0)
            {
                string bullets = string.Join(Environment.NewLine, result.Value.Select(b => b.StartsWith('•') || b.StartsWith('-') ? b : $"• {b}"));
                if (!await ReviewAiResultAsync("Suggest bullets", item.Title, bullets))
                {
                    op.Complete("Discarded");
                    return;
                }

                item.TextContent = string.IsNullOrWhiteSpace(item.TextContent)
                    ? bullets
                    : $"{item.TextContent.TrimEnd()}{Environment.NewLine}{Environment.NewLine}{bullets}";
                await SaveItemTextAsync(item);
                op.Complete($"Added {result.Value.Count} bullets");
                _notifications.Publish("Bullets Added", $"Inserted {result.Value.Count} bullet points.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Bullet suggestions not available");
                ReportAiFailure("Suggest Bullets", result);
            }
        });
    }

    private Task FimCompletePrimaryAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return Task.CompletedTask;
        }

        string text = PrimarySelectedItem.TextContent ?? string.Empty;
        const string marker = "<FIM>";
        int idx = text.IndexOf(marker, StringComparison.Ordinal);
        string prefix = idx >= 0 ? text[..idx] : text;
        string suffix = idx >= 0 ? text[(idx + marker.Length)..] : string.Empty;
        return CompleteFimAtCursorAsync(PrimarySelectedItem, prefix, suffix);
    }

    public async Task CompleteFimAtCursorAsync(CanvasItemViewModel item, string prefix, string suffix)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!EnsureAiEnabled())
        {
            return;
        }

        if (_fimPort is null)
        {
            ReportAiFailure("FIM Autocomplete", AiResult<string>.NotConfigured());
            return;
        }

        IReadOnlyList<FimContextSnippet> neighbors = GatherConnectedNeighborSnippets(item);

        using IOperationHandle op = _operations.Begin("FIM autocomplete (Idrak)", item.Title);
        AiResult<string> result = await Task.Run(() =>
            _fimPort.CompleteMiddleAsync(prefix, suffix, item.Model.CodeLanguage, neighbors, useKeepCache: true))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                if (!await ReviewAiResultAsync("Code completion", item.Title, result.Value!))
                {
                    op.Complete("Discarded");
                    return;
                }

                item.TextContent = $"{prefix}{result.Value}{suffix}";
                await SaveItemTextAsync(item);
                op.Complete("FIM completion inserted");
                _notifications.Publish("FIM Complete", "Inserted neighbor-aware code/text completion.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "FIM not available");
                ReportAiFailure("FIM Autocomplete", result);
            }
        });
    }

    private IReadOnlyList<FimContextSnippet> GatherConnectedNeighborSnippets(CanvasItemViewModel center)
    {
        var neighborIds = new HashSet<Guid>();
        foreach (ConnectionViewModel conn in Connections)
        {
            if (conn.Source.Id == center.Id)
            {
                neighborIds.Add(conn.Target.Id);
            }
            else if (conn.Target.Id == center.Id)
            {
                neighborIds.Add(conn.Source.Id);
            }
        }

        if (neighborIds.Count == 0)
        {
            return [];
        }

        return Items
            .Where(i => neighborIds.Contains(i.Id) && !string.IsNullOrWhiteSpace(i.TextContent))
            .Select(i => new FimContextSnippet(i.Title, i.TextContent!, i.Model.CodeLanguage))
            .ToList();
    }

    private async Task TranslatePrimaryCardAsync(string? targetArg)
    {
        if (!EnsureAiEnabled() || PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        string content = string.IsNullOrWhiteSpace(item.TextContent) ? item.Title : item.TextContent!;
        if (_cardLanguage is null)
        {
            ReportAiFailure("Translate Card", AiResult<string>.NotConfigured());
            return;
        }

        TranslationTargetLanguage target = Enum.TryParse(targetArg, ignoreCase: true, out TranslationTargetLanguage parsed)
            ? parsed
            : TranslationTargetLanguage.AutoFlip;

        using IOperationHandle op = _operations.Begin("Translating card (Idrak)", item.Title);
        AiResult<string> result = await AnswerPreviews.RunAsync(
            "Translate", (preview, ct) => _cardLanguage.TranslateAsync(content, target, preview, ct)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                string translated = result.Value!.Trim();
                if (!await ReviewAiResultAsync("Translate", item.Title, translated))
                {
                    op.Complete("Discarded");
                    return;
                }

                bool isArabic = ScriptDriftGuard.IsPrimarilyArabic(translated);
                item.Model.UpdateText(translated, _clock.UtcNow);
                item.Model.SetTextAlignment(
                    isArabic ? ItemTextAlignment.Right : ItemTextAlignment.Left,
                    _clock.UtcNow);
                item.RefreshFromModel();
                item.ApplyDirectionFromText(translated);
                await SaveCardsAsync($"Translate “{item.Title}”", [item.Model]); // one undo step
                RefreshSelectionTokenBudget();
                op.Complete("Translation saved");
                _notifications.Publish("Translated", $"Updated \"{item.Title}\" ({item.DirectionBadge}).", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Translation failed");
                ReportAiFailure("Translate Card", result);
            }
        });
    }

    private async Task AutoTitlePrimaryCardAsync()
    {
        if (!EnsureAiEnabled() || PrimarySelectedItem is null)
        {
            return;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        string sourceText = string.IsNullOrWhiteSpace(item.TextContent) ? item.Title : item.TextContent!;
        if (_cardLanguage is null)
        {
            ReportAiFailure("Auto-Title Card", AiResult<string>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Generating crisp title (Idrak)", item.Title);
        AiResult<string> result = await Task.Run(() => _cardLanguage.CondenseTitleAsync(sourceText, maxWords: 6)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                if (!await ReviewAiResultAsync("Auto-title", item.Title, result.Value!.Trim()))
                {
                    op.Complete("Discarded");
                    return;
                }

                item.Title = result.Value!.Trim();
                await SaveItemTitleAsync(item);
                op.Complete("Title updated");
                _notifications.Publish("Title Condensed", $"Renamed card to \"{item.Title}\".", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Auto-title failed");
                ReportAiFailure("Auto-Title Card", result);
            }
        });
    }

    private async Task RewritePrimaryAsAsync(string? presetName)
    {
        if (!EnsureAiEnabled() || PrimarySelectedItem is null)
        {
            return;
        }

        if (!Enum.TryParse(presetName, ignoreCase: true, out CardRewritePreset preset))
        {
            preset = CardRewritePreset.ExecutiveBullets;
        }

        CanvasItemViewModel item = PrimarySelectedItem;
        string content = string.IsNullOrWhiteSpace(item.TextContent) ? item.Title : item.TextContent!;
        if (_cardLanguage is null)
        {
            ReportAiFailure("Rewrite Card", AiResult<string>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin($"Rewriting as {preset} (Idrak)", item.Title);
        AiResult<string> result = await AnswerPreviews.RunAsync(
            "Rewrite", (preview, ct) => _cardLanguage.RewriteWithPresetAsync(content, preset, preview, ct)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                string rewritten = result.Value!.Trim();
                if (!await ReviewAiResultAsync("Rewrite", item.Title, rewritten))
                {
                    op.Complete("Discarded");
                    return;
                }

                bool forceArabic = preset == CardRewritePreset.FormalArabic || ScriptDriftGuard.IsPrimarilyArabic(rewritten);
                item.Model.UpdateText(rewritten, _clock.UtcNow);
                if (preset == CardRewritePreset.FormalArabic)
                {
                    item.Model.SetTextAlignment(ItemTextAlignment.Right, _clock.UtcNow);
                }

                item.RefreshFromModel();
                item.Direction = forceArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                await SaveCardsAsync($"Rewrite “{item.Title}”", [item.Model]); // one undo step
                RefreshSelectionTokenBudget();
                op.Complete($"Rewritten as {preset}");
                _notifications.Publish("Rewrite Complete", $"Applied {preset} formatting.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Rewrite failed");
                ReportAiFailure("Rewrite Card", result);
            }
        });
    }

    private async Task AutoClassifySelectedAsync()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        IReadOnlyList<CanvasItemViewModel> selected = GetSelectedItems();
        if (selected.Count == 0)
        {
            return;
        }

        if (_cardClassifier is null)
        {
            ReportAiFailure("Auto-Classify", AiResult<CardClassificationResult>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Auto-classifying cards (Idrak)", $"{selected.Count} card(s)");
        int classified = 0;
        AiResult<CardClassificationResult>? lastFailure = null;
        var modified = new List<CanvasItem>();
        var proposals = new List<(CanvasItemViewModel Card, CardClassificationResult Tag)>();

        foreach (CanvasItemViewModel vm in selected)
        {
            AiResult<CardClassificationResult> res = await Task.Run(() =>
                _cardClassifier.ClassifyCardAsync(vm.Title, vm.TextContent)).ConfigureAwait(false);

            if (!res.IsSuccess)
            {
                lastFailure = res;
                break;
            }

            proposals.Add((vm, res.Value!));
        }

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (proposals.Count > 0
                && await ReviewAiResultAsync(
                    "Auto-tag",
                    $"{proposals.Count} card(s)",
                    string.Join("\n", proposals.Select(p => $"{p.Card.Title}: {p.Tag.Category}{(p.Tag.IsTask ? " (task)" : string.Empty)} — {p.Tag.Reason}"))))
            {
                foreach ((CanvasItemViewModel vm, CardClassificationResult tag) in proposals)
                {
                    DateTimeOffset now = _clock.UtcNow;
                    vm.Model.SetTask(tag.IsTask, now);
                    vm.Model.SetAccentColor(tag.AccentColorHex, now);
                    vm.Model.SetBorderColor(tag.BorderColorHex, now);
                    if (!string.IsNullOrWhiteSpace(tag.BackgroundColorHex))
                    {
                        vm.Model.SetBackgroundColor(tag.BackgroundColorHex, now);
                    }

                    modified.Add(vm.Model);
                    classified++;
                }
            }

            if (modified.Count > 0)
            {
                foreach (CanvasItemViewModel vm in selected.Where(s => modified.Contains(s.Model)))
                {
                    vm.RefreshFromModel();
                }

                await _selectionService.SaveMovedItemsAsync(modified);
                NotifyTaskStatsChanged();
            }

            if (classified > 0)
            {
                op.Complete($"Classified {classified} card(s)");
                _notifications.Publish("Auto-Classified", $"Tagged & colored {classified} card(s).", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else if (lastFailure is not null)
            {
                op.Fail(lastFailure.Message ?? "Classification unavailable");
                ReportAiFailure("Auto-Classify", lastFailure);
            }
        });
    }

    private const long AutoCompactThresholdBytes = 1024 * 1024;

    private Task CompactPrimaryImageAsync() =>
        PrimarySelectedItem is { } item ? CompactImageItemAsync(item) : Task.CompletedTask;

    private async Task CompactImageItemAsync(CanvasItemViewModel? item)
    {
        string? path = item?.ResolvedFilePath;
        if (item is null || ActiveBoard is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (_imageCompactor is null)
        {
            ReportAiFailure("Optimize Vault Image", AiResult<ImageCompactionResult>.NotConfigured());
            return;
        }

        Guid boardId = ActiveBoard.Id;
        using IOperationHandle op = _operations.Begin("Optimizing image (Idrak.Imaging)", item.Title);
        AiResult<ImageCompactionResult> result = await Task.Run(() =>
            _imageCompactor.CompactImageAsync(boardId, path)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (result.IsSuccess)
            {
                ImageCompactionResult info = result.Value!;
                item.Model.ConvertToVaultManaged(info.NewVaultRelativePath, info.CompactedBytes, _clock.UtcNow);
                await _selectionService.SaveMovedItemsAsync([item.Model]);
                item.RefreshFromModel();
                item.ReloadThumbnail();
                RefreshSelectionCommandStates();
                op.Complete($"{info.OriginalBytes / 1024.0:F0} KB → {info.CompactedBytes / 1024.0:F0} KB");
                _notifications.Publish(
                    "Image Compacted",
                    $"Saved {info.OriginalBytes / 1024.0:F0} KB → {info.CompactedBytes / 1024.0:F0} KB in vault.",
                    ToastSeverity.Success,
                    NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "Image compaction failed");
                ReportAiFailure("Optimize Vault Image", result);
            }
        });
    }

    /// <summary>
    /// The old L1.11 "Clean Audio" entry now runs the one audio clean-up path: Enhance ▸ Clean voice on the Audio
    /// element (progress + Cancel on the card, the result added as a new linked card after the user approves it).
    /// </summary>
    private Task CleanPrimaryAudioAsync() =>
        PrimarySelectedItem is AudioElementViewModel audio
            ? audio.EnhanceAsync(AudioEnhancePreset.CleanVoice)
            : Task.CompletedTask;

    private async Task ExportPrimaryAudioAsMp3Async()
    {
        CanvasItemViewModel? item = PrimarySelectedItem;
        string? inputPath = item?.ResolvedFilePath;
        if (item is null || string.IsNullOrWhiteSpace(inputPath))
        {
            return;
        }

        if (_audioProcessing is null)
        {
            ReportAiFailure("Export MP3", AiResult<string>.NotConfigured());
            return;
        }

        string safeName = string.IsNullOrWhiteSpace(item.Title) ? "voice-note" : item.Title;
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            safeName = safeName.Replace(invalid, '_');
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Audio as MP3 (Idrak.Audio)",
            Filter = "MP3 Audio (*.mp3)|*.mp3",
            FileName = $"{safeName}.mp3"
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        string outputPath = dialog.FileName;
        using IOperationHandle op = _operations.Begin("Exporting MP3 (Idrak.Audio)", Path.GetFileName(outputPath));
        AiResult<string> result = await Task.Run(() =>
            _audioProcessing.TranscodeAsync(inputPath, outputPath, AudioExportFormat.Mp3)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (result.IsSuccess)
            {
                op.Complete("MP3 exported");
                _notifications.Publish("MP3 Exported", $"Saved {Path.GetFileName(outputPath)}.", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                op.Fail(result.Message ?? "MP3 export failed");
                ReportAiFailure("Export MP3", result);
            }
        });
    }

    /// <summary>Check Syntax for the selected Code card, with the checker of its language (D21).</summary>
    private void VerifyPrimaryCodeSyntax()
    {
        if (PrimarySelectedItem is not CodeElementViewModel item)
        {
            return;
        }

        if (!item.CanCheckSyntax)
        {
            _notifications.Publish("Check Syntax", $"There is no syntax check for \"{item.EffectiveCodeLanguage}\" cards.", ToastSeverity.Info);
            return;
        }

        CodeSyntaxCheckResult? result = item.RunSyntaxCheck(_codeSyntaxVerifier);
        if (result is null)
        {
            _notifications.Publish("Syntax Verifier Unavailable", "The C# syntax verifier is not available in this build.", ToastSeverity.Info);
            return;
        }

        ToastSeverity severity = result.IsValid ? ToastSeverity.Success : ToastSeverity.Warning;
        _notifications.Publish($"{item.CheckLanguageName} Syntax Check", result.Summary, severity, NotificationCategory.Feature);
    }

    public void RefreshSelectionTokenBudget()
    {
        IReadOnlyList<string> texts = GetSelectedItems()
            .Select(i => i.AiContextText)
            .OfType<string>()
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

        _selectionTokenBudget = _tokenCounter is not null
            ? _tokenCounter.EstimateTokens(texts)
            : TokenBudgetEstimator.Estimate(texts);

        OnPropertyChanged(nameof(SelectionTokenCount));
        OnPropertyChanged(nameof(SelectionTokenLimit));
        OnPropertyChanged(nameof(HasSelectionTokens));
        OnPropertyChanged(nameof(IsSelectionNearTokenLimit));
        OnPropertyChanged(nameof(IsSelectionOverTokenBudget));
        OnPropertyChanged(nameof(SelectionTokenBadgeText));
        OnPropertyChanged(nameof(SelectionTokenTooltip));
    }

    private void OnTokenEstimatesChanged() => _ = _deliveryBus.RunOnUiAsync(() =>
    {
        if (_disposed == 0)
        {
            RefreshSelectionTokenBudget();
        }
    });

    private void SelectCreatedItems(IReadOnlyList<CanvasItem> created)
    {
        ClearSelection();
        CanvasItemViewModel? last = null;
        foreach (CanvasItem entity in created)
        {
            CanvasItemViewModel vm = AddItemViewModel(entity);
            vm.IsSelected = true;
            last = vm;
        }

        PrimarySelectedItem = last;
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
    }

    private CanvasItemViewModel AddItemViewModel(CanvasItem entity)
    {
        CanvasItemViewModel vm = CreateItemViewModel(entity);
        Items.Add(vm);
        OnPropertyChanged(nameof(IsEmptyBoard));
        NotifyTaskStatsChanged();
        return vm;
    }

    /// <summary>Board settings every element receives (see <see cref="CanvasItemViewModel.ApplyBoardSettings"/>).</summary>
    private ElementBoardSettings CurrentElementSettings => new(BoardShowCodeLineNumbers);

    /// <summary>Creates the element view model through the registry (legacy types migrate here) and hosts it on this board.</summary>
    private CanvasItemViewModel CreateItemViewModel(CanvasItem entity)
    {
        CanvasItemViewModel vm = ElementRegistry.Default.CreateViewModel(
            entity,
            new ElementServices(_vault, _deliveryBus, _notifications, _logger, AppServices) { Tools = _elementTools });
        vm.Host = this;
        vm.ApplyBoardSettings(CurrentElementSettings);
        return vm;
    }

    private void RefreshSelectionCommandStates()
    {
        ((RelayCommand)PreviewPrimaryCommand).NotifyCanExecuteChanged();
        ((RelayCommand)EditPrimaryCommand).NotifyCanExecuteChanged();
        ((RelayCommand)RenamePrimaryCommand).NotifyCanExecuteChanged();
        ((RelayCommand)OpenPrimaryExternalCommand).NotifyCanExecuteChanged();
        ((RelayCommand)RevealPrimaryCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)EmbedPrimaryCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)BringPrimaryToFrontCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SendPrimaryToBackCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SetAccentColorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryAlignmentCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryFontFamilyCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryFontSizeCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TogglePrimaryBoldCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TogglePrimaryItalicCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryTextColorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryBackgroundColorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryBorderColorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TogglePrimaryFoldCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TogglePrimaryTaskCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryCodeLanguageCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryCodeLineNumbersOverrideCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)SetPrimaryBulletMarkerCommand).NotifyCanExecuteChanged();
        ((RelayCommand)StartConnectFromPrimaryCommand).NotifyCanExecuteChanged();
        ((RelayCommand)TogglePrimaryDirectionCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TogglePrimaryMinimalCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ToggleSelectedFramelessCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)TranscribePrimaryAudioCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)OcrPrimaryItemCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SummarizePrimaryTextCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SuggestBulletsForPrimaryCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)FimCompletePrimaryCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)TranslatePrimaryCardCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoTitlePrimaryCardCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand<string>)RewritePrimaryAsCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AutoClassifySelectedCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)CompactPrimaryImageCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)CleanPrimaryAudioCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ExportPrimaryAudioAsMp3Command).NotifyCanExecuteChanged();
        ((RelayCommand)VerifyPrimaryCodeSyntaxCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)BranchConversationFromPrimaryCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)RectifyPrimaryImageCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)IsolatePrimaryInkCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SplitPrimaryImageRegionsCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)CutoutPrimarySubjectCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ClassifyPrimaryImageGridCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ApplyPrimaryImagePaletteCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)NormalizePrimaryScanCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SplitPrimaryAudioBySilenceCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SynthesizeSpeechFromPrimaryCommand).NotifyCanExecuteChanged();
        ((RelayCommand)BatchEnrichSelectedCommand).NotifyCanExecuteChanged();
    }

    private void ScheduleViewportSave()
    {
        if (ActiveBoard is null)
        {
            return;
        }

        Guid boardId = ActiveBoard.Id;
        ViewportState viewport = ViewportState.Create(PanX, PanY, Zoom);

        CancelPendingViewportSave();
        var pending = new PendingViewportSave(boardId, viewport);
        _pendingViewportSave = pending;
        _viewportSaveCts = new CancellationTokenSource();
        CancellationToken ct = _viewportSaveCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                Interlocked.CompareExchange(ref _pendingViewportSave, null, pending);
                await PersistViewportAsync(pending, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer pan/zoom, or flushed.
            }
        }, ct);
    }

    /// <summary>Saves a debounced pan/zoom right away (pad switch, app close) instead of dropping it.</summary>
    public void FlushPendingViewportSave()
    {
        PendingViewportSave? pending = Interlocked.Exchange(ref _pendingViewportSave, null);
        CancelPendingViewportSave();
        if (pending is not null)
        {
            _ = PersistViewportAsync(pending, CancellationToken.None);
        }
    }

    private async Task PersistViewportAsync(PendingViewportSave pending, CancellationToken ct)
    {
        try
        {
            await _workspace.SaveViewportAsync(pending.BoardId, pending.Viewport, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist viewport state for board {BoardId}.", pending.BoardId);
        }
    }

    private void CancelPendingViewportSave()
    {
        _pendingViewportSave = null;
        _viewportSaveCts?.Cancel();
        _viewportSaveCts?.Dispose();
        _viewportSaveCts = null;
    }

    private sealed record PendingViewportSave(Guid BoardId, ViewportState Viewport);

    private void ClearItemsAndConnections()
    {
        foreach (ConnectionViewModel conn in Connections)
        {
            conn.Dispose();
        }

        Connections.Clear();

        foreach (CanvasItemViewModel item in Items)
        {
            item.Dispose();
        }

        Items.Clear();
    }

    private void ReportFault(string operation, Exception ex) =>
        _notifications.ReportCrash(operation, ex);

    // =========================================================================
    // IElementHost: how element view models persist and select themselves
    // =========================================================================

    /// <summary>
    /// The application's services, handed to every element (<see cref="ElementServices.AppServices"/>) and to element
    /// definitions creating cards or contributing actions (<c>context.Board.AppServices</c>); null in tests.
    /// </summary>
    public IServiceProvider? AppServices { get; }

    /// <summary>
    /// Asks the user to approve a change an element is about to make to their content (rule 8: preview, then apply).
    /// True when approved; true without asking only where no dialog exists (unit tests).
    /// </summary>
    public Task<bool> ConfirmChangeAsync(string title, string message, string confirmLabel = "Apply") =>
        _dialogService is null
            ? Task.FromResult(true)
            : _dialogService.ConfirmAsync(title, message, confirmLabel, "Cancel", DialogTone.Info);

    /// <summary>Prompts and pickers elements use outside creation (e.g. a portal's "Change Target Pad…"); set by the main window's view model.</summary>
    public IElementCreationServices? CreationServices { get; set; }

    /// <summary>Current title of a pad by id (portal cards show it live); set by the main window's view model.</summary>
    public Func<Guid, string?>? BoardTitleResolver { get; set; }

    /// <summary>The live title of pad <paramref name="boardId"/>, or null when unknown or deleted.</summary>
    public string? ResolveBoardTitle(Guid? boardId) => boardId is { } id ? BoardTitleResolver?.Invoke(id) : null;

    /// <summary>Portal cards re-read their target pad's title (after a pad rename, and when a pad loads).</summary>
    public async Task RefreshPortalTitlesAsync()
    {
        foreach (BoardPortalElementViewModel portal in Items.OfType<BoardPortalElementViewModel>().ToList())
        {
            await portal.SyncTargetTitleAsync();
        }
    }

    /// <summary>"Can this AI action run here?": disables AI actions that cannot run, with the reason and fix (rule 5).</summary>
    public AiActionReadiness AiActions { get; }

    /// <summary>Features that add actions to single rows of list cards.</summary>
    public IList<IListRowActionProvider> ListRowActionProviders { get; } = [];

    /// <summary>
    /// App features and element types that add actions to every card (see <see cref="ICardActionProvider"/>). Element
    /// definitions implementing it (GIF "React with a GIF…", QR "QR Code from This Link"…) are registered from the registry.
    /// </summary>
    public IList<ICardActionProvider> CardActionProviders { get; } =
        new List<ICardActionProvider>(ElementRegistry.Default.All.OfType<ICardActionProvider>());

    /// <summary>The action context elements build their actions with (board commands + current preferences).</summary>
    public ElementActionContext CreateActionContext() =>
        new(this, _settings.Current.EnableAiFeatures, OpenPreviewOnDoubleClick);

    void IElementHost.SelectElement(CanvasItemViewModel element, bool additive) => SelectItem(element, additive);

    Task IElementHost.CommitElementEditAsync(CanvasItemViewModel element) =>
        RunGuardedAsync("Save Card", () => element.IsMinimal && string.IsNullOrWhiteSpace(element.TextContent)
            ? DiscardEmptyMinimalNoteAsync(element)
            : SaveItemTextAsync(element));

    Task IElementHost.SaveElementAsync(CanvasItemViewModel element) =>
        RunGuardedAsync("Save Card", () => SaveCardsAsync($"Edit “{element.Title}”", [element.Model]));

    Task IElementHost.SaveElementTitleAsync(CanvasItemViewModel element) =>
        RunGuardedAsync("Rename Card", () => SaveItemTitleAsync(element));

    Task IElementHost.ToggleElementFoldAsync(CanvasItemViewModel element) =>
        RunGuardedAsync("Fold Card", () => ToggleItemFoldAsync(element));

    Task IElementHost.ToggleElementTaskDoneAsync(CanvasItemViewModel element) =>
        RunGuardedAsync("Complete Task", () => ToggleItemTaskDoneAsync(element));

    Task<string?> IElementHost.PromptAsync(string title, string message, string initialValue) =>
        _dialogService is null
            ? Task.FromResult<string?>(null)
            : _dialogService.PromptAsync(title, message, initialValue, string.Empty, "OK", "Cancel");

    Task IElementHost.CompleteFimAsync(CanvasItemViewModel element, string prefix, string suffix) =>
        RunGuardedAsync("Idrak FIM Complete", () => CompleteFimAtCursorAsync(element, prefix, suffix));

    private async Task RunGuardedAsync(string operation, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ReportFault(operation, ex);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_batchEnrichment is not null)
        {
            _batchEnrichment.ItemEnriched -= OnBatchItemEnriched;
        }

        if (_tokenCounter is not null)
        {
            _tokenCounter.EstimatesChanged -= OnTokenEstimatesChanged;
        }

        AnswerPreviews.CancelAll();
        AiActions.Dispose();
        _settings.SettingsChanged -= OnSettingsChanged;
        CancelPendingViewportSave();
        ClearItemsAndConnections();
    }

    // =========================================================================
    // Level 2 Spatial Canvas Workflows (L2.01-L2.21)
    // =========================================================================

    /// <summary>Materializes a Prompt-to-Spatial-Mind-Map graph into positioned cards + labeled edges (L2.01).</summary>
    public async Task<IReadOnlyList<CanvasItemViewModel>> MaterializeMindMapAsync(
        MindMapGraphResult graph,
        double centerX,
        double centerY)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (ActiveBoard is null || graph.Nodes.Count == 0)
        {
            return [];
        }

        IReadOnlyDictionary<string, PositionedMindMapNode> layout =
            SpatialGraphService.ComputeMindMapLayout(centerX - 130, centerY - 75, graph.Nodes, graph.Edges);

        var createdByKey = new Dictionary<string, CanvasItemViewModel>(StringComparer.OrdinalIgnoreCase);
        var createdList = new List<CanvasItemViewModel>(graph.Nodes.Count);

        foreach (MindMapNodeSpec spec in graph.Nodes)
        {
            PositionedMindMapNode placed = layout[spec.Key];
            CanvasItemType itemType = Enum.TryParse(spec.ItemTypeHint, ignoreCase: true, out CanvasItemType parsedType)
                ? parsedType
                : CanvasItemType.Text;
            (double w, double h) = FileTypeClassifier.GetDefaultSize(itemType);

            CanvasItem entity = CanvasItem.Create(
                ActiveBoard.Id,
                itemType,
                spec.Title,
                CanvasRect.Create(SnapCoordinate(placed.X), SnapCoordinate(placed.Y), w, h),
                StorageMode.Inline,
                _clock.UtcNow,
                textContent: spec.Content,
                zIndex: GetNextZIndex(),
                accentColor: spec.AccentColorHex,
                borderColor: spec.AccentColorHex);

            await _selectionService.SaveMovedItemsAsync([entity]);
            CanvasItemViewModel vm = AddItemViewModel(entity);
            createdByKey[spec.Key] = vm;
            createdList.Add(vm);
        }

        foreach (MindMapEdgeSpec edge in graph.Edges)
        {
            if (createdByKey.TryGetValue(edge.FromKey, out CanvasItemViewModel? src)
                && createdByKey.TryGetValue(edge.ToKey, out CanvasItemViewModel? dst)
                && src.Id != dst.Id)
            {
                await AddConnectionAsync(src, dst, edge.Label, ConnectionStyle.Curved);
            }
        }

        ClearSelection();
        foreach (CanvasItemViewModel vm in createdList)
        {
            vm.IsSelected = true;
        }

        PrimarySelectedItem = createdList.FirstOrDefault();
        OnPropertyChanged(nameof(HasSelection));
        ((AsyncRelayCommand)DeleteSelectedCommand).NotifyCanExecuteChanged();
        return createdList;
    }

    /// <summary>
    /// Branches a conversation from <paramref name="source"/> by traversing its ancestor CanvasConnection DAG chain (L2.03)
    /// and optionally spawning a collapsed minimal Reasoning Trace child card with dashed edge (L2.02).
    /// </summary>
    public async Task BranchConversationAsync(CanvasItemViewModel source, string? promptOverride = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!EnsureAiEnabled() || ActiveBoard is null)
        {
            return;
        }

        if (_spatialConversation is null)
        {
            ReportAiFailure("Branch Conversation", AiResult<BranchedReplyResult>.NotConfigured());
            return;
        }

        string branchPrompt = !string.IsNullOrWhiteSpace(promptOverride)
            ? promptOverride.Trim()
            : string.IsNullOrWhiteSpace(source.TextContent)
                ? source.Title
                : source.TextContent!;

        IReadOnlyList<CanvasItem> allEntities = Items.Select(i => i.Model).ToList();
        IReadOnlyList<CanvasConnection> allEdges = Connections.Select(c => c.Model).ToList();
        IReadOnlyList<ConversationTurnInput> chain =
            SpatialGraphService.BuildAncestorConversationChain(source.Id, allEntities, allEdges);

        // The chain ends with the source card itself; when its text is the prompt, send it once (as the new turn).
        IReadOnlyList<ConversationTurnInput> ancestorHistory = string.IsNullOrWhiteSpace(promptOverride) && chain.Count > 0
            ? chain.Take(chain.Count - 1).ToList()
            : chain;

        bool enableThink = _settings.Current.EnableThinkingReasoningCards;
        using IOperationHandle op = _operations.Begin("Branching AI Thread (Idrak)", source.Title);
        AiResult<BranchedReplyResult> result = await AnswerPreviews.RunAsync(
            "Branch conversation",
            (preview, ct) => _spatialConversation.GenerateBranchedReplyAsync(ancestorHistory, branchPrompt, enableThink, preview, ct))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                op.Fail(result.Message ?? "Branch conversation failed");
                ReportAiFailure("Branch Conversation", result);
                return;
            }

            BranchedReplyResult reply = result.Value!;
            double replyX = SnapCoordinate(source.X + source.Width + 60);
            double replyY = SnapCoordinate(source.Y);
            CanvasItemViewModel? replyCard = await CreateTextNoteWithContentAsync(
                replyX,
                replyY,
                $"AI Reply: {source.Title}",
                reply.Answer,
                select: true);

            if (replyCard is not null)
            {
                await AddConnectionAsync(source, replyCard, "Branch", ConnectionStyle.Curved);

                if (enableThink && !string.IsNullOrWhiteSpace(reply.ReasoningTrace))
                {
                    CanvasItem reasoningEntity = CanvasItem.Create(
                        ActiveBoard.Id,
                        CanvasItemType.Text,
                        "Reasoning Trace",
                        CanvasRect.Create(SnapCoordinate(replyX), SnapCoordinate(replyY + replyCard.Height + 28), 240, 120),
                        StorageMode.Inline,
                        _clock.UtcNow,
                        textContent: reply.ReasoningTrace,
                        zIndex: GetNextZIndex(),
                        accentColor: "#64748B",
                        isMinimal: true,
                        isCollapsed: true);

                    await _selectionService.SaveMovedItemsAsync([reasoningEntity]);
                    CanvasItemViewModel reasoningVm = AddItemViewModel(reasoningEntity);
                    await AddConnectionAsync(replyCard, reasoningVm, "Reasoning", ConnectionStyle.Dashed);
                }
            }

            op.Complete("Branch reply created");
            _notifications.Publish(
                "Branch Reply Ready",
                string.IsNullOrWhiteSpace(reply.ReasoningTrace)
                    ? "Created linked branch reply card."
                    : "Created branch reply + collapsed Reasoning Trace card.",
                ToastSeverity.Success,
                NotificationCategory.Feature);
        });
    }

    private async Task RectifyPrimaryImageAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Deskew Image", AiResult<byte[]>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Deskewing image (Idrak.Vision)", item.Title);
        AiResult<byte[]> result = await Task.Run(() => _spatialVision.RectifyPerspectiveAsync(item.ResolvedFilePath)).ConfigureAwait(false);
        await ApplyTransformedVaultImageAsync(item, result, "Deskewed", op, "Deskew Image");
    }

    private async Task NormalizePrimaryScanAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Normalize Scan", AiResult<byte[]>.NotConfigured());
            return;
        }

        bool darkTarget = _settings.Current.IsDarkTheme;
        using IOperationHandle op = _operations.Begin("Normalizing scan lighting", item.Title);
        AiResult<byte[]> result = await Task.Run(() => _spatialVision.NormalizeScanLightingAsync(item.ResolvedFilePath, darkTarget)).ConfigureAwait(false);
        await ApplyTransformedVaultImageAsync(item, result, "Normalized Scan", op, "Normalize Scan");
    }

    private async Task IsolatePrimaryInkAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Isolate Ink", AiResult<byte[]>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Isolating foreground ink", item.Title);
        AiResult<byte[]> result = await Task.Run(() => _spatialVision.IsolateForegroundInkAsync(item.ResolvedFilePath)).ConfigureAwait(false);
        await SpawnVaultImageChildAsync(item, result, $"Ink: {item.Title}", "Ink Cutout", op, "Isolate Ink");
    }

    private async Task CutoutPrimarySubjectAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Cutout Subject", AiResult<byte[]>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Creating subject alpha cutout", item.Title);
        AiResult<byte[]> result = await Task.Run(() => _spatialVision.CutoutSubjectMaskAsync(item.ResolvedFilePath)).ConfigureAwait(false);
        await SpawnVaultImageChildAsync(item, result, $"Cutout: {item.Title}", "Subject Cutout", op, "Cutout Subject");
    }

    private async Task SplitPrimaryImageRegionsAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Split UI Regions", AiResult<IReadOnlyList<CroppedRegionResult>>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Splitting screenshot regions", item.Title);
        AiResult<IReadOnlyList<CroppedRegionResult>> result = await Task.Run(() => _spatialVision.DetectAndCropUiRegionsAsync(item.ResolvedFilePath)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess || result.Value!.Count == 0)
            {
                op.Fail(result.Message ?? "No regions detected");
                ReportAiFailure("Split UI Regions", result);
                return;
            }

            double startX = item.X + item.Width + 50;
            double startY = item.Y;
            for (int i = 0; i < result.Value.Count; i++)
            {
                CroppedRegionResult region = result.Value[i];
                string relPath = await _vault.SaveBytesAsync(ActiveBoard.Id, ".png", region.PngBytes);
                double cardW = Math.Clamp(region.Width, 140, 320);
                double cardH = Math.Clamp(region.Height, 100, 240);
                double x = SnapCoordinate(startX + (i % 3) * (cardW + 24));
                double y = SnapCoordinate(startY + (i / 3) * (cardH + 28));

                CanvasItem child = CanvasItem.Create(
                    ActiveBoard.Id,
                    CanvasItemType.Image,
                    region.Label,
                    CanvasRect.Create(x, y, cardW, cardH),
                    StorageMode.VaultManaged,
                    _clock.UtcNow,
                    filePath: relPath,
                    originalFileName: Path.GetFileName(relPath),
                    mimeType: "image/png",
                    fileSizeBytes: region.PngBytes.LongLength,
                    zIndex: GetNextZIndex());

                await _selectionService.SaveMovedItemsAsync([child]);
                CanvasItemViewModel childVm = AddItemViewModel(child);
                await AddConnectionAsync(item, childVm, "Region", ConnectionStyle.Curved);
            }

            op.Complete($"Split {result.Value.Count} region(s)");
            _notifications.Publish("UI Regions Split", $"Created {result.Value.Count} cropped child image card(s).", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private async Task ClassifyPrimaryImageGridAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Classify Grid", AiResult<IReadOnlyList<ClassifiedGridSymbol>>.NotConfigured());
            return;
        }

        using IOperationHandle op = _operations.Begin("Classifying handwritten grid", item.Title);
        AiResult<IReadOnlyList<ClassifiedGridSymbol>> result = await Task.Run(() => _spatialVision.ClassifyGridAndSymbolsAsync(item.ResolvedFilePath)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess || result.Value!.Count == 0)
            {
                op.Fail(result.Message ?? "No grid symbols detected");
                ReportAiFailure("Classify Grid", result);
                return;
            }

            bool hasCheckboxes = result.Value.Any(s => s.IsCheckbox);
            CanvasItemType targetType = hasCheckboxes ? CanvasItemType.TaskList : CanvasItemType.Text;
            string body = string.Join(Environment.NewLine, result.Value.Select(s =>
                hasCheckboxes
                    ? $"- [{(s.IsChecked ? 'x' : ' ')}] {s.Label} ({s.Confidence:P0})"
                    : $"• #{s.Index}: {s.Label} ({s.Confidence:P0}) [{s.X},{s.Y}]"));

            (double w, double h) = FileTypeClassifier.GetDefaultSize(targetType);
            CanvasItem created = CanvasItem.Create(
                ActiveBoard.Id,
                targetType,
                $"Grid: {item.Title}",
                CanvasRect.Create(SnapCoordinate(item.X + item.Width + 44), SnapCoordinate(item.Y), w, h),
                StorageMode.Inline,
                _clock.UtcNow,
                textContent: body,
                zIndex: GetNextZIndex());

            await _selectionService.SaveMovedItemsAsync([created]);
            CanvasItemViewModel vm = AddItemViewModel(created);
            await AddConnectionAsync(item, vm, "Classified", ConnectionStyle.Curved);
            SelectItem(vm, additive: false);

            op.Complete($"Classified {result.Value.Count} item(s)");
            _notifications.Publish("Grid Classified", $"Created {targetType} card with {result.Value.Count} symbol(s).", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private async Task ApplyPrimaryImagePaletteAsync()
    {
        if (PrimarySelectedItem is not { IsImageCard: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialVision is null)
        {
            ReportAiFailure("Palette Harmony", AiResult<BoardPaletteHarmony>.NotConfigured());
            return;
        }

        bool darkSurface = _settings.Current.IsDarkTheme;
        using IOperationHandle op = _operations.Begin("Sampling palette harmony", item.Title);
        AiResult<BoardPaletteHarmony> result = await Task.Run(() => _spatialVision.SamplePaletteHarmonyAsync(item.ResolvedFilePath, darkSurface)).ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                op.Fail(result.Message ?? "Palette sampling failed");
                ReportAiFailure("Palette Harmony", result);
                return;
            }

            BoardPaletteHarmony palette = result.Value!;
            var targets = new HashSet<CanvasItemViewModel>(GetSelectedItems()) { item };
            foreach (ConnectionViewModel conn in Connections)
            {
                if (conn.Source.Id == item.Id)
                {
                    targets.Add(conn.Target);
                }
                else if (conn.Target.Id == item.Id)
                {
                    targets.Add(conn.Source);
                }
            }

            DateTimeOffset now = _clock.UtcNow;
            var modified = new List<CanvasItem>(targets.Count);
            foreach (CanvasItemViewModel target in targets)
            {
                target.Model.SetAccentColor(palette.AccentColorHex, now);
                target.Model.SetBorderColor(palette.BorderColorHex, now);
                if (!target.IsImageCard)
                {
                    target.Model.SetBackgroundColor(palette.BackgroundColorHex, now);
                }

                target.RefreshFromModel();
                modified.Add(target.Model);
            }

            await _selectionService.SaveMovedItemsAsync(modified);
            op.Complete($"Applied to {modified.Count} card(s)");
            _notifications.Publish(
                "Palette Harmony Applied",
                $"Styled {modified.Count} card(s) ({palette.AccentColorHex}, {palette.ContrastRatio:0.0}:1 contrast).",
                ToastSeverity.Success,
                NotificationCategory.Feature);
        });
    }

    private async Task SplitPrimaryAudioBySilenceAsync()
    {
        if (PrimarySelectedItem is not { CanProcessAudio: true } item || ActiveBoard is null || string.IsNullOrWhiteSpace(item.ResolvedFilePath))
        {
            return;
        }

        if (_spatialAudio is null)
        {
            ReportAiFailure("Split Audio", AiResult<IReadOnlyList<SplitAudioSegmentResult>>.NotConfigured());
            return;
        }

        double minSilence = _settings.Current.SilenceSplitMinSilenceSeconds;
        using IOperationHandle op = _operations.Begin("Splitting audio by silence", item.Title);
        AiResult<IReadOnlyList<SplitAudioSegmentResult>> result = await Task.Run(() =>
            _spatialAudio.SplitAudioBySilenceAsync(ActiveBoard.Id, item.ResolvedFilePath, minSilence))
            .ConfigureAwait(false);

        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess || result.Value!.Count == 0)
            {
                op.Fail(result.Message ?? "Audio split failed");
                ReportAiFailure("Split Audio", result);
                return;
            }

            CanvasItemViewModel prev = item;
            (double w, double h) = FileTypeClassifier.GetDefaultSize(CanvasItemType.Audio);
            for (int i = 0; i < result.Value.Count; i++)
            {
                SplitAudioSegmentResult seg = result.Value[i];
                double x = SnapCoordinate(item.X + ((i + 1) * (w + 36)));
                double y = SnapCoordinate(item.Y);
                CanvasItem clip = CanvasItem.Create(
                    ActiveBoard.Id,
                    CanvasItemType.Audio,
                    $"{item.Title} • Part {seg.Index}",
                    CanvasRect.Create(x, y, w, h),
                    StorageMode.VaultManaged,
                    _clock.UtcNow,
                    filePath: seg.VaultRelativePath,
                    originalFileName: Path.GetFileName(seg.VaultRelativePath),
                    mimeType: "audio/wav",
                    fileSizeBytes: seg.FileSizeBytes,
                    durationMs: (long)Math.Round(seg.DurationSeconds * 1000.0),
                    zIndex: GetNextZIndex());

                await _selectionService.SaveMovedItemsAsync([clip]);
                CanvasItemViewModel clipVm = AddItemViewModel(clip);
                await AddConnectionAsync(prev, clipVm, $"#{seg.Index}", ConnectionStyle.Curved);
                prev = clipVm;
            }

            op.Complete($"Split into {result.Value.Count} clip(s)");
            _notifications.Publish("Audio Split", $"Created {result.Value.Count} sequential Audio cards.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private Task SynthesizeSpeechFromPrimaryAsync()
    {
        if (PrimarySelectedItem is null)
        {
            return Task.CompletedTask;
        }

        string text = string.IsNullOrWhiteSpace(PrimarySelectedItem.TextContent)
            ? PrimarySelectedItem.Title
            : PrimarySelectedItem.TextContent!;
        return SynthesizeSpeechCardAsync(text, PrimarySelectedItem);
    }

    /// <summary>Synthesizes <paramref name="text"/> via VITS TTS into a playable Audio card on the board (L2.18).</summary>
    public async Task<CanvasItemViewModel?> SynthesizeSpeechCardAsync(
        string text,
        CanvasItemViewModel? sourceCard = null,
        double? targetX = null,
        double? targetY = null)
    {
        if (!EnsureAiEnabled() || ActiveBoard is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (_spatialAudio is null)
        {
            ReportAiFailure("Neural TTS", AiResult<SpeechSynthesisResult>.NotConfigured());
            return null;
        }

        using IOperationHandle op = _operations.Begin("Synthesizing Neural TTS (VITS)", sourceCard?.Title ?? "Text Card");
        AiResult<SpeechSynthesisResult> result = await Task.Run(() =>
            _spatialAudio.SynthesizeSpeechAsync(ActiveBoard.Id, text, _settings.Current.DefaultRtlText ? "ar" : null))
            .ConfigureAwait(false);

        CanvasItemViewModel? createdVm = null;
        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess)
            {
                op.Fail(result.Message ?? "Neural TTS failed");
                ReportAiFailure("Neural TTS", result);
                return;
            }

            SpeechSynthesisResult tts = result.Value!;
            (double w, double h) = FileTypeClassifier.GetDefaultSize(CanvasItemType.Audio);
            double x = SnapCoordinate(targetX ?? (sourceCard is not null ? sourceCard.X + sourceCard.Width + 44 : GetViewportCenterWorld().X - w * 0.5));
            double y = SnapCoordinate(targetY ?? (sourceCard is not null ? sourceCard.Y : GetViewportCenterWorld().Y - h * 0.5));

            CanvasItem audioItem = CanvasItem.Create(
                ActiveBoard.Id,
                CanvasItemType.Audio,
                sourceCard is not null ? $"Voice: {sourceCard.Title}" : "Neural Voice Note",
                CanvasRect.Create(x, y, w, h),
                StorageMode.VaultManaged,
                _clock.UtcNow,
                filePath: tts.VaultRelativePath,
                originalFileName: Path.GetFileName(tts.VaultRelativePath),
                mimeType: "audio/wav",
                fileSizeBytes: tts.FileSizeBytes,
                durationMs: tts.DurationMs,
                zIndex: GetNextZIndex());

            await _selectionService.SaveMovedItemsAsync([audioItem]);
            createdVm = AddItemViewModel(audioItem);
            if (sourceCard is not null)
            {
                await AddConnectionAsync(sourceCard, createdVm, "Voice", ConnectionStyle.Curved);
            }

            SelectItem(createdVm, additive: false);
            op.Complete("Voice card ready");
            _notifications.Publish("Voice Note Generated", "Synthesized playable VITS Audio card.", ToastSeverity.Success, NotificationCategory.Feature);
        });

        return createdVm;
    }

    private void BatchEnrichSelected()
    {
        if (!EnsureAiEnabled())
        {
            return;
        }

        IReadOnlyList<CanvasItem> selected = GetSelectedItems().Select(i => i.Model).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        EnqueueForBatchEnrichment(selected);
    }

    private void EnqueueForBatchEnrichment(IReadOnlyList<CanvasItem> items)
    {
        if (_batchEnrichment is null || items.Count == 0)
        {
            return;
        }

        // Only cards the queue can read text from (images: line OCR, audio: tiny Whisper).
        var requests = items
            .Where(IsBatchEnrichable)
            .Select(i => new BatchEnrichItemRequest(i.BoardId, i.Id, i.ItemType, _vault.ResolveAbsolutePath(i.FilePath!), i.TextContent, i.Title))
            .ToList();

        if (requests.Count == 0)
        {
            _notifications.Publish("Batch Enrichment", "None of these cards are images or audio clips, so there is no text to extract.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        _batchEnrichment.EnqueueItems(requests);
        _notifications.Publish("Batch Enrichment Queued", $"Extracting text from {requests.Count} card(s) in the background (OCR, transcripts).", ToastSeverity.Info, NotificationCategory.Feature);
    }

    private static bool IsBatchEnrichable(CanvasItem item) =>
        item.ItemType is CanvasItemType.Image or CanvasItemType.Audio
        && !string.IsNullOrWhiteSpace(item.FilePath);

    private void OnBatchItemEnriched(BatchItemEnrichedEvent evt)
    {
        _ = _deliveryBus.RunOnUiAsync(async () =>
        {
            try
            {
                CanvasItemViewModel? vm = Items.FirstOrDefault(i => i.Id == evt.ItemId);
                if (vm is null || !string.IsNullOrWhiteSpace(vm.TextContent)
                    || !await ReviewAiResultAsync("Background text extraction", vm.Title, evt.ExtractedText))
                {
                    return;
                }

                vm.Model.UpdateText(evt.ExtractedText, _clock.UtcNow);
                vm.RefreshFromModel();
                await _selectionService.SaveMovedItemsAsync([vm.Model]);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Applying batch-enriched text to item {ItemId} failed.", evt.ItemId);
            }
        });
    }

    private async Task ApplyTransformedVaultImageAsync(
        CanvasItemViewModel item,
        AiResult<byte[]> result,
        string actionLabel,
        IOperationHandle op,
        string featureName)
    {
        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess || ActiveBoard is null)
            {
                op.Fail(result.Message ?? $"{actionLabel} failed");
                ReportAiFailure(featureName, result);
                return;
            }

            // Rule 8: the transformed picture replaces the card's image only after the user applies it.
            if (!await ReviewAiResultAsync(featureName, item.Title, $"{actionLabel} image ready ({result.Value!.LongLength / 1024.0:0} KB). Apply replaces this card's image; the original file is kept."))
            {
                op.Complete("Discarded");
                return;
            }

            string relPath = await _vault.SaveBytesAsync(ActiveBoard.Id, ".png", result.Value!);
            item.Model.ConvertToVaultManaged(relPath, result.Value!.LongLength, _clock.UtcNow);
            await _selectionService.SaveMovedItemsAsync([item.Model]);
            item.RefreshFromModel();
            item.ReloadThumbnail();
            RefreshSelectionCommandStates();
            op.Complete($"{actionLabel} saved");
            _notifications.Publish(featureName, $"{actionLabel} saved in local vault.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    private async Task SpawnVaultImageChildAsync(
        CanvasItemViewModel source,
        AiResult<byte[]> result,
        string title,
        string edgeLabel,
        IOperationHandle op,
        string featureName)
    {
        await _deliveryBus.RunOnUiAsync(async () =>
        {
            if (!result.IsSuccess || ActiveBoard is null)
            {
                op.Fail(result.Message ?? $"{featureName} failed");
                ReportAiFailure(featureName, result);
                return;
            }

            string relPath = await _vault.SaveBytesAsync(ActiveBoard.Id, ".png", result.Value!);
            CanvasItem child = CanvasItem.Create(
                ActiveBoard.Id,
                CanvasItemType.Image,
                title,
                CanvasRect.Create(SnapCoordinate(source.X + source.Width + 44), SnapCoordinate(source.Y), source.Width, source.Height),
                StorageMode.VaultManaged,
                _clock.UtcNow,
                filePath: relPath,
                originalFileName: Path.GetFileName(relPath),
                mimeType: "image/png",
                fileSizeBytes: result.Value!.LongLength,
                zIndex: GetNextZIndex());

            await _selectionService.SaveMovedItemsAsync([child]);
            CanvasItemViewModel childVm = AddItemViewModel(child);
            await AddConnectionAsync(source, childVm, edgeLabel, ConnectionStyle.Curved);
            SelectItem(childVm, additive: false);
            op.Complete($"{edgeLabel} created");
            _notifications.Publish(featureName, $"Created linked {edgeLabel} card.", ToastSeverity.Success, NotificationCategory.Feature);
        });
    }

    /// <summary>
    /// Shows and selects a card that another service already created and saved on the active board (GIF picker,
    /// cut-out stickers).
    /// </summary>
    public CanvasItemViewModel AddSavedItem(CanvasItem item, bool select = true)
    {
        ArgumentNullException.ThrowIfNull(item);
        CanvasItemViewModel vm = AddItemViewModel(item);
        if (select)
        {
            SelectItem(vm, additive: false);
        }

        return vm;
    }

    /// <summary>Creates a persisted connection between two cards on the active board.</summary>
    public Task ConnectCardsAsync(
        CanvasItemViewModel source,
        CanvasItemViewModel target,
        string? label = null,
        ConnectionStyle style = ConnectionStyle.Curved) =>
        AddConnectionAsync(source, target, label, style);

    // WAVE2-MERGE: internal (was private) so the Checker can link result cards to their source cards.
    internal async Task AddConnectionAsync(
        CanvasItemViewModel source,
        CanvasItemViewModel target,
        string? label,
        ConnectionStyle style)
    {
        if (ActiveBoard is null || source.Id == target.Id)
        {
            return;
        }

        CanvasConnection conn = await _capture.ConnectItemsAsync(ActiveBoard.Id, source.Id, target.Id, label, style);
        Connections.Add(new ConnectionViewModel(conn, source, target));
    }
}
