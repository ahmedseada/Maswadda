using System.Globalization;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Services;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>
/// ViewModel backing the Settings drawer, binding all <see cref="AppSettings"/> preferences
/// (Appearance, Canvas, Storage, Media, and Phase 2 Idrak AI controls) to <see cref="ISettingsService"/>.
/// </summary>
public sealed class SettingsViewModel : DrawerViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IAiCapabilities _aiCapabilities;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IComputeDeviceCatalogPort? _deviceCatalog;
    private readonly IModelLeaseManagerPort? _leaseManager;

    private AppTheme _selectedTheme;
    private bool _defaultRtlText;
    private double _defaultFontSize;
    private bool _showToastNotifications;
    private int _toastDurationSeconds;
    private bool _defaultGridSnap;
    private double _gridSize;
    private double _zoomStep;
    private bool _confirmBeforeDelete;
    private bool _openPreviewOnDoubleClick;
    private StorageMode _defaultDroppedFileStorage;
    private int _maxInlineTextPreviewKb;
    private bool _verboseLogging;
    private bool _autoPlayMediaInPreview;
    private int _maxVoiceNoteMinutes;
    private bool _enableAiFeatures;
    private bool _enableVoiceTranscription;
    private bool _enableImageAndPdfOcr;
    private bool _enableSmartSummariesAndRewrite;
    private bool _enableSemanticAutoConnect;
    private bool _enableLocalRagSearch;
    private bool _enableSpeculativeDecoding;
    private string? _speculativeDraftModelName;
    private bool _autoCompactLargeVaultImages;
    private bool _keepTinyModelsWarm;
    private int _heavyModelIdleMinutes;
    private IdrakComputeDevice _preferredIdrakDevice;
    private IdrakComputeDevice _textModelDevice;
    private IdrakComputeDevice _visionModelDevice;
    private IdrakComputeDevice _speechModelDevice;
    private IdrakComputeDevice _embeddingModelDevice;
    private string? _idrakModelsDirectory;
    private bool _enableThinkingReasoningCards;
    private bool _enableBatchDropEnrichment;
    private double _liveDictationStepSeconds;
    private double _liveDictationSilenceSeconds;
    private double _silenceSplitMinSilenceSeconds;
    private StudySheetPaperStyle _defaultStudySheetPaperStyle;
    private string _detectedDevicesSummary = "CPU";
    private string _loadedModelsSummary = "No models currently loaded";

    public SettingsViewModel(
        ISettingsService settingsService,
        IAiCapabilities aiCapabilities,
        IShellLauncherPort shellLauncher,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<SettingsViewModel> logger,
        IComputeDeviceCatalogPort? deviceCatalog = null,
        IModelLeaseManagerPort? leaseManager = null,
        ModelArenaLauncher? arenaLauncher = null)
    {
        _settingsService = settingsService;
        _aiCapabilities = aiCapabilities;
        _shellLauncher = shellLauncher;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _logger = logger;
        _deviceCatalog = deviceCatalog;
        _leaseManager = leaseManager;

        OpenSettingsCommand = new RelayCommand(Open, onError: ex => _notifications.ReportCrash("Open Settings", ex));
        CloseSettingsCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Settings", ex));
        SaveCommand = new AsyncRelayCommand(SaveAsync, onError: ex => _notifications.ReportCrash("Save Settings", ex));
        ResetToDefaultsCommand = new AsyncRelayCommand(ResetToDefaultsAsync, onError: ex => _notifications.ReportCrash("Reset Settings", ex));
        OpenDataFolderCommand = new RelayCommand(() => OpenDirectory(DataDirectory, "Data"), onError: ex => _notifications.ReportCrash("Open Data Folder", ex));
        OpenLogsFolderCommand = new RelayCommand(() => OpenDirectory(LogsDirectory, "Logs"), onError: ex => _notifications.ReportCrash("Open Logs Folder", ex));
        BrowseModelsDirectoryCommand = new RelayCommand(BrowseModelsDirectory, onError: ex => _notifications.ReportCrash("Browse Models Directory", ex));
        RefreshHardwareInfoCommand = new RelayCommand(RefreshHardwareInfo, onError: ex => _notifications.ReportCrash("Inspect Hardware", ex));
        UnloadIdleModelsCommand = new AsyncRelayCommand(UnloadIdleModelsAsync, onError: ex => _notifications.ReportCrash("Unload Idle Models", ex));

        // WAVE2-MERGE: (N model-arena) Settings → AI & Models "Compare models" (ModelArenaActions.SettingsCompare) for B2's Settings page.
        OpenModelArenaCommand = new RelayCommand(
            () => arenaLauncher?.Open(),
            () => arenaLauncher is not null,
            ex => _notifications.ReportCrash("Open Model Arena", ex));

        LoadFromModel(_settingsService.Current);
        RefreshHardwareInfo();
    }

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Enum.GetValues<AppTheme>();

    public IReadOnlyList<StorageMode> DroppedFileStorageModes { get; } =
        [StorageMode.ExternalLinked, StorageMode.VaultManaged];

    public IReadOnlyList<IdrakComputeDevice> ComputeDevices { get; } =
        Enum.GetValues<IdrakComputeDevice>();

    public IReadOnlyList<StudySheetPaperStyle> StudySheetPaperStyles { get; } =
        Enum.GetValues<StudySheetPaperStyle>();

    public ICommand OpenSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand ResetToDefaultsCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }
    public ICommand BrowseModelsDirectoryCommand { get; }
    public ICommand RefreshHardwareInfoCommand { get; }
    public ICommand UnloadIdleModelsCommand { get; }
    public ICommand OpenModelArenaCommand { get; }
    public string CompareModelsLabel => ModelArenaActions.SettingsCompare.Label;
    public string CompareModelsTooltip => ModelArenaActions.SettingsCompare.Tooltip;

    public string DataDirectory => MaswaddaStorageOptions.Default.DataDirectory;
    public string VaultDirectory => MaswaddaStorageOptions.Default.VaultDirectory;
    public string LogsDirectory => MaswaddaStorageOptions.Default.LogsDirectory;

    // Appearance & Typography
    public AppTheme SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (SetProperty(ref _selectedTheme, value))
            {
                OnPropertyChanged(nameof(IsDarkTheme));
            }
        }
    }

    public bool IsDarkTheme
    {
        get => _selectedTheme != AppTheme.Light;
        set => SelectedTheme = value
            ? (_selectedTheme == AppTheme.Light ? AppTheme.Dark : _selectedTheme)
            : AppTheme.Light;
    }

    public bool DefaultRtlText
    {
        get => _defaultRtlText;
        set => SetProperty(ref _defaultRtlText, value);
    }

    public double DefaultFontSize
    {
        get => _defaultFontSize;
        set => SetProperty(ref _defaultFontSize, Math.Clamp(value, 10.0, 28.0));
    }

    public bool ShowToastNotifications
    {
        get => _showToastNotifications;
        set => SetProperty(ref _showToastNotifications, value);
    }

    public int ToastDurationSeconds
    {
        get => _toastDurationSeconds;
        set => SetProperty(ref _toastDurationSeconds, Math.Clamp(value, 2, 30));
    }

    // Canvas & Interaction
    public bool DefaultGridSnap
    {
        get => _defaultGridSnap;
        set => SetProperty(ref _defaultGridSnap, value);
    }

    public double GridSize
    {
        get => _gridSize;
        set => SetProperty(ref _gridSize, Math.Clamp(value, 8.0, 96.0));
    }

    public double ZoomStep
    {
        get => _zoomStep;
        set => SetProperty(ref _zoomStep, Math.Clamp(value, 0.05, 0.50));
    }

    public bool ConfirmBeforeDelete
    {
        get => _confirmBeforeDelete;
        set => SetProperty(ref _confirmBeforeDelete, value);
    }

    public bool OpenPreviewOnDoubleClick
    {
        get => _openPreviewOnDoubleClick;
        set => SetProperty(ref _openPreviewOnDoubleClick, value);
    }

    // Storage & Capture
    public StorageMode DefaultDroppedFileStorage
    {
        get => _defaultDroppedFileStorage;
        set => SetProperty(ref _defaultDroppedFileStorage, value);
    }

    public int MaxInlineTextPreviewKb
    {
        get => _maxInlineTextPreviewKb;
        set => SetProperty(ref _maxInlineTextPreviewKb, Math.Clamp(value, 16, 4096));
    }

    public bool VerboseLogging
    {
        get => _verboseLogging;
        set => SetProperty(ref _verboseLogging, value);
    }

    // Audio & Media
    public bool AutoPlayMediaInPreview
    {
        get => _autoPlayMediaInPreview;
        set => SetProperty(ref _autoPlayMediaInPreview, value);
    }

    public int MaxVoiceNoteMinutes
    {
        get => _maxVoiceNoteMinutes;
        set => SetProperty(ref _maxVoiceNoteMinutes, Math.Clamp(value, 1, 120));
    }

    // AI & Idrak (Phase 2 Controls)
    public bool EnableAiFeatures
    {
        get => _enableAiFeatures;
        set
        {
            if (SetProperty(ref _enableAiFeatures, value))
            {
                OnPropertyChanged(nameof(AiStatusSummary));
            }
        }
    }

    public bool EnableVoiceTranscription
    {
        get => _enableVoiceTranscription;
        set => SetProperty(ref _enableVoiceTranscription, value);
    }

    public bool EnableImageAndPdfOcr
    {
        get => _enableImageAndPdfOcr;
        set => SetProperty(ref _enableImageAndPdfOcr, value);
    }

    public bool EnableSmartSummariesAndRewrite
    {
        get => _enableSmartSummariesAndRewrite;
        set => SetProperty(ref _enableSmartSummariesAndRewrite, value);
    }

    public bool EnableSemanticAutoConnect
    {
        get => _enableSemanticAutoConnect;
        set => SetProperty(ref _enableSemanticAutoConnect, value);
    }

    public bool EnableLocalRagSearch
    {
        get => _enableLocalRagSearch;
        set => SetProperty(ref _enableLocalRagSearch, value);
    }

    public IdrakComputeDevice PreferredIdrakDevice
    {
        get => _preferredIdrakDevice;
        set => SetProperty(ref _preferredIdrakDevice, value);
    }

    public IdrakComputeDevice TextModelDevice
    {
        get => _textModelDevice;
        set => SetProperty(ref _textModelDevice, value);
    }

    public IdrakComputeDevice VisionModelDevice
    {
        get => _visionModelDevice;
        set => SetProperty(ref _visionModelDevice, value);
    }

    public IdrakComputeDevice SpeechModelDevice
    {
        get => _speechModelDevice;
        set => SetProperty(ref _speechModelDevice, value);
    }

    public IdrakComputeDevice EmbeddingModelDevice
    {
        get => _embeddingModelDevice;
        set => SetProperty(ref _embeddingModelDevice, value);
    }

    public bool EnableSpeculativeDecoding
    {
        get => _enableSpeculativeDecoding;
        set => SetProperty(ref _enableSpeculativeDecoding, value);
    }

    public string? SpeculativeDraftModelName
    {
        get => _speculativeDraftModelName;
        set => SetProperty(ref _speculativeDraftModelName, value);
    }

    public bool AutoCompactLargeVaultImages
    {
        get => _autoCompactLargeVaultImages;
        set => SetProperty(ref _autoCompactLargeVaultImages, value);
    }

    public bool KeepTinyModelsWarm
    {
        get => _keepTinyModelsWarm;
        set => SetProperty(ref _keepTinyModelsWarm, value);
    }

    public int HeavyModelIdleMinutes
    {
        get => _heavyModelIdleMinutes;
        set => SetProperty(ref _heavyModelIdleMinutes, Math.Clamp(value, -1, 240));
    }

    public string DetectedDevicesSummary
    {
        get => _detectedDevicesSummary;
        private set => SetProperty(ref _detectedDevicesSummary, value);
    }

    public string LoadedModelsSummary
    {
        get => _loadedModelsSummary;
        private set => SetProperty(ref _loadedModelsSummary, value);
    }

    public string? IdrakModelsDirectory
    {
        get => _idrakModelsDirectory;
        set => SetProperty(ref _idrakModelsDirectory, value);
    }

    public bool EnableThinkingReasoningCards
    {
        get => _enableThinkingReasoningCards;
        set => SetProperty(ref _enableThinkingReasoningCards, value);
    }

    public bool EnableBatchDropEnrichment
    {
        get => _enableBatchDropEnrichment;
        set => SetProperty(ref _enableBatchDropEnrichment, value);
    }

    public double LiveDictationStepSeconds
    {
        get => _liveDictationStepSeconds;
        set => SetProperty(ref _liveDictationStepSeconds, Math.Clamp(value, 0.3, 5.0));
    }

    public double LiveDictationSilenceSeconds
    {
        get => _liveDictationSilenceSeconds;
        set => SetProperty(ref _liveDictationSilenceSeconds, Math.Clamp(value, 0.3, 5.0));
    }

    public double SilenceSplitMinSilenceSeconds
    {
        get => _silenceSplitMinSilenceSeconds;
        set => SetProperty(ref _silenceSplitMinSilenceSeconds, Math.Clamp(value, 0.15, 5.0));
    }

    public StudySheetPaperStyle DefaultStudySheetPaperStyle
    {
        get => _defaultStudySheetPaperStyle;
        set => SetProperty(ref _defaultStudySheetPaperStyle, value);
    }

    public string AiStatusSummary => !EnableAiFeatures
        ? "AI Features Disabled"
        : _aiCapabilities.IsConfigured
            ? $"{_aiCapabilities.ProviderName} Runtime Ready"
            : "Enabled • Idrak Runtime Planned (Phase 2)";

    protected override void OnOpened()
    {
        LoadFromModel(_settingsService.Current);
        RefreshHardwareInfo();
    }

    public void LoadFromModel(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        SelectedTheme = settings.Theme;
        DefaultRtlText = settings.DefaultRtlText;
        DefaultFontSize = settings.DefaultFontSize;
        ShowToastNotifications = settings.ShowToastNotifications;
        ToastDurationSeconds = settings.ToastDurationSeconds;

        DefaultGridSnap = settings.DefaultGridSnap;
        GridSize = settings.GridSize;
        ZoomStep = settings.ZoomStep;
        ConfirmBeforeDelete = settings.ConfirmBeforeDelete;
        OpenPreviewOnDoubleClick = settings.OpenPreviewOnDoubleClick;

        DefaultDroppedFileStorage = settings.DefaultDroppedFileStorage;
        MaxInlineTextPreviewKb = settings.MaxInlineTextPreviewKb;
        VerboseLogging = settings.VerboseLogging;

        AutoPlayMediaInPreview = settings.AutoPlayMediaInPreview;
        MaxVoiceNoteMinutes = settings.MaxVoiceNoteMinutes;

        EnableAiFeatures = settings.EnableAiFeatures;
        EnableVoiceTranscription = settings.EnableVoiceTranscription;
        EnableImageAndPdfOcr = settings.EnableImageAndPdfOcr;
        EnableSmartSummariesAndRewrite = settings.EnableSmartSummariesAndRewrite;
        EnableSemanticAutoConnect = settings.EnableSemanticAutoConnect;
        EnableLocalRagSearch = settings.EnableLocalRagSearch;
        EnableSpeculativeDecoding = settings.EnableSpeculativeDecoding;
        SpeculativeDraftModelName = settings.SpeculativeDraftModelName;
        AutoCompactLargeVaultImages = settings.AutoCompactLargeVaultImages;
        KeepTinyModelsWarm = settings.KeepTinyModelsWarm;
        HeavyModelIdleMinutes = settings.HeavyModelIdleMinutes;
        PreferredIdrakDevice = settings.PreferredIdrakDevice;
        TextModelDevice = settings.TextModelDevice;
        VisionModelDevice = settings.VisionModelDevice;
        SpeechModelDevice = settings.SpeechModelDevice;
        EmbeddingModelDevice = settings.EmbeddingModelDevice;
        IdrakModelsDirectory = settings.IdrakModelsDirectory;
        EnableThinkingReasoningCards = settings.EnableThinkingReasoningCards;
        EnableBatchDropEnrichment = settings.EnableBatchDropEnrichment;
        LiveDictationStepSeconds = settings.LiveDictationStepSeconds;
        LiveDictationSilenceSeconds = settings.LiveDictationSilenceSeconds;
        SilenceSplitMinSilenceSeconds = settings.SilenceSplitMinSilenceSeconds;
        DefaultStudySheetPaperStyle = settings.DefaultStudySheetPaperStyle;
        OnPropertyChanged(nameof(AiStatusSummary));
    }

    // Starts from the current settings so values this page doesn't show (model tier, per-slot models chosen with the
    // model arena's "Use this model" …) survive a save. WAVE2-MERGE: (N model-arena) keep this in B2's Settings page.
    private AppSettings BuildSettingsRecord() =>
        _settingsService.Current with
        {
            Theme = SelectedTheme,
            DefaultRtlText = DefaultRtlText,
            DefaultFontSize = DefaultFontSize,
            ShowToastNotifications = ShowToastNotifications,
            ToastDurationSeconds = ToastDurationSeconds,
            DefaultGridSnap = DefaultGridSnap,
            GridSize = GridSize,
            ZoomStep = ZoomStep,
            ConfirmBeforeDelete = ConfirmBeforeDelete,
            OpenPreviewOnDoubleClick = OpenPreviewOnDoubleClick,
            DefaultDroppedFileStorage = DefaultDroppedFileStorage,
            MaxInlineTextPreviewKb = MaxInlineTextPreviewKb,
            VerboseLogging = VerboseLogging,
            AutoPlayMediaInPreview = AutoPlayMediaInPreview,
            MaxVoiceNoteMinutes = MaxVoiceNoteMinutes,
            EnableAiFeatures = EnableAiFeatures,
            EnableVoiceTranscription = EnableVoiceTranscription,
            EnableImageAndPdfOcr = EnableImageAndPdfOcr,
            EnableSmartSummariesAndRewrite = EnableSmartSummariesAndRewrite,
            EnableSemanticAutoConnect = EnableSemanticAutoConnect,
            EnableLocalRagSearch = EnableLocalRagSearch,
            EnableSpeculativeDecoding = EnableSpeculativeDecoding,
            SpeculativeDraftModelName = string.IsNullOrWhiteSpace(SpeculativeDraftModelName) ? null : SpeculativeDraftModelName.Trim(),
            AutoCompactLargeVaultImages = AutoCompactLargeVaultImages,
            KeepTinyModelsWarm = KeepTinyModelsWarm,
            HeavyModelIdleMinutes = HeavyModelIdleMinutes,
            PreferredIdrakDevice = PreferredIdrakDevice,
            TextModelDevice = TextModelDevice,
            VisionModelDevice = VisionModelDevice,
            SpeechModelDevice = SpeechModelDevice,
            EmbeddingModelDevice = EmbeddingModelDevice,
            IdrakModelsDirectory = string.IsNullOrWhiteSpace(IdrakModelsDirectory) ? null : IdrakModelsDirectory.Trim(),
            EnableThinkingReasoningCards = EnableThinkingReasoningCards,
            EnableBatchDropEnrichment = EnableBatchDropEnrichment,
            LiveDictationStepSeconds = LiveDictationStepSeconds,
            LiveDictationSilenceSeconds = LiveDictationSilenceSeconds,
            SilenceSplitMinSilenceSeconds = SilenceSplitMinSilenceSeconds,
            DefaultStudySheetPaperStyle = DefaultStudySheetPaperStyle
        };

    private async Task SaveAsync()
    {
        AppSettings updated = BuildSettingsRecord();
        await _settingsService.SaveAsync(updated);
        _deliveryBus.Post(new StatusToastMessage(
            "Settings saved",
            ToastSeverity.Success,
            Title: "Settings",
            Category: NotificationCategory.System));
        IsOpen = false;
    }

    private async Task ResetToDefaultsAsync()
    {
        AppSettings defaults = await _settingsService.ResetToDefaultsAsync();
        LoadFromModel(defaults);
        _deliveryBus.Post(new StatusToastMessage(
            "Settings reset to defaults",
            ToastSeverity.Success,
            Title: "Settings",
            Category: NotificationCategory.System));
    }

    private void OpenDirectory(string path, string label)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not create {Label} directory {Path}.", label, path);
        }

        if (!_shellLauncher.OpenInDefaultApp(path))
        {
            _notifications.Publish($"Cannot Open {label} Folder", $"Failed to open {path}.", ToastSeverity.Warning);
        }
    }

    private void BrowseModelsDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Idrak AI Models Directory",
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(IdrakModelsDirectory) && Directory.Exists(IdrakModelsDirectory))
        {
            dialog.InitialDirectory = IdrakModelsDirectory;
        }

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            IdrakModelsDirectory = dialog.FolderName;
        }
    }

    public void RefreshHardwareInfo()
    {
        if (_deviceCatalog is not null)
        {
            IReadOnlyList<DetectedComputeDevice> devices = _deviceCatalog.GetDetectedDevices();
            List<string> available = devices
                .Where(d => d.IsAvailable)
                .Select(d => d.MemoryBytes is > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{d.Backend}: {d.Name} ({d.MemoryBytes.Value / (1024.0 * 1024.0 * 1024.0):0.0} GB)")
                    : $"{d.Backend}: {d.Name}")
                .ToList();
            DetectedDevicesSummary = available.Count > 0 ? string.Join(" | ", available) : "CPU fallback";
        }
        else
        {
            DetectedDevicesSummary = $"CPU ({Environment.ProcessorCount} logical cores)";
        }

        if (_leaseManager is not null)
        {
            IReadOnlyList<LoadedModelLeaseInfo> leases = _leaseManager.GetLoadedModels();
            LoadedModelsSummary = leases.Count == 0
                ? "0 models currently cached in RAM/VRAM"
                : $"{leases.Count} cached: " + string.Join(", ", leases.Select(l => l.IsPinnedWarm ? $"{l.Name} [Warm]" : l.Name));
        }
    }

    private async Task UnloadIdleModelsAsync()
    {
        if (_leaseManager is null)
        {
            return;
        }

        int unloaded = await _leaseManager.UnloadIdleModelsAsync();
        RefreshHardwareInfo();
        _notifications.Publish(
            "Model Cache",
            unloaded > 0 ? $"Unloaded {unloaded} idle heavy model(s)." : "No idle non-pinned models to unload.",
            ToastSeverity.Info,
            NotificationCategory.System);
    }
}
