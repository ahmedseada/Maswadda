using System.Globalization;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The full Settings page (opened with the toolbar gear or Ctrl+,). Its rows are generated from
/// <see cref="SettingsCatalog"/>; every change is validated, written to <see cref="ISettingsService"/> (SQLite) and
/// applied at once, so there is no Save button. Search filters rows across all categories.
/// </summary>
public sealed class SettingsViewModel : DrawerViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IAiCapabilities _aiCapabilities;
    private string? _voiceReadiness;
    private int _voiceChecks;
    private readonly IShellLauncherPort _shellLauncher;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IComputeDeviceCatalogPort? _deviceCatalog;
    private readonly IModelLeaseManagerPort? _leaseManager;
    private readonly IDialogService? _dialog;
    private readonly IGiphyApiKeyStore? _giphyKeys;
    private readonly IRepositoryTokenStore? _repositoryTokens;
    private readonly IVoiceInputService? _voiceInput;
    private readonly IMicrophoneCapturePort? _microphones;
    private IEcoModePort? _ecoMode;
    private IAiDoctorPort? _aiDoctor;
    private EcoModeOptions? _appliedEco;
    private EcoModeStatus? _ecoStatus;
    private string? _doctorSummary;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Dictionary<string, SettingRowViewModel> _rowsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<SettingCategory, List<SettingRowViewModel>> _rowsByCategory = [];

    private AppSettings _working;
    private SettingsCategoryViewModel _selectedCategory;
    private string _searchText = string.Empty;
    private IReadOnlyList<SettingsSectionViewModel> _visibleSections = [];
    private string? _detectedDevicesSummary;
    private string? _loadedModelsSummary;

    public SettingsViewModel(
        ISettingsService settingsService,
        IAiCapabilities aiCapabilities,
        IShellLauncherPort shellLauncher,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<SettingsViewModel> logger,
        IComputeDeviceCatalogPort? deviceCatalog = null,
        IModelLeaseManagerPort? leaseManager = null,
        IDialogService? dialog = null,
        IGiphyApiKeyStore? giphyKeys = null,
        IVoiceInputService? voiceInput = null,
        ModelArenaLauncher? arenaLauncher = null,
        IMicrophoneCapturePort? microphones = null,
        IRepositoryTokenStore? repositoryTokens = null)
    {
        _settingsService = settingsService;
        _aiCapabilities = aiCapabilities;
        _shellLauncher = shellLauncher;
        _deliveryBus = deliveryBus;
        _notifications = notifications;
        _logger = logger;
        _deviceCatalog = deviceCatalog;
        _leaseManager = leaseManager;
        _dialog = dialog;
        _giphyKeys = giphyKeys;
        _repositoryTokens = repositoryTokens;
        _voiceInput = voiceInput;
        _microphones = microphones;
        _working = settingsService.Current;

        OpenSettingsCommand = new RelayCommand(Open, onError: ex => _notifications.ReportCrash("Open Settings", ex));
        CloseSettingsCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Settings", ex));
        ResetToDefaultsCommand = new AsyncRelayCommand(ResetToDefaultsAsync, onError: ex => _notifications.ReportCrash("Reset Settings", ex));
        OpenDataFolderCommand = new AsyncRelayCommand(() => OpenDirectoryAsync(MaswaddaStorageOptions.Default.DataDirectory, "Data"), onError: ex => _notifications.ReportCrash("Open Data Folder", ex));
        OpenLogsFolderCommand = new AsyncRelayCommand(() => OpenDirectoryAsync(MaswaddaStorageOptions.Default.LogsDirectory, "Logs"), onError: ex => _notifications.ReportCrash("Open Logs Folder", ex));
        RefreshHardwareInfoCommand = new AsyncRelayCommand(RefreshHardwareInfoAsync, onError: ex => _notifications.ReportCrash("Detect Hardware", ex));
        UnloadIdleModelsCommand = new AsyncRelayCommand(UnloadIdleModelsAsync, onError: ex => _notifications.ReportCrash("Unload Idle Models", ex));
        SelectCategoryCommand = new RelayCommand<SettingsCategoryViewModel>(c =>
        {
            if (c is not null)
            {
                SearchText = string.Empty;
                SelectedCategory = c;
            }
        });
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty);
        CheckVoiceReadinessCommand = new AsyncRelayCommand(CheckVoiceReadinessAsync, onError: ex => _notifications.ReportCrash("Check Voice Input", ex), allowReentrancy: true);
        RunAiDoctorCommand = new AsyncRelayCommand(RunAiDoctorAsync, onError: ex => _notifications.ReportCrash("AI Doctor", ex));
        ReleaseAiMemoryCommand = new RelayCommand(() =>
        {
            _ecoMode?.ReleaseCachedMemory();
            _notifications.Publish("AI Memory", "Cached AI memory was handed back to Windows.", ToastSeverity.Info, NotificationCategory.System);
        }, onError: ex => _notifications.ReportCrash("Free AI Memory", ex));
        ClearDefaultImageCommand = new AsyncRelayCommand(
            () => UpdateAsync(s => s with { DefaultCanvasBackground = (CanvasLayer.CanvasBackgroundSpec.Parse(s.DefaultCanvasBackground) with { ImageKey = null }).Serialize() }),
            onError: ex => _notifications.ReportCrash("Remove Default Image", ex));
        // Settings › AI & Models › "Compare models…": the local model arena (L4.10).
        OpenModelArenaCommand = new RelayCommand(
            () => arenaLauncher?.Open(),
            () => arenaLauncher is not null,
            ex => _notifications.ReportCrash("Open Model Arena", ex));
        SetGiphyKeyCommand = new AsyncRelayCommand(SetGiphyKeyAsync, () => _giphyKeys is not null, ex => _notifications.ReportCrash("Set GIPHY Key", ex));
        RemoveGiphyKeyCommand = new AsyncRelayCommand(RemoveGiphyKeyAsync, () => _giphyKeys?.HasKey == true, ex => _notifications.ReportCrash("Remove GIPHY Key", ex));
        GetGiphyKeyCommand = new AsyncRelayCommand(() => _shellLauncher.OpenInDefaultAppAsync(Maswadda.Application.Giphy.GiphyMessages.DevelopersUrl), onError: ex => _notifications.ReportCrash("Open GIPHY Developers", ex));
        OpenCategoryCommand = new RelayCommand<object>(p =>
        {
            Open();
            if (p is SettingCategory category || (p is string text && Enum.TryParse(text, out category)))
            {
                ShowCategory(category);
            }
        });

        BuildRows();
        Categories = SettingsCatalog.Categories
            .Select(info => new SettingsCategoryViewModel(info, _rowsByCategory.TryGetValue(info.Id, out List<SettingRowViewModel>? rows) ? rows.Count : 0))
            .ToList();
        _selectedCategory = Categories[0];
        RebuildVisibleSections();
    }

    public ICommand OpenSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand ResetToDefaultsCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenLogsFolderCommand { get; }
    public ICommand RefreshHardwareInfoCommand { get; }
    public ICommand UnloadIdleModelsCommand { get; }
    public ICommand SelectCategoryCommand { get; }
    public ICommand ClearSearchCommand { get; }

    /// <summary>Opens the model arena (Settings › AI &amp; Models › "Compare models…").</summary>
    public ICommand OpenModelArenaCommand { get; }

    /// <summary>Settings › AI &amp; Models › Voice "Check again": re-reads whether voice input can run.</summary>
    public ICommand CheckVoiceReadinessCommand { get; }

    /// <summary>Whether dictation and voice commands can run now, and the fix when they cannot. Null until the first check, which starts when Settings opens.</summary>
    public string? VoiceReadinessSummary => _voiceInput is null ? "Voice input is not available in this build." : _voiceReadiness;

    // The check looks through the model folders, so the window does not wait for it.
    private async Task CheckVoiceReadinessAsync()
    {
        if (_voiceInput is not { } voice)
        {
            return;
        }

        int check = Interlocked.Increment(ref _voiceChecks);
        string text = "The check failed; the notification says why.";
        try
        {
            VoiceReadiness readiness = await Task.Run(voice.CheckReadiness);
            text = readiness.CanRun ? $"Ready. {readiness.Message}" : $"Can't run: {readiness.Describe()}";
        }
        finally
        {
            await _deliveryBus.RunOnUiAsync(() =>
            {
                if (check == Volatile.Read(ref _voiceChecks)) // else a later check answers
                {
                    _voiceReadiness = text;
                    RefreshRows(SettingsCatalog.CheckVoiceReadinessAction);
                }
            });
        }
    }
    public ICommand RunAiDoctorCommand { get; }
    public ICommand ReleaseAiMemoryCommand { get; }
    public ICommand ClearDefaultImageCommand { get; }

    /// <summary>Opens the page on a category (parameter: a <see cref="SettingCategory"/> or its name).</summary>
    public ICommand OpenCategoryCommand { get; }

    /// <summary>True while eco mode caps AI work (shows the toolbar leaf icon).</summary>
    public bool IsEcoActive => _ecoStatus?.Enabled ?? _working.EcoModeEnabled;

    public string EcoSummary => _ecoStatus?.Summary is { Length: > 0 } summary
        ? $"Eco mode: {summary}"
        : _working.EcoModeEnabled ? "Eco mode is on" : "Eco mode is off";

    public IReadOnlyList<SettingsCategoryViewModel> Categories { get; }

    /// <summary>Every generated row, in catalog order.</summary>
    public IReadOnlyList<SettingRowViewModel> AllRows => [.. _rowsByKey.Values];

    public SettingsCategoryViewModel SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (value is not null && SetProperty(ref _selectedCategory, value))
            {
                RebuildVisibleSections();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsSearching));
                RebuildVisibleSections();
            }
        }
    }

    public bool IsSearching => !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>What the right-hand pane shows: the selected category's sections, or search hits grouped by category.</summary>
    public IReadOnlyList<SettingsSectionViewModel> VisibleSections
    {
        get => _visibleSections;
        private set
        {
            SetProperty(ref _visibleSections, value);
            OnPropertyChanged(nameof(HasNoResults));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageSubtitle));
            OnPropertyChanged(nameof(ShowsAiModelsPanel));
        }
    }

    /// <summary>
    /// AI &amp; Models hosts the self-contained AI models panel (tier, per-feature "can run here", downloads, linked folders,
    /// per-slot devices, loaded models and search index) above its rows.
    /// </summary>
    public bool ShowsAiModelsPanel => !IsSearching && _selectedCategory.Id == SettingCategory.AiModels;

    public bool HasNoResults => IsSearching && _visibleSections.Count == 0;

    public string PageTitle => IsSearching ? "Search results" : _selectedCategory.Title;

    public string PageSubtitle => IsSearching
        ? (_visibleSections.Count == 0
            ? $"No setting matches \"{_searchText.Trim()}\". Try another word, such as grid, theme, logs or AI."
            : $"{_visibleSections.Sum(s => s.Rows.Count)} setting(s) match \"{_searchText.Trim()}\"")
        : _selectedCategory.Description;

    /// <summary>Null until the devices are read, which starts when Settings opens.</summary>
    public string? DetectedDevicesSummary
    {
        get => _detectedDevicesSummary;
        private set => SetProperty(ref _detectedDevicesSummary, value);
    }

    public string? LoadedModelsSummary
    {
        get => _loadedModelsSummary;
        private set => SetProperty(ref _loadedModelsSummary, value);
    }

    public string AiStatusSummary => !_working.EnableAiFeatures
        ? "AI features are off"
        : _aiCapabilities.IsConfigured
            ? $"On · {_aiCapabilities.ProviderName} runtime ready"
            : "On · local Idrak runtime";

    /// <summary>
    /// Connects the AI diagnostics services (eco mode, AI Doctor). They start the AI runtime, so the app attaches
    /// them after the window is up (see App startup) instead of resolving them while the page is built.
    /// </summary>
    public void AttachAiDiagnostics(IEcoModePort? ecoMode, IAiDoctorPort? aiDoctor)
    {
        if (_ecoMode is not null)
        {
            _ecoMode.StatusChanged -= OnEcoStatusChanged;
        }

        _ecoMode = ecoMode;
        _aiDoctor = aiDoctor;
        _appliedEco = null;
        if (_ecoMode is not null)
        {
            _ecoStatus = _ecoMode.Current;
            _ecoMode.StatusChanged += OnEcoStatusChanged;
        }

        ApplyEcoMode(_working);
        RefreshRows(SettingsCatalog.RunAiDoctorAction, SettingsCatalog.EcoStatusInfo);
    }

    /// <summary>Shows one category (clearing any search).</summary>
    public void ShowCategory(SettingCategory category)
    {
        SearchText = string.Empty;
        SelectedCategory = Categories.First(c => c.Id == category);
    }

    /// <summary>Returns the row generated for a setting key (an <c>AppSettings</c> property name or an action id).</summary>
    public SettingRowViewModel? FindRow(string key) =>
        _rowsByKey.TryGetValue(key, out SettingRowViewModel? row) ? row : null;

    /// <summary>Opens the page on the category that holds <paramref name="key"/> and filters to that setting.</summary>
    // WAVE2-MERGE: Quick Open (B1) can list SettingsCatalog.All as "Settings" hits and call this to jump to one.
    public void OpenAt(string key)
    {
        SettingDescriptor? descriptor = SettingsCatalog.Find(key);
        Open();
        if (descriptor is null)
        {
            return;
        }

        SelectedCategory = Categories.First(c => c.Id == descriptor.Category);
        SearchText = descriptor.Label;
    }

    /// <summary>Opens the page on an element's own setting, or on the common part of the Elements page when it has none.</summary>
    public void OpenForElement(string? key)
    {
        if (key is not null)
        {
            OpenAt(key);
            return;
        }

        Open();
        ShowCategory(SettingCategory.Elements);
    }

    /// <summary>Writes a setting through its row, with the same validation as the page (used by tests and commands).</summary>
    public async Task<bool> SetValueAsync(string key, object? value)
    {
        switch (FindRow(key))
        {
            case ToggleSettingRow toggle when value is bool b:
                await toggle.SetValueAsync(b);
                return true;
            case ChoiceSettingRow choice when value is not null:
                ChoiceOption? option = choice.Options.FirstOrDefault(o => Equals(o.Value, value));
                if (option is null)
                {
                    return false;
                }

                await choice.SetValueAsync(option.Value);
                return true;
            case NumberSettingRow number:
                number.Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                return await number.CommitAsync();
            case TextSettingRow text:
                text.Text = value as string ?? string.Empty;
                return await text.CommitAsync();
            default:
                return false;
        }
    }

    /// <summary>Makes a full background (pattern + optional image, serialized) the default for new pads.</summary>
    public Task SetDefaultPadBackgroundAsync(string serializedBackground) =>
        UpdateAsync(s => s with { DefaultCanvasBackground = serializedBackground });

    /// <summary>Whether a chat model can run has another answer.</summary>
    internal void RefreshAiStatus() => OnPropertyChanged(nameof(AiStatusSummary));

    /// <summary>Re-reads every row from <paramref name="settings"/> (after a save here or a change elsewhere, such as the toolbar theme box).</summary>
    public void LoadFromModel(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _working = settings;
        ApplyEcoMode(settings);
        foreach (SettingRowViewModel row in _rowsByKey.Values)
        {
            row.Refresh();
        }

        if (IsOpen)
        {
            CheckVoiceReadinessCommand.Execute(null);
        }

        OnPropertyChanged(nameof(AiStatusSummary));
        OnPropertyChanged(nameof(IsEcoActive));
        OnPropertyChanged(nameof(EcoSummary));
    }

    protected override void OnOpened()
    {
        LoadFromModel(_settingsService.Current);
        RefreshMicrophones();
        RefreshHardwareInfoCommand.Execute(null);
    }

    private void RefreshMicrophones()
    {
        if (FindRow(nameof(AppSettings.MicrophoneName)) is ChoiceSettingRow row)
        {
            row.Options = SettingsCatalog.MicrophoneOptions(_microphones?.GetMicrophoneNames() ?? [], _working.MicrophoneName);
        }
    }

    protected override void OnClosed()
    {
        // Leaving the page drops text that never passed validation, so reopening shows the stored values.
        foreach (SettingRowViewModel row in _rowsByKey.Values)
        {
            if (row is NumberSettingRow { HasError: true } number)
            {
                number.Revert();
            }
        }
    }

    /// <summary>
    /// The one save path of the Settings page: applies one change on top of the LATEST stored settings (not the page's
    /// copy) and persists it, so values saved elsewhere meanwhile (MCP server token and servers, voice hotkey, theme
    /// box, pad defaults) are never overwritten. Saves are serialized so quick edits never overwrite each other.
    /// </summary>
    private async Task UpdateAsync(Func<AppSettings, AppSettings> change)
    {
        await _saveGate.WaitAsync();
        try
        {
            AppSettings latest = _settingsService.Current;
            AppSettings updated = change(latest);
            if (updated == latest)
            {
                _working = latest;
                return;
            }

            _working = updated;
            await _settingsService.SaveAsync(updated);
        }
        finally
        {
            _saveGate.Release();
        }

        await _deliveryBus.RunOnUiAsync(() => LoadFromModel(_working));
    }

    private void BuildRows()
    {
        foreach (SettingDescriptor descriptor in SettingsCatalog.All)
        {
            SettingRowViewModel row = CreateRow(descriptor);
            _rowsByKey[descriptor.Key] = row;
            if (!_rowsByCategory.TryGetValue(descriptor.Category, out List<SettingRowViewModel>? list))
            {
                list = [];
                _rowsByCategory[descriptor.Category] = list;
            }

            list.Add(row);
            row.Refresh();
        }
    }

    private SettingRowViewModel CreateRow(SettingDescriptor descriptor)
    {
        Func<bool>? enabled = descriptor.EnabledWhen is { } when ? () => when(_working) : null;
        Action<Exception> onError = ex => _notifications.ReportCrash($"Change setting \"{descriptor.Label}\"", ex);

        SettingRowViewModel? valueRow = SettingRowFactory.CreateValueRow<AppSettings>(
            descriptor,
            () => _working,
            UpdateAsync,
            enabled,
            onError,
            row => new AsyncRelayCommand(() => BrowseFolderAsync(row, descriptor.Label), onError: onError));
        if (valueRow is not null)
        {
            return valueRow;
        }

        switch (descriptor)
        {
            case ActionSettingDescriptor action:
                (ICommand command, Func<string?>? status) = ResolveAction(action.ActionId);
                return new ActionSettingRow(action.Key, action.Label, action.Description, action.ButtonLabel, command, status)
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, OnError = onError };

            case InfoSettingDescriptor info:
                Func<string> value = ResolveInfo(info);
                return new InfoSettingRow(info.Key, info.Label, info.Description, value)
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, IsShortcut = info.IsShortcut };

            default:
                throw new NotSupportedException($"No row type for setting descriptor {descriptor.GetType().Name}.");
        }
    }

    private (ICommand Command, Func<string?>? Status) ResolveAction(string actionId) => actionId switch
    {
        SettingsCatalog.OpenDataFolderAction => (OpenDataFolderCommand, null),
        SettingsCatalog.OpenLogsFolderAction => (OpenLogsFolderCommand, () => MaswaddaStorageOptions.Default.LogsDirectory),
        SettingsCatalog.ProbeHardwareAction => (RefreshHardwareInfoCommand, () => DetectedDevicesSummary),
        SettingsCatalog.UnloadIdleModelsAction => (UnloadIdleModelsCommand, () => LoadedModelsSummary),
        SettingsCatalog.ResetAllAction => (ResetToDefaultsCommand, null),
        SettingsCatalog.RunAiDoctorAction => (RunAiDoctorCommand, () => _aiDoctor is null ? "AI Doctor is not available in this build." : _doctorSummary),
        SettingsCatalog.ReleaseAiMemoryAction => (ReleaseAiMemoryCommand, null),
        SettingsCatalog.SetGiphyKeyAction => (SetGiphyKeyCommand, () => GiphyKeyStatus),
        SettingsCatalog.RemoveGiphyKeyAction => (RemoveGiphyKeyCommand, null),
        SettingsCatalog.GetGiphyKeyAction => (GetGiphyKeyCommand, null),
        SettingsCatalog.SetGitHubTokenAction => (SetTokenCommand(RepositoryService.GitHub), () => TokenStatus(RepositoryService.GitHub)),
        SettingsCatalog.RemoveGitHubTokenAction => (RemoveTokenCommand(RepositoryService.GitHub), null),
        SettingsCatalog.SetGitLabTokenAction => (SetTokenCommand(RepositoryService.GitLab), () => TokenStatus(RepositoryService.GitLab)),
        SettingsCatalog.RemoveGitLabTokenAction => (RemoveTokenCommand(RepositoryService.GitLab), null),
        SettingsCatalog.SetGitLabServerTokenAction => (SetTokenCommand(null), () => TokenStatus(null)),
        SettingsCatalog.RemoveGitLabServerTokenAction => (RemoveTokenCommand(null), null),
        SettingsCatalog.SetAzureDevOpsTokenAction => (SetTokenCommand(RepositoryService.AzureDevOps), () => TokenStatus(RepositoryService.AzureDevOps)),
        SettingsCatalog.RemoveAzureDevOpsTokenAction => (RemoveTokenCommand(RepositoryService.AzureDevOps), null),
        SettingsCatalog.CheckVoiceReadinessAction => (CheckVoiceReadinessCommand, () => VoiceReadinessSummary),
        SettingsCatalog.CompareModelsAction => (OpenModelArenaCommand, null),
        SettingsCatalog.ClearDefaultImageAction => (ClearDefaultImageCommand, () => CanvasLayer.CanvasBackgroundSpec.Parse(_working.DefaultCanvasBackground).HasImage ? "New pads start with an image." : "None: new pads start with a pattern only."),
        _ => throw new NotSupportedException($"Unknown settings action '{actionId}'.")
    };

    private Func<string> ResolveInfo(InfoSettingDescriptor info) => info.Key switch
    {
        SettingsCatalog.AiStatusInfo => () => AiStatusSummary,
        SettingsCatalog.EcoStatusInfo => () => EcoSummary,
        _ => () => info.Value(_working)
    };

    /// <summary>Applies the eco mode settings to the AI runtime when they change (at startup and after every save).</summary>
    private void ApplyEcoMode(AppSettings settings)
    {
        if (_ecoMode is null)
        {
            return;
        }

        var options = new EcoModeOptions(
            settings.EcoModeEnabled,
            settings.EcoPauseBackgroundAiOnBattery,
            settings.EcoMaxCpuThreads > 0 ? settings.EcoMaxCpuThreads : null,
            settings.EcoMaxMemoryMegabytes > 0 ? settings.EcoMaxMemoryMegabytes : null);
        if (options == _appliedEco)
        {
            return;
        }

        _appliedEco = options;
        IEcoModePort eco = _ecoMode;
        _ = Task.Run(() =>
        {
            try
            {
                EcoModeStatus status = eco.Apply(options);
                OnEcoStatusChanged(status);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not apply eco mode settings.");
            }
        });
    }

    private void OnEcoStatusChanged(EcoModeStatus status) =>
        _ = _deliveryBus.RunOnUiAsync(() =>
        {
            _ecoStatus = status;
            OnPropertyChanged(nameof(IsEcoActive));
            OnPropertyChanged(nameof(EcoSummary));
            FindRow(SettingsCatalog.EcoStatusInfo)?.Refresh();
        });

    /// <summary>Runs the AI Doctor and lists each check (with its fix) under the button.</summary>
    private async Task RunAiDoctorAsync()
    {
        if (_aiDoctor is null)
        {
            return;
        }

        _doctorSummary = "Running checks and a short self-test…";
        RefreshRows(SettingsCatalog.RunAiDoctorAction);
        AiResult<AiDoctorReport> result = await _aiDoctor.RunAsync(includeSelfTest: true);
        await _deliveryBus.RunOnUiAsync(() =>
        {
            if (!result.IsSuccess || result.Value is null)
            {
                _doctorSummary = result.Message ?? "The AI Doctor could not run.";
                ReplaceDynamicRows(SettingCategory.Diagnostics, SettingsCatalog.RunAiDoctorAction, []);
            }
            else
            {
                AiDoctorReport report = result.Value;
                _doctorSummary = string.Create(CultureInfo.InvariantCulture, $"{report.Summary} · {report.Checks.Count} checks in {report.Duration.TotalSeconds:0.0} s");
                ReplaceDynamicRows(SettingCategory.Diagnostics, SettingsCatalog.RunAiDoctorAction, report.Checks.Select((c, i) => (SettingRowViewModel)new InfoSettingRow(
                    $"Doctor:{i}",
                    $"{c.Area}: {c.Name}",
                    c.Fix is { Length: > 0 } fix ? $"{c.Detail} Fix: {fix}" : c.Detail,
                    () => c.Status switch
                    {
                        DoctorCheckStatus.Ok => "OK",
                        DoctorCheckStatus.Info => "Info",
                        DoctorCheckStatus.Warning => "Warning",
                        _ => "Problem"
                    })
                {
                    Section = SettingsCatalog.DoctorSection,
                    Tone = c.Status switch
                    {
                        DoctorCheckStatus.Ok => BadgeTone.Good,
                        DoctorCheckStatus.Warning => BadgeTone.Warning,
                        DoctorCheckStatus.Problem => BadgeTone.Problem,
                        _ => BadgeTone.Neutral
                    }
                }).ToList());
            }

            RefreshRows(SettingsCatalog.RunAiDoctorAction);
        });
    }

    /// <summary>Replaces the result rows listed right after the row <paramref name="anchorKey"/> (model verdicts, doctor checks).</summary>
    private void ReplaceDynamicRows(SettingCategory category, string anchorKey, IReadOnlyList<SettingRowViewModel> rows)
    {
        if (!_rowsByCategory.TryGetValue(category, out List<SettingRowViewModel>? list))
        {
            return;
        }

        list.RemoveAll(r => r.Descriptor is null);
        int anchor = list.FindIndex(r => r.Key == anchorKey);
        list.InsertRange(anchor < 0 ? list.Count : anchor + 1, rows);
        if (_selectedCategory.Id == category || IsSearching)
        {
            RebuildVisibleSections();
        }
    }

    private void RebuildVisibleSections()
    {
        if (IsSearching)
        {
            var hits = new List<SettingsSectionViewModel>();
            foreach (SettingCategoryInfo category in SettingsCatalog.Categories)
            {
                if (!_rowsByCategory.TryGetValue(category.Id, out List<SettingRowViewModel>? rows))
                {
                    continue;
                }

                List<SettingRowViewModel> matching = rows
                    .Where(r => r.Descriptor?.Matches(_searchText, category.Title) ?? false)
                    .ToList();
                if (matching.Count > 0)
                {
                    hits.Add(new SettingsSectionViewModel(category.Title, null, matching));
                }
            }

            VisibleSections = hits;
            return;
        }

        if (!_rowsByCategory.TryGetValue(_selectedCategory.Id, out List<SettingRowViewModel>? categoryRows))
        {
            VisibleSections = [];
            return;
        }

        VisibleSections = categoryRows
            .GroupBy(r => r.Section ?? string.Empty)
            .Select(g => new SettingsSectionViewModel(g.Key, null, g.ToList()))
            .ToList();
    }

    private async Task ResetToDefaultsAsync()
    {
        if (_dialog is not null)
        {
            bool confirmed = await _dialog.ConfirmAsync(
                "Reset all settings",
                "Every setting goes back to its default. Your pads and cards are not changed.",
                confirmLabel: "Reset",
                cancelLabel: "Cancel",
                tone: DialogTone.Warning);
            if (!confirmed)
            {
                return;
            }
        }

        await _saveGate.WaitAsync();
        try
        {
            _working = await _settingsService.ResetToDefaultsAsync();
        }
        finally
        {
            _saveGate.Release();
        }

        LoadFromModel(_working);
        _deliveryBus.Post(new StatusToastMessage(
            "Settings reset to defaults",
            ToastSeverity.Success,
            Title: "Settings",
            Category: NotificationCategory.System));
    }

    private async Task BrowseFolderAsync(TextSettingRow row, string title)
    {
        var dialog = new OpenFolderDialog { Title = $"Choose the {title.ToLowerInvariant()}", Multiselect = false };
        if (!string.IsNullOrWhiteSpace(row.Text) && await QuickDisk.FolderExistsAsync(row.Text))
        {
            dialog.InitialDirectory = row.Text;
        }

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        row.Text = dialog.FolderName;
        await row.CommitAsync();
    }

    private async Task OpenDirectoryAsync(string path, string label)
    {
        try
        {
            await Task.Run(() => Directory.CreateDirectory(path));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not create {Label} directory {Path}.", label, path);
        }

        if (!await _shellLauncher.OpenInDefaultAppAsync(path))
        {
            _notifications.Publish($"Cannot Open {label} Folder", $"Failed to open {path}.", ToastSeverity.Warning);
        }
    }

    // Listing the devices starts the GPU drivers, and the model list waits while Idrak frees a model.
    private async Task RefreshHardwareInfoAsync()
    {
        string devices = "The devices could not be read; the notification says why.";
        string models = "The loaded models could not be read; the notification says why.";
        try
        {
            (devices, models) = await Task.Run(() => (DescribeDevices(), DescribeLoadedModels()));
        }
        finally
        {
            await _deliveryBus.RunOnUiAsync(() =>
            {
                DetectedDevicesSummary = devices;
                LoadedModelsSummary = models;
                RefreshRows(SettingsCatalog.ProbeHardwareAction, SettingsCatalog.UnloadIdleModelsAction);
            });
        }
    }

    private string DescribeDevices()
    {
        if (_deviceCatalog is null)
        {
            return $"CPU ({Environment.ProcessorCount} logical cores)";
        }

        List<string> available = _deviceCatalog.GetDetectedDevices()
            .Where(d => d.IsAvailable)
            .Select(d => d.MemoryBytes is > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{d.Backend}: {d.Name} ({d.MemoryBytes.Value / (1024.0 * 1024.0 * 1024.0):0.0} GB)")
                : $"{d.Backend}: {d.Name}")
            .ToList();
        return available.Count > 0 ? string.Join(" | ", available) : "CPU only";
    }

    private string DescribeLoadedModels()
    {
        IReadOnlyList<LoadedModelLeaseInfo> leases = _leaseManager?.GetLoadedModels() ?? [];
        return leases.Count == 0
            ? "No models in memory"
            : $"{leases.Count} in memory: " + string.Join(", ", leases.Select(l => l.IsPinnedWarm ? $"{l.Name} (kept loaded)" : l.Name));
    }

    /// <summary>Settings › Integrations › "Set key…": asks for the GIPHY key and stores it DPAPI-encrypted.</summary>
    public ICommand SetGiphyKeyCommand { get; }

    /// <summary>Settings › Integrations › "Remove key".</summary>
    public ICommand RemoveGiphyKeyCommand { get; }

    /// <summary>Settings › Integrations › "Open developers.giphy.com".</summary>
    public ICommand GetGiphyKeyCommand { get; }

    /// <summary>Status line of the GIPHY key row (never the key itself).</summary>
    public string GiphyKeyStatus => _giphyKeys switch
    {
        null => "The GIF picker is not available in this build.",
        { HasKey: true } => "A key is saved, encrypted for your Windows account.",
        _ => string.IsNullOrWhiteSpace(_working.GiphyApiKeyProtected)
            ? "No key yet: get a free one at developers.giphy.com, then set it here."
            : "The saved key cannot be read by this Windows account: set it again."
    };

    private async Task SetGiphyKeyAsync()
    {
        if (_giphyKeys is null || _dialog is null)
        {
            return;
        }

        string? key = await _dialog.PromptAsync(
            "GIPHY API key",
            "Paste the API key of your GIPHY app (developers.giphy.com). It is encrypted for your Windows account and only short search phrases are ever sent to GIPHY.",
            string.Empty,
            "API key",
            "Save key");
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        await _giphyKeys.SaveKeyAsync(key.Trim());
        _notifications.Publish("GIPHY", "Key saved (encrypted). The GIF / Sticker picker is ready.", ToastSeverity.Success, NotificationCategory.System);
        RefreshGiphyRows();
    }

    private async Task RemoveGiphyKeyAsync()
    {
        if (_giphyKeys is null)
        {
            return;
        }

        if (_dialog is not null && !await _dialog.ConfirmAsync("Remove the GIPHY key?", "The GIF / Sticker picker will ask for a key again.", "Remove key"))
        {
            return;
        }

        await _giphyKeys.SaveKeyAsync(null);
        RefreshGiphyRows();
    }

    private void RefreshGiphyRows()
    {
        ((AsyncRelayCommand)RemoveGiphyKeyCommand).NotifyCanExecuteChanged();
        RefreshRows(SettingsCatalog.SetGiphyKeyAction, SettingsCatalog.RemoveGiphyKeyAction);
    }

    /// <param name="service">Null for the user's own GitLab server, which can change while the page is open.</param>
    private AsyncRelayCommand SetTokenCommand(RepositoryService? service) =>
        new(() => SetTokenAsync(SiteOf(service)), () => _repositoryTokens is not null, ex => _notifications.ReportCrash("Set Token", ex));

    private AsyncRelayCommand RemoveTokenCommand(RepositoryService? service) =>
        new(() => RemoveTokenAsync(SiteOf(service)), () => _repositoryTokens is not null, ex => _notifications.ReportCrash("Remove Token", ex));

    /// <summary>Status line of a token row (never the token itself).</summary>
    private string TokenStatus(RepositoryService? service)
    {
        RepositorySite site = SiteOf(service);
        return site.Server.Length == 0 ? "Type your GitLab server first."
            : _repositoryTokens?.GetToken(site) is not null ? "A token is saved, encrypted for your Windows account."
            : string.IsNullOrWhiteSpace(site.StoredToken(_settingsService.Current)) ? "No token yet."
            : site.IsOwnServer ? "The saved token is for another server, or can't be read by this Windows account: set it again."
            : "The saved token cannot be read by this Windows account: set it again.";
    }

    /// <summary>While no server is typed, the own one has no name, and no token can be set for it.</summary>
    private RepositorySite SiteOf(RepositoryService? service) =>
        service is { } known ? known : new RepositorySite(RepositoryService.GitLab, GitLabServers.OwnServerOf(_settingsService.Current) ?? string.Empty);

    private async Task SetTokenAsync(RepositorySite site)
    {
        string name = site.Name;
        if (site.Server.Length == 0 || _repositoryTokens is null || _dialog is null
            || await _dialog.PromptAsync($"{name} token", $"Paste a personal access token of {name}. For cards that only read, one that can only read is enough. It is encrypted for your Windows account.", string.Empty, "Token", "Save token") is not { } token
            || string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        bool isSaved = await _repositoryTokens.SaveTokenAsync(site, token);
        _notifications.Publish(
            name, isSaved ? "Token saved (encrypted). Repository cards use it from now on." : "This is not a token: it has spaces or unusual characters. Nothing was saved.",
            isSaved ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.System);
        RefreshTokenRows();
    }

    private async Task RemoveTokenAsync(RepositorySite site)
    {
        string name = site.Server.Length == 0 ? "GitLab server" : site.Name;
        if (_repositoryTokens is null
            || (_dialog is not null && !await _dialog.ConfirmAsync($"Remove the {name} token?", $"Repository cards can no longer read what needs it. The token stays valid at {name} until you delete it there.", "Remove token")))
        {
            return;
        }

        await _repositoryTokens.SaveTokenAsync(site, null);
        RefreshTokenRows();
    }

    private void RefreshTokenRows() =>
        RefreshRows(
            SettingsCatalog.SetGitHubTokenAction, SettingsCatalog.RemoveGitHubTokenAction, SettingsCatalog.SetGitLabTokenAction, SettingsCatalog.RemoveGitLabTokenAction,
            SettingsCatalog.SetGitLabServerTokenAction, SettingsCatalog.RemoveGitLabServerTokenAction, SettingsCatalog.SetAzureDevOpsTokenAction, SettingsCatalog.RemoveAzureDevOpsTokenAction);

    private void RefreshRows(params string[] keys)
    {
        foreach (string key in keys)
        {
            FindRow(key)?.Refresh();
        }
    }

    private async Task UnloadIdleModelsAsync()
    {
        if (_leaseManager is null)
        {
            return;
        }

        int unloaded = await _leaseManager.UnloadIdleModelsAsync();
        await RefreshHardwareInfoAsync();
        _notifications.Publish(
            "Model Cache",
            unloaded > 0 ? $"Unloaded {unloaded} idle model(s)." : "No idle models to unload.",
            ToastSeverity.Info,
            NotificationCategory.System);
    }
}
