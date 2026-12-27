using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.Services;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels;

/// <summary>One feature row: whether it can run here, on which model, and the fix when it cannot.</summary>
public sealed record AiFeatureRow(string Name, string ModelText, string StatusText, string Message, bool CanRun, string? FixLabel, string? FixModelKey, AiFixKind FixKind);

/// <summary>One recommended model row.</summary>
public sealed record RecommendedModelRow(string Key, string Name, string Purpose, string SizeText, string SourceText, string SourceUrl, string StatusText, string FitText, bool CanDownload, string? Note);

/// <summary>One model found on disk.</summary>
public sealed record InstalledModelRow(string Name, string Path, string SlotText, string SizeText, string FitText, string StatusText, string? Reason, bool CanRemove, bool IsLinked, bool CanUse);

/// <summary>A device choice in a combo box.</summary>
public sealed record DeviceOptionRow(string Value, string Label);

/// <summary>A model slot's device choice.</summary>
public sealed class SlotDeviceRow : ObservableObject
{
    private readonly Func<AiModelSlot, string, Task> _save;
    private DeviceOptionRow? _selected;

    public SlotDeviceRow(AiModelSlot slot, string label, IReadOnlyList<DeviceOptionRow> options, string current, string effective, Func<AiModelSlot, string, Task> save)
    {
        Slot = slot;
        Label = label;
        Options = options;
        Effective = effective;
        _save = save;
        _selected = options.FirstOrDefault(o => o.Value.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? options[0];
    }

    public AiModelSlot Slot { get; }
    public string Label { get; }
    public IReadOnlyList<DeviceOptionRow> Options { get; }
    public string Effective { get; }

    public DeviceOptionRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value) && value is not null)
            {
                _ = _save(Slot, value.Value);
            }
        }
    }
}

/// <summary>
/// The self-contained "AI models" setup control's view model (Settings → AI & Models): this machine, each
/// feature's can-run status with its fix, the recommended models (download only on click, size shown first), the models
/// on disk and which one each feature uses, linking existing folders, device choices (global and per model slot), loaded models, and the
/// search index's status.
/// </summary>
public sealed class AiModelsSetupViewModel : ObservableObject, IDisposable
{
    private readonly IAiModelSetupPort _setup;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly IModelLeaseManagerPort? _leases;
    private readonly IHybridSearchPort? _search;
    private readonly IDialogService? _dialogs;
    private CancellationTokenSource? _downloadCts;
    private DeviceOptionRow? _globalDevice;
    private string _machineSummary = string.Empty;
    private string _searchFoldersText = string.Empty;
    private string _downloadStatus = string.Empty;
    private string _recommendedButtonText = "Download the starter models";
    private string _loadedModelsText = string.Empty;
    private string _searchIndexText = string.Empty;
    private string _aiStateText = string.Empty;
    private bool _isDownloading;
    private bool _searchPaused;
    private bool _refreshing;
    private volatile bool _isShown;
    private AppSettings _shownSettings;
    private readonly Lock _refreshLock = new();
    private Task? _reading;
    private bool _isStale;
    private bool _hasShown;
    private bool _isLoading;
    private string? _loadError;

    public AiModelsSetupViewModel(
        IAiModelSetupPort setup,
        ISettingsService settings,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        IModelLeaseManagerPort? leases = null,
        IHybridSearchPort? search = null,
        IDialogService? dialogs = null,
        ChatModelListing? models = null)
    {
        PadAgentModel = new ChatModelChoiceViewModel(models, new ChatModelOption(null, "Same as chat", "The model of the chat. A chat card can still choose another one."), FunctionModelTrials.Of, FunctionModelTrials.Conditions);
        PadAgentModel.PropertyChanged += OnPadAgentModelChosen;
        _setup = setup ?? throw new ArgumentNullException(nameof(setup));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _leases = leases;
        _search = search;
        _dialogs = dialogs;
        _shownSettings = settings.Current;

        RefreshCommand = new AsyncRelayCommand(() => { _setup.Refresh(); return RefreshAsync(); }, onError: Report);
        DownloadCommand = new AsyncRelayCommand<string>(DownloadAsync, k => !IsDownloading && !string.IsNullOrWhiteSpace(k), Report);
        DownloadRecommendedCommand = new AsyncRelayCommand(DownloadRecommendedAsync, () => !IsDownloading, Report);
        CancelDownloadCommand = new RelayCommand(() => _downloadCts?.Cancel(), () => IsDownloading, Report);
        RemoveCommand = new AsyncRelayCommand<string>(RemoveAsync, p => !string.IsNullOrWhiteSpace(p), Report);
        UseCommand = new AsyncRelayCommand<string>(UseAsync, p => !string.IsNullOrWhiteSpace(p), Report);
        LinkFolderCommand = new AsyncRelayCommand(LinkFolderAsync, onError: Report);
        FixCommand = new AsyncRelayCommand<AiFeatureRow>(FixAsync, r => r is { FixLabel: not null }, Report);
        UnloadModelsCommand = new AsyncRelayCommand(UnloadModelsAsync, onError: Report);
        ToggleSearchIndexingCommand = new RelayCommand(ToggleSearchIndexing, () => _search is not null, Report);
        OpenSourceCommand = new RelayCommand<string>(OpenSource, u => !string.IsNullOrWhiteSpace(u), Report);

        _setup.ModelsChanged += OnChanged;
        _settings.SettingsChanged += OnSettingsChanged;
        if (_search is not null)
        {
            _search.StatusChanged += OnSearchStatus;
        }
    }

    public ObservableCollection<AiFeatureRow> Features { get; } = [];
    public ObservableCollection<RecommendedModelRow> RecommendedModels { get; } = [];
    public ObservableCollection<InstalledModelRow> InstalledModels { get; } = [];
    public ObservableCollection<DeviceOptionRow> DeviceOptions { get; } = [];
    public ObservableCollection<SlotDeviceRow> SlotDevices { get; } = [];

    /// <summary>The model of the code helpers (<see cref="AiModelSlot.CodeHelp"/>): one row, empty until the models are read.</summary>
    public ObservableCollection<SlotDeviceRow> CodeHelpModel { get; } = [];

    /// <summary>The model of the pad agent in every chat card that has not chosen one.</summary>
    public ChatModelChoiceViewModel PadAgentModel { get; }

    public ICommand RefreshCommand { get; }
    public ICommand DownloadCommand { get; }
    public ICommand DownloadRecommendedCommand { get; }
    public ICommand CancelDownloadCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand UseCommand { get; }
    public ICommand LinkFolderCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand UnloadModelsCommand { get; }
    public ICommand ToggleSearchIndexingCommand { get; }
    public ICommand OpenSourceCommand { get; }

    public DeviceOptionRow? GlobalDevice
    {
        get => _globalDevice;
        set
        {
            if (SetProperty(ref _globalDevice, value) && value is not null && !_refreshing)
            {
                _ = _setup.SetDeviceSettingAsync(null, value.Value);
            }
        }
    }

    /// <summary>The first reading is under way. Later ones keep the lists on screen while they run.</summary>
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }

    /// <summary>Why nothing is listed, when the first reading failed.</summary>
    public string? LoadError { get => _loadError; private set => SetProperty(ref _loadError, value); }

    public string AiStateText { get => _aiStateText; private set => SetProperty(ref _aiStateText, value); }
    public string MachineSummary { get => _machineSummary; private set => SetProperty(ref _machineSummary, value); }
    public string SearchFoldersText { get => _searchFoldersText; private set => SetProperty(ref _searchFoldersText, value); }
    public string DownloadStatus { get => _downloadStatus; private set => SetProperty(ref _downloadStatus, value); }
    public string RecommendedButtonText { get => _recommendedButtonText; private set => SetProperty(ref _recommendedButtonText, value); }
    public string LoadedModelsText { get => _loadedModelsText; private set => SetProperty(ref _loadedModelsText, value); }
    public string SearchIndexText { get => _searchIndexText; private set => SetProperty(ref _searchIndexText, value); }
    public string SearchIndexingButtonText => _searchPaused ? "Resume index updates" : "Pause index updates";

    public bool IsDownloading
    {
        get => _isDownloading;
        private set
        {
            if (SetProperty(ref _isDownloading, value))
            {
                ((AsyncRelayCommand)DownloadCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)DownloadRecommendedCommand).NotifyCanExecuteChanged();
                ((RelayCommand)CancelDownloadCommand).NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// Reads everything again from the setup port, away from the window: Idrak opens every installed model to say how it
    /// fits, which takes seconds. A call during a reading makes that one read once more, however many calls there were.
    /// </summary>
    public Task RefreshAsync()
    {
        lock (_refreshLock)
        {
            _isStale = true;
            return _reading ??= Task.Run(ReadAndShowAsync);
        }
    }

    private async Task ReadAndShowAsync()
    {
        while (true)
        {
            lock (_refreshLock)
            {
                if (!_isStale)
                {
                    _reading = null;
                    return;
                }

                _isStale = false;
            }

            try
            {
                await _bus.RunOnUiAsync(() => (IsLoading, LoadError) = (!_hasShown, null));
                Reading reading = Read();
                await _bus.RunOnUiAsync(() => Show(reading));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Report(ex);
                await _bus.RunOnUiAsync(() => (IsLoading, LoadError) = (false, _hasShown ? null : $"The models could not be read: {ex.Message} Use Rescan to try again."));
            }
        }
    }

    /// <summary>All that the panel shows, read at one time.</summary>
    private sealed record Reading(
        AppSettings Settings,
        MachineProfileInfo Machine,
        IReadOnlyList<string> Folders,
        IReadOnlyList<AiFeatureReadiness> Features,
        IReadOnlyList<RecommendedModelInfo> Recommended,
        IReadOnlyList<InstalledModelInfo> Installed,
        IReadOnlyList<DetectedComputeDevice> Devices,
        string GlobalDevice,
        IReadOnlyList<(AiModelSlot Slot, string Label, string Device, string Effective)> SlotDevices,
        IReadOnlyList<LoadedModelLeaseInfo> Loaded,
        HybridSearchStatus? Search);

    private Reading Read() => new(
        _settings.Current,
        _setup.GetMachineProfile(),
        _setup.GetSearchFolders(),
        _setup.GetFeatureReadiness(),
        _setup.GetRecommendedModels(),
        _setup.GetInstalledModels(),
        _setup.GetDevices(),
        _setup.GetDeviceSetting(null),
        [.. SlotLabels.Select(s => (s.Slot, s.Label, _setup.GetDeviceSetting(s.Slot), _setup.DescribeDevice(s.Slot)))],
        _leases?.GetLoadedModels() ?? [],
        _search?.Status);

    private static readonly (AiModelSlot Slot, string Label)[] SlotLabels =
    [
        (AiModelSlot.Chat, "Chat model"),
        (AiModelSlot.Coder, "Code completion model"),
        (AiModelSlot.Embedding, "Search embedding model"),
        (AiModelSlot.Speech, "Speech recognition (Whisper)"),
        (AiModelSlot.SpeechSynthesis, "Text-to-speech")
    ];

    private void Show(Reading reading)
    {
        _refreshing = true;
        try
        {
            AppSettings settings = reading.Settings;
            AiStateText = settings.EnableAiFeatures
                ? "AI is on. Each feature uses the model you choose below; Idrak decides how it runs on this machine."
                : $"AI is off: turn on \"{AiGuidance.EnableAiLabel}\" above. Model status is shown anyway.";

            MachineProfileInfo machine = reading.Machine;
            MachineSummary = $"This machine: {machine.LogicalCores} logical cores (AI uses {machine.AiCpuThreads}), "
                + $"{AiGuidance.FormatBytes(machine.TotalRamBytes)} RAM ({AiGuidance.FormatBytes(machine.AvailableRamBytes)} free)"
                + GpuText(machine.Devices ?? []);
            IReadOnlyList<string> folders = reading.Folders;
            SearchFoldersText = folders.Count == 0 ? "No model folder found yet." : "Model folders searched: " + string.Join("; ", folders);

            Features.Clear();
            foreach (AiFeatureReadiness r in reading.Features)
            {
                AiFeatureDescriptor d = AiFeatureCatalog.Get(r.Feature);
                string status = r.State switch
                {
                    AiReadinessState.Ready => "Ready",
                    AiReadinessState.ReadyWithFallback => "Ready (fallback)",
                    AiReadinessState.AiOff => "AI off",
                    AiReadinessState.FeatureOff => "Turned off",
                    AiReadinessState.ModelMissing => "Model missing",
                    _ => "Unavailable"
                };
                Features.Add(new AiFeatureRow(r.FeatureName, r.ModelName ?? (d.Slot == AiModelSlot.None ? "no model needed" : "—"), status, r.Message, r.CanRun,
                    r.Fix?.Label, r.Fix?.ModelKey, r.Fix?.Kind ?? AiFixKind.None));
            }

            RecommendedModels.Clear();
            long missingBytes = 0;
            foreach (RecommendedModelInfo m in reading.Recommended)
            {
                if (m.CanDownload && IsInRecommendedSet(m.Key))
                {
                    missingBytes += m.DownloadBytes;
                }

                RecommendedModels.Add(new RecommendedModelRow(
                    m.Key,
                    m.DisplayName,
                    m.Purpose,
                    $"{AiGuidance.FormatBytes(m.DownloadBytes)} • {AiGuidance.FormatParameters(m.Parameters)} parameters",
                    $"{m.Source} • {m.License}",
                    m.SourceUrl,
                    m.IsInstalled ? "Installed" : "Not installed",
                    FitText(m.Fit),
                    m.CanDownload,
                    m.DownloadNote));
            }

            RecommendedButtonText = missingBytes > 0
                ? $"Download the starter models ({AiGuidance.FormatBytes(missingBytes)} from Hugging Face)"
                : "The starter models are installed";

            InstalledModels.Clear();
            foreach (InstalledModelInfo m in reading.Installed)
            {
                InstalledModels.Add(new InstalledModelRow(
                    m.Name,
                    m.Path,
                    m.Slot == AiModelSlot.None ? (m.Architecture ?? "unknown") : AiFeatureCatalog.SlotPurpose(m.Slot),
                    (m.Parameters is > 0 ? AiGuidance.FormatParameters(m.Parameters.Value) + " • " : string.Empty) + AiGuidance.FormatBytes(m.DiskBytes),
                    FitText(m.Fit),
                    m.IsInUse ? "In use" : m.IsUsable ? "Usable" : "Not used",
                    m.RejectionReason,
                    m.CanRemove,
                    m.IsLinked,
                    m.IsUsable && !m.IsInUse && m.Slot != AiModelSlot.None));
            }

            ShowCodeHelpModel(reading);
            PadAgentModel.Choose(ModelSlotBindings.TryGetPath(reading.Settings, ModelSlotBindings.PadAgent));
            _ = ListPadAgentModelsAsync();
            ShowDevices(reading);
            ShowLoadedModels(reading.Loaded);
            RefreshSearchStatus(reading.Search);
            _hasShown = true;
            IsLoading = false;
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Every GPU Idrak can use, each once (Idrak lists a card again for every driver that reaches it).</summary>
    private static string GpuText(IReadOnlyList<DetectedComputeDevice> devices)
    {
        List<string> gpus = devices
            .Where(d => d.IsAvailable && d.Id.Contains(':', StringComparison.Ordinal))
            .DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.MemoryBytes is > 0 ? $"{d.Name} ({AiGuidance.FormatBytes(d.MemoryBytes.Value)})" : d.Name)
            .ToList();
        return gpus.Count == 0 ? ", no GPU detected." : $", GPU: {string.Join("; ", gpus)}.";
    }

    private void ShowCodeHelpModel(Reading reading)
    {
        List<DeviceOptionRow> options =
        [
            new(string.Empty, "The chat model (default)"),
            .. reading.Installed
                .Where(m => m.IsUsable && m.Slot is AiModelSlot.Chat or AiModelSlot.Coder)
                .Select(m => new DeviceOptionRow(m.Path, string.Join(" · ", new[]
                {
                    m.Name,
                    m.Slot == AiModelSlot.Coder ? "coder" : "chat",
                    m.Parameters is > 0 ? AiGuidance.FormatParameters(m.Parameters.Value) : string.Empty,
                    AiGuidance.FormatBytes(m.DiskBytes),
                    FitText(m.Fit)
                }.Where(t => t.Length > 0))))
        ];
        CodeHelpModel.Clear();
        CodeHelpModel.Add(new SlotDeviceRow(
            AiModelSlot.CodeHelp,
            "Model for code help",
            options,
            ModelSlotBindings.TryGetPath(reading.Settings, ModelSlotBindings.CodeHelp) ?? string.Empty,
            "A bigger model writes better code, but is slower and needs more memory. A coder model without \"Instruct\" in its name may not follow the instructions.",
            (slot, path) => _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, slot.ToString(), path))));
    }

    private void OnPadAgentModelChosen(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath) && !_refreshing)
        {
            _ = SavePadAgentModelAsync(PadAgentModel.SelectedPath);
        }
    }

    private async Task SavePadAgentModelAsync(string? path)
    {
        try
        {
            await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.PadAgent, path));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(ex);
        }
    }

    private async Task ListPadAgentModelsAsync()
    {
        try
        {
            await PadAgentModel.ListAsync(withFits: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(ex);
        }
    }

    private void ShowDevices(Reading reading)
    {
        DeviceOptions.Clear();
        DeviceOptions.Add(new DeviceOptionRow("auto", "Auto (Idrak chooses)"));
        DeviceOptions.Add(new DeviceOptionRow("cpu", "CPU"));
        foreach (DetectedComputeDevice d in reading.Devices.Where(d => !d.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase) && d.Id.Contains(':', StringComparison.Ordinal)))
        {
            string memory = d.MemoryBytes is > 0 ? $", {AiGuidance.FormatBytes(d.MemoryBytes.Value)}" : string.Empty;
            DeviceOptions.Add(new DeviceOptionRow(d.Id, d.IsAvailable ? $"{d.Name} ({d.Id}{memory})" : $"{d.Name} ({d.Id}, unavailable: {d.UnavailableReason})"));
        }

        GlobalDevice = DeviceOptions.FirstOrDefault(o => o.Value.Equals(reading.GlobalDevice, StringComparison.OrdinalIgnoreCase)) ?? DeviceOptions[0];

        var slotOptions = new List<DeviceOptionRow> { new("global", "Use the global choice") };
        slotOptions.AddRange(DeviceOptions);
        SlotDevices.Clear();
        foreach ((AiModelSlot slot, string label, string device, string effective) in reading.SlotDevices)
        {
            SlotDevices.Add(new SlotDeviceRow(slot, label, slotOptions, device, effective,
                (s, v) => _setup.SetDeviceSettingAsync(s, v)));
        }
    }

    private void ShowLoadedModels(IReadOnlyList<LoadedModelLeaseInfo> loaded)
    {
        LoadedModelsText = loaded.Count == 0
            ? "No model is loaded. Models load only when you run an AI action, and unload after they sit idle."
            : "Loaded now: " + string.Join(", ", loaded.Select(l => $"{l.Name} ({l.Role}{(l.IsPinnedWarm ? ", kept warm" : l.ExpiresAt is { } e ? $", unloads {e.ToLocalTime():HH:mm}" : string.Empty)})"));
    }

    private void RefreshSearchStatus(HybridSearchStatus? status)
    {
        if (status is null)
        {
            SearchIndexText = "Search index: not available.";
            return;
        }

        _searchPaused = status.IsPaused;
        SearchIndexText = status.IsBuilding
            ? "Search index: updating…"
            : $"Search index: {status.IndexedCards} card(s), {(status.Mode == HybridSearchMode.Hybrid ? $"by meaning + keywords ({status.EmbeddingModel})" : "keywords only")}"
              + (status.IsPaused ? $", updates paused ({status.PendingChanges} waiting)" : string.Empty) + ".";
        OnPropertyChanged(nameof(SearchIndexingButtonText));
    }

    private static bool IsInRecommendedSet(string key) => key is "qwen3-0.6b" or "qwen2.5-coder-0.5b" or "minilm-l12-multilingual" or "whisper-base";

    private static string FitText(MachineFitVerdict fit) => fit switch
    {
        MachineFitVerdict.Fits => "Fits this machine now",
        MachineFitVerdict.Tight => "Idrak splits or streams it",
        MachineFitVerdict.DoesNotFit => "Idrak finds no room for it now",
        _ => string.Empty
    };

    private async Task DownloadAsync(string? key)
    {
        RecommendedModelRow? row = RecommendedModels.FirstOrDefault(r => r.Key == key);
        if (row is null)
        {
            return;
        }

        if (_dialogs is not null && !await _dialogs.ConfirmAsync("Download model", $"Download {row.Name} ({row.SizeText}) from {row.SourceText}?", "Download", "Cancel", DialogTone.Info))
        {
            return;
        }

        await RunDownloadAsync(ct => _setup.DownloadAsync(row.Key, Progress(), ct), row.Name);
    }

    private async Task DownloadRecommendedAsync()
    {
        if (_dialogs is not null && !await _dialogs.ConfirmAsync("Download the starter models", $"{RecommendedButtonText}?", "Download", "Cancel", DialogTone.Info))
        {
            return;
        }

        await RunDownloadAsync(ct => _setup.DownloadRecommendedAsync(Progress(), ct), "the starter models");
    }

    private async Task RunDownloadAsync(Func<CancellationToken, Task<AiResult<string>>> download, string what)
    {
        _downloadCts = new CancellationTokenSource();
        IsDownloading = true;
        DownloadStatus = $"Downloading {what}…";
        try
        {
            AiResult<string> result = await Task.Run(() => download(_downloadCts.Token));
            DownloadStatus = result.Message ?? (result.IsSuccess ? "Done." : "The download failed.");
            _notifications.Publish("AI models", DownloadStatus, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
        }
        finally
        {
            IsDownloading = false;
            _downloadCts.Dispose();
            _downloadCts = null;
            _ = RefreshAsync();
        }
    }

    private Progress<ModelDownloadProgress> Progress() => new(p =>
        DownloadStatus = $"{p.Key}: {AiGuidance.FormatBytes(p.Received)}" + (p.Total > 0 ? $" of {AiGuidance.FormatBytes(p.Total)} ({p.Percent:0}%)" : string.Empty)
            + (string.IsNullOrWhiteSpace(p.File) ? string.Empty : $" • {p.File}"));

    private async Task UseAsync(string? path)
    {
        AiResult<string> result = await Task.Run(() => _setup.UseModelAsync(path!));
        _notifications.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
    }

    private async Task RemoveAsync(string? path)
    {
        InstalledModelRow? row = InstalledModels.FirstOrDefault(m => m.Path == path);
        if (row is null)
        {
            return;
        }

        string question = row.IsLinked ? $"Unlink {row.Name}? Its files stay where they are." : $"Delete {row.Name} ({row.SizeText}) from disk?\n{row.Path}";
        if (_dialogs is not null && !await _dialogs.ConfirmAsync("Remove model", question, row.IsLinked ? "Unlink" : "Delete", "Cancel"))
        {
            return;
        }

        AiResult<string> result = await Task.Run(() => _setup.RemoveAsync(row.Path));
        _notifications.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
        await RefreshAsync();
    }

    private async Task LinkFolderAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a model folder (it holds config.json and .safetensors)" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        AiResult<string> result = await Task.Run(() => _setup.LinkFolderAsync(dialog.FolderName));
        _notifications.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
        await RefreshAsync();
    }

    private async Task FixAsync(AiFeatureRow? row)
    {
        if (row is null)
        {
            return;
        }

        switch (row.FixKind)
        {
            case AiFixKind.DownloadModel when row.FixModelKey is not null:
                await DownloadAsync(row.FixModelKey);
                break;
            case AiFixKind.TurnOnAi:
                await _settings.SaveAsync(_settings.Current with { EnableAiFeatures = true });
                break;
            case AiFixKind.OpenSettings when row.FixModelKey is not null:
                await LinkFolderAsync();
                break;
            default:
                _notifications.Publish(row.Name, row.Message, ToastSeverity.Info, NotificationCategory.Feature);
                break;
        }
    }

    private async Task UnloadModelsAsync()
    {
        if (_leases is not null)
        {
            await _leases.UnloadAllModelsAsync();
        }

        ShowLoadedModels(_leases?.GetLoadedModels() ?? []);
    }

    private void ToggleSearchIndexing()
    {
        if (_search is null)
        {
            return;
        }

        if (_searchPaused)
        {
            _search.ResumeIndexing();
        }
        else
        {
            _search.PauseIndexing();
        }

        RefreshSearchStatus(_search.Status);
    }

    private static void OpenSource(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            Browser.Open(uri.ToString());
        }
    }

    /// <summary>Set by the panel. Hidden, it reads nothing: it reads everything when it is shown.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            _isShown = value;
            OnChanged();
        }
    }

    private void OnChanged()
    {
        if (_isShown)
        {
            _ = RefreshAsync();
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        if (!AiSettingsScope.Same(Interlocked.Exchange(ref _shownSettings, settings), settings))
        {
            OnChanged();
        }
    }

    private void OnSearchStatus(HybridSearchStatus status) => _ = _bus.RunOnUiAsync(() => RefreshSearchStatus(status));

    private void Report(Exception ex) =>
        _notifications.Publish("AI models", ex.Message, ToastSeverity.Warning, NotificationCategory.Update);

    public void Dispose()
    {
        _setup.ModelsChanged -= OnChanged;
        _settings.SettingsChanged -= OnSettingsChanged;
        if (_search is not null)
        {
            _search.StatusChanged -= OnSearchStatus;
        }

        _downloadCts?.Dispose();
    }
}
