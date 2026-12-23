using System.Globalization;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Settings;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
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
    private readonly IShellLauncherPort _shellLauncher;
    private readonly IUiDeliveryBus _deliveryBus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IComputeDeviceCatalogPort? _deviceCatalog;
    private readonly IModelLeaseManagerPort? _leaseManager;
    private readonly IDialogService? _dialog;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Dictionary<string, SettingRowViewModel> _rowsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<SettingCategory, List<SettingRowViewModel>> _rowsByCategory = [];

    private AppSettings _working;
    private SettingsCategoryViewModel _selectedCategory;
    private string _searchText = string.Empty;
    private IReadOnlyList<SettingsSectionViewModel> _visibleSections = [];
    private string _detectedDevicesSummary = "CPU";
    private string _loadedModelsSummary = "No models loaded";

    public SettingsViewModel(
        ISettingsService settingsService,
        IAiCapabilities aiCapabilities,
        IShellLauncherPort shellLauncher,
        IUiDeliveryBus deliveryBus,
        INotificationCenter notifications,
        ILogger<SettingsViewModel> logger,
        IComputeDeviceCatalogPort? deviceCatalog = null,
        IModelLeaseManagerPort? leaseManager = null,
        IDialogService? dialog = null)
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
        _working = settingsService.Current;

        OpenSettingsCommand = new RelayCommand(Open, onError: ex => _notifications.ReportCrash("Open Settings", ex));
        CloseSettingsCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Settings", ex));
        ResetToDefaultsCommand = new AsyncRelayCommand(ResetToDefaultsAsync, onError: ex => _notifications.ReportCrash("Reset Settings", ex));
        OpenDataFolderCommand = new RelayCommand(() => OpenDirectory(MaswaddaStorageOptions.Default.DataDirectory, "Data"), onError: ex => _notifications.ReportCrash("Open Data Folder", ex));
        OpenLogsFolderCommand = new RelayCommand(() => OpenDirectory(MaswaddaStorageOptions.Default.LogsDirectory, "Logs"), onError: ex => _notifications.ReportCrash("Open Logs Folder", ex));
        RefreshHardwareInfoCommand = new RelayCommand(RefreshHardwareInfo, onError: ex => _notifications.ReportCrash("Detect Hardware", ex));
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

        RefreshHardwareInfo();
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
        }
    }

    public bool HasNoResults => IsSearching && _visibleSections.Count == 0;

    public string PageTitle => IsSearching ? "Search results" : _selectedCategory.Title;

    public string PageSubtitle => IsSearching
        ? (_visibleSections.Count == 0
            ? $"No setting matches \"{_searchText.Trim()}\". Try another word, such as grid, theme, logs or AI."
            : $"{_visibleSections.Sum(s => s.Rows.Count)} setting(s) match \"{_searchText.Trim()}\"")
        : _selectedCategory.Description;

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

    public string AiStatusSummary => !_working.EnableAiFeatures
        ? "AI features are off"
        : _aiCapabilities.IsConfigured
            ? $"On · {_aiCapabilities.ProviderName} runtime ready"
            : "On · local Idrak runtime";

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
                await text.CommitAsync();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Re-reads every row from <paramref name="settings"/> (after a save here or a change elsewhere, such as the toolbar theme box).</summary>
    public void LoadFromModel(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _working = settings;
        foreach (SettingRowViewModel row in _rowsByKey.Values)
        {
            row.Refresh();
        }

        OnPropertyChanged(nameof(AiStatusSummary));
    }

    protected override void OnOpened()
    {
        LoadFromModel(_settingsService.Current);
        RefreshHardwareInfo();
        RefreshRows(SettingsCatalog.ProbeHardwareAction, SettingsCatalog.UnloadIdleModelsAction);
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

    /// <summary>Applies one change on top of the latest settings and persists it; saves are serialized so quick edits never overwrite each other.</summary>
    private async Task UpdateAsync(Func<AppSettings, AppSettings> change)
    {
        await _saveGate.WaitAsync();
        try
        {
            AppSettings updated = change(_working);
            if (updated == _working)
            {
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

        switch (descriptor)
        {
            case ToggleSettingDescriptor toggle:
                return new ToggleSettingRow(toggle.Key, toggle.Label, toggle.Description,
                    () => toggle.Get(_working), v => UpdateAsync(s => toggle.Set(s, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, OnError = onError };

            case NumberSettingDescriptor number:
                return new NumberSettingRow(number.Key, number.Label, number.Description, number.Range,
                    () => number.Get(_working), v => UpdateAsync(s => number.Set(s, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, OnError = onError };

            case ChoiceSettingDescriptor choice:
                return new ChoiceSettingRow(choice.Key, choice.Label, choice.Description, choice.Options,
                    () => choice.Get(_working), v => UpdateAsync(s => choice.Set(s, v)))
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, OnError = onError };

            case TextSettingDescriptor text:
                TextSettingRow? textRow = null;
                textRow = new TextSettingRow(text.Key, text.Label, text.Description,
                    () => text.Get(_working), v => UpdateAsync(s => text.Set(s, v)))
                {
                    Descriptor = descriptor,
                    Section = descriptor.Section,
                    IsEnabledProvider = enabled,
                    OnError = onError,
                    IsPath = text.IsPath,
                    Placeholder = text.Placeholder,
                    BrowseCommand = text.IsPath
                        ? new AsyncRelayCommand(() => BrowseFolderAsync(textRow!, text.Label), onError: onError)
                        : null
                };
                return textRow;

            case ActionSettingDescriptor action:
                (ICommand command, Func<string?>? status) = ResolveAction(action.ActionId);
                return new ActionSettingRow(action.Key, action.Label, action.Description, action.ButtonLabel, command, status)
                { Descriptor = descriptor, Section = descriptor.Section, IsEnabledProvider = enabled, OnError = onError };

            case InfoSettingDescriptor info:
                Func<string> value = info.Key == "AiStatus" ? () => AiStatusSummary : () => info.Value(_working);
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
        _ => throw new NotSupportedException($"Unknown settings action '{actionId}'.")
    };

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

    private Task BrowseFolderAsync(TextSettingRow row, string title)
    {
        var dialog = new OpenFolderDialog { Title = $"Choose the {title.ToLowerInvariant()}", Multiselect = false };
        if (!string.IsNullOrWhiteSpace(row.Text) && Directory.Exists(row.Text))
        {
            dialog.InitialDirectory = row.Text;
        }

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return Task.CompletedTask;
        }

        row.Text = dialog.FolderName;
        return row.CommitAsync();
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
            DetectedDevicesSummary = available.Count > 0 ? string.Join(" | ", available) : "CPU only";
        }
        else
        {
            DetectedDevicesSummary = $"CPU ({Environment.ProcessorCount} logical cores)";
        }

        if (_leaseManager is not null)
        {
            IReadOnlyList<LoadedModelLeaseInfo> leases = _leaseManager.GetLoadedModels();
            LoadedModelsSummary = leases.Count == 0
                ? "No models in memory"
                : $"{leases.Count} in memory: " + string.Join(", ", leases.Select(l => l.IsPinnedWarm ? $"{l.Name} (kept loaded)" : l.Name));
        }

        RefreshRows(SettingsCatalog.ProbeHardwareAction, SettingsCatalog.UnloadIdleModelsAction);
    }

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
        RefreshHardwareInfo();
        _notifications.Publish(
            "Model Cache",
            unloaded > 0 ? $"Unloaded {unloaded} idle model(s)." : "No idle models to unload.",
            ToastSeverity.Info,
            NotificationCategory.System);
    }
}
