using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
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

    public AiModelsSetupViewModel(
        IAiModelSetupPort setup,
        ISettingsService settings,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        IModelLeaseManagerPort? leases = null,
        IHybridSearchPort? search = null,
        IDialogService? dialogs = null)
    {
        _setup = setup ?? throw new ArgumentNullException(nameof(setup));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _leases = leases;
        _search = search;
        _dialogs = dialogs;

        RefreshCommand = new RelayCommand(() => { _setup.Refresh(); Refresh(); }, onError: Report);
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

    /// <summary>Re-reads everything from the setup port.</summary>
    public void Refresh()
    {
        _loaded = true;
        _refreshing = true;
        try
        {
            AppSettings settings = _settings.Current;
            AiStateText = settings.EnableAiFeatures
                ? "AI is on. Each feature uses the model you choose below; Idrak decides how it runs on this machine."
                : $"AI is off: turn on \"{AiGuidance.EnableAiLabel}\" above. Model status is shown anyway.";

            MachineProfileInfo machine = _setup.GetMachineProfile();
            MachineSummary = $"This machine: {machine.LogicalCores} logical cores (AI uses {machine.AiCpuThreads}), "
                + $"{AiGuidance.FormatBytes(machine.TotalRamBytes)} RAM ({AiGuidance.FormatBytes(machine.AvailableRamBytes)} free)"
                + GpuText(machine.Devices ?? []);
            IReadOnlyList<string> folders = _setup.GetSearchFolders();
            SearchFoldersText = folders.Count == 0 ? "No model folder found yet." : "Model folders searched: " + string.Join("; ", folders);

            Features.Clear();
            foreach (AiFeatureReadiness r in _setup.GetFeatureReadiness())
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
            foreach (RecommendedModelInfo m in _setup.GetRecommendedModels())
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
            foreach (InstalledModelInfo m in _setup.GetInstalledModels())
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

            RefreshCodeHelpModel();
            RefreshDevices();
            RefreshLoadedModels();
            RefreshSearchStatus(_search?.Status);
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

    private void RefreshCodeHelpModel()
    {
        List<DeviceOptionRow> options =
        [
            new(string.Empty, "The chat model (default)"),
            .. _setup.GetInstalledModels()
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
            ModelSlotBindings.TryGetPath(_settings.Current, ModelSlotBindings.CodeHelp) ?? string.Empty,
            "A bigger model writes better code, but is slower and needs more memory. A coder model without \"Instruct\" in its name may not follow the instructions.",
            (slot, path) => _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, slot.ToString(), path))));
    }

    private void RefreshDevices()
    {
        DeviceOptions.Clear();
        DeviceOptions.Add(new DeviceOptionRow("auto", "Auto (Idrak chooses)"));
        DeviceOptions.Add(new DeviceOptionRow("cpu", "CPU"));
        foreach (DetectedComputeDevice d in _setup.GetDevices().Where(d => !d.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase) && d.Id.Contains(':', StringComparison.Ordinal)))
        {
            string memory = d.MemoryBytes is > 0 ? $", {AiGuidance.FormatBytes(d.MemoryBytes.Value)}" : string.Empty;
            DeviceOptions.Add(new DeviceOptionRow(d.Id, d.IsAvailable ? $"{d.Name} ({d.Id}{memory})" : $"{d.Name} ({d.Id}, unavailable: {d.UnavailableReason})"));
        }

        string global = _setup.GetDeviceSetting(null);
        GlobalDevice = DeviceOptions.FirstOrDefault(o => o.Value.Equals(global, StringComparison.OrdinalIgnoreCase)) ?? DeviceOptions[0];

        var slotOptions = new List<DeviceOptionRow> { new("global", "Use the global choice") };
        slotOptions.AddRange(DeviceOptions);
        SlotDevices.Clear();
        foreach ((AiModelSlot slot, string label) in new[]
        {
            (AiModelSlot.Chat, "Chat model"),
            (AiModelSlot.Coder, "Code completion model"),
            (AiModelSlot.Embedding, "Search embedding model"),
            (AiModelSlot.Speech, "Speech recognition (Whisper)"),
            (AiModelSlot.SpeechSynthesis, "Text-to-speech")
        })
        {
            SlotDevices.Add(new SlotDeviceRow(slot, label, slotOptions, _setup.GetDeviceSetting(slot), _setup.DescribeDevice(slot),
                (s, v) => _setup.SetDeviceSettingAsync(s, v)));
        }
    }

    private void RefreshLoadedModels()
    {
        IReadOnlyList<LoadedModelLeaseInfo> loaded = _leases?.GetLoadedModels() ?? [];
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
            Refresh();
        }
    }

    private Progress<ModelDownloadProgress> Progress() => new(p =>
        DownloadStatus = $"{p.Key}: {AiGuidance.FormatBytes(p.Received)}" + (p.Total > 0 ? $" of {AiGuidance.FormatBytes(p.Total)} ({p.Percent:0}%)" : string.Empty)
            + (string.IsNullOrWhiteSpace(p.File) ? string.Empty : $" • {p.File}"));

    private async Task UseAsync(string? path)
    {
        AiResult<string> result = await _setup.UseModelAsync(path!);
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

        AiResult<string> result = await _setup.RemoveAsync(row.Path);
        _notifications.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
        Refresh();
    }

    private async Task LinkFolderAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a model folder (it holds config.json and .safetensors)" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        AiResult<string> result = await _setup.LinkFolderAsync(dialog.FolderName);
        _notifications.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);
        Refresh();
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

        RefreshLoadedModels();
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
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
    }

    private bool _loaded;

    private void OnChanged()
    {
        if (_loaded)
        {
            _ = _bus.RunOnUiAsync(Refresh);
        }
    }

    private void OnSettingsChanged(AppSettings settings) => OnChanged();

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
