using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Everything the "AI models" setup control shows and does: the tier, this machine (RAM, devices), each feature's
/// readiness, the recommended models with their size, source and fit, the models found on disk with the policy's verdict,
/// downloads (only on the user's click, size-checked), removal, linking existing folders, and device choices.
/// </summary>
public sealed class IdrakAiModelSetupService : IAiModelSetupPort, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakFeatureReadinessService _readiness;
    private readonly IMachineProfileProvider _machine;
    private readonly IdrakDeviceResolver _devices;
    private readonly IdrakModelDownloader _downloader;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakAiModelSetupService> _logger;

    public IdrakAiModelSetupService(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakFeatureReadinessService readiness,
        IMachineProfileProvider machine,
        IdrakDeviceResolver devices,
        IdrakModelDownloader downloader,
        IOperationTracker operations,
        ILogger<IdrakAiModelSetupService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _machine = machine ?? throw new ArgumentNullException(nameof(machine));
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _locator.ModelsChanged += OnModelsChanged;
    }

    public event Action? ModelsChanged;

    public AiModelTier CurrentTier => _settings.Current.ModelTier;

    public MachineProfileInfo GetMachineProfile() => _machine.GetProfile(includeDevices: true);

    public IReadOnlyList<string> GetSearchFolders() => [.. _locator.GetSearchRoots(), .. _locator.GetLinkedFolders().Select(f => f + " (linked)")];

    public IReadOnlyList<AiFeatureReadiness> GetFeatureReadiness() => _readiness.CheckAll();

    public IReadOnlyList<RecommendedModelInfo> GetRecommendedModels()
    {
        IReadOnlyList<DiscoveredIdrakModel> installed = _locator.DiscoverInstalledModels();
        MachineProfileInfo machine = _machine.GetProfile();
        AiModelTier tier = CurrentTier;
        return
        [
            .. RecommendedModels.All.Select(r =>
            {
                DiscoveredIdrakModel? match = installed.FirstOrDefault(m => m.IsUsable && RecommendedModels.Match(m)?.Key == r.Key);
                var asModel = new DiscoveredIdrakModel(r.DisplayName, string.Empty, RoleOf(r.Slot), null, false)
                {
                    Parameters = r.Parameters,
                    DiskBytes = r.ApproxDownloadBytes
                };
                MachineFitVerdict fit = ModelTierPolicy.MachineFit(asModel, machine, _devices.ChooseFor(r.Slot, ModelTierPolicy.EstimateRuntimeBytes(asModel, onGpu: true)));
                bool offered = r.Tier <= tier;
                string? note = !offered
                    ? $"Needs the {AiGuidance.TierLabel(r.Tier)} tier."
                    : r.ManualInstallNote;
                return new RecommendedModelInfo(r.Key, r.Slot, r.Tier, r.DisplayName, r.Source, r.SourceUrl, r.ApproxDownloadBytes, r.Parameters,
                    r.License, r.Purpose, match is not null, match?.Path, fit, offered && r.CanDownload && match is null, note);
            })
        ];
    }

    public IReadOnlyList<InstalledModelInfo> GetInstalledModels()
    {
        AiModelTier tier = CurrentTier;
        MachineProfileInfo machine = _machine.GetProfile();
        HashSet<string> inUse = new(
            Enum.GetValues<AiModelSlot>()
                .Where(s => s != AiModelSlot.None)
                .Select(s => _locator.Resolve(s, tier, machine, _readiness.DeviceFor).Chosen?.Path)
                .Where(p => p is not null)
                .Select(p => p!),
            StringComparer.OrdinalIgnoreCase);
        return
        [
            .. _locator.DiscoverInstalledModels().Select(m =>
            {
                ModelSizeVerdict size = ModelTierPolicy.SizeVerdict(m, tier);
                MachineFitVerdict fit = m.IsUsable ? ModelTierPolicy.MachineFit(m, machine, _readiness.DeviceFor(m)) : MachineFitVerdict.Unknown;
                string? reason = m.Rejection
                    ?? (ModelTierPolicy.IsToyChatModel(m) ? "too small to be a real chat model (a test checkpoint)" : null)
                    ?? (size == ModelSizeVerdict.TooBig ? $"over the {AiGuidance.TierLabel(tier)} tier ({AiGuidance.TierLimitText(tier)})" : null)
                    ?? (fit == MachineFitVerdict.DoesNotFit ? "does not fit this machine's memory" : null);
                return new InstalledModelInfo(
                    m.Name,
                    m.Path,
                    ModelTierPolicy.SlotFor(m.Role),
                    m.Architecture,
                    m.Parameters,
                    m.DiskBytes,
                    size,
                    fit,
                    m.IsUsable && reason is null,
                    reason,
                    m.IsLinked,
                    CanRemove(m),
                    inUse.Contains(m.Path));
            })
        ];
    }

    public async Task<AiResult<string>> DownloadAsync(string key, IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        RecommendedModel? model = RecommendedModels.Find(key);
        if (model is null)
        {
            return AiResult<string>.Fail($"'{key}' is not a recommended model.");
        }

        if (!model.CanDownload)
        {
            return AiResult<string>.Fail(model.ManualInstallNote ?? $"{model.DisplayName} can't be downloaded from here.");
        }

        if (model.Tier > CurrentTier)
        {
            return AiResult<string>.Fail($"{model.DisplayName} is a {AiGuidance.TierLabel(model.Tier)}-tier model; switch tier first in {AiGuidance.SettingsPath}.");
        }

        using IOperationHandle op = _operations.Begin($"Downloading {model.DisplayName}", model.Source, 0);
        try
        {
            AiResult<string> result = await _downloader.DownloadAsync(model.Repository!, model.Key, CurrentTier, progress, op, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                op.Complete(result.Message);
            }
            else
            {
                op.Fail(result.Message ?? "Download refused");
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            op.Fail("Download cancelled");
            return AiResult<string>.Fail($"The download of {model.DisplayName} was cancelled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Download of {Model} failed.", model.Key);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail(AiGuidance.Failed($"Downloading {model.DisplayName}", ex));
        }
    }

    public async Task<AiResult<string>> DownloadRecommendedAsync(IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        List<RecommendedModelInfo> missing = [.. GetRecommendedModels().Where(r => r.CanDownload && r.Tier == CurrentTier && RecommendedModels.Find(r.Key)!.InRecommendedSet)];
        if (missing.Count == 0)
        {
            return new AiResult<string>(AiCapabilityStatus.Ready, string.Empty, "Every recommended model for this tier is already installed.");
        }

        var done = new List<string>();
        foreach (RecommendedModelInfo model in missing)
        {
            AiResult<string> result = await DownloadAsync(model.Key, progress, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return AiResult<string>.Fail($"{(done.Count > 0 ? $"Downloaded {string.Join(", ", done)}; " : string.Empty)}{model.DisplayName} failed: {result.Message}");
            }

            done.Add(model.DisplayName);
        }

        return new AiResult<string>(AiCapabilityStatus.Ready, string.Join(", ", done), $"Downloaded {string.Join(", ", done)}.");
    }

    public async Task<AiResult<string>> RemoveAsync(string path, CancellationToken ct = default)
    {
        DiscoveredIdrakModel? model = _locator.DiscoverInstalledModels().FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            return AiResult<string>.Fail("That model is no longer on disk.");
        }

        if (model.IsLinked || IsLinkedPath(path))
        {
            IEnumerable<string> linked = AiSettingLists.Paths(_settings.Current.LinkedModelFolders).Where(f => !IsSameOrParent(f, path));
            await _settings.SaveAsync(_settings.Current with { LinkedModelFolders = AiSettingLists.JoinPaths(linked) }, ct).ConfigureAwait(false);
            _locator.Invalidate();
            return new AiResult<string>(AiCapabilityStatus.Ready, path, $"Unlinked {model.Name} (its files were not touched).");
        }

        if (!CanRemove(model))
        {
            return AiResult<string>.Fail($"{model.Name} is outside the model caches Maswadda manages; delete it yourself if you want it gone.");
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else
            {
                Directory.Delete(path, recursive: true);
            }

            // An emptied Hugging Face repo folder (<owner>/<name> above the revision) goes too.
            DirectoryInfo? parent = Directory.GetParent(path.TrimEnd(Path.DirectorySeparatorChar));
            if (parent is not null && parent.Exists && !parent.EnumerateFileSystemInfos().Any())
            {
                parent.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AiResult<string>.Fail($"Could not remove {model.Name}: {ex.Message}");
        }

        _locator.Invalidate();
        return new AiResult<string>(AiCapabilityStatus.Ready, path, $"Removed {model.Name} ({AiGuidance.FormatBytes(model.DiskBytes)} freed).");
    }

    public async Task<AiResult<string>> LinkFolderAsync(string folder, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || (!Directory.Exists(folder) && !File.Exists(folder)))
        {
            return AiResult<string>.Fail($"'{folder}' does not exist.");
        }

        string full = Path.GetFullPath(folder);
        IReadOnlyList<string> current = AiSettingLists.Paths(_settings.Current.LinkedModelFolders);
        if (!current.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            await _settings.SaveAsync(_settings.Current with { LinkedModelFolders = AiSettingLists.JoinPaths([.. current, full]) }, ct).ConfigureAwait(false);
        }

        _locator.Invalidate();
        List<DiscoveredIdrakModel> found = [.. _locator.DiscoverInstalledModels().Where(m => IsSameOrParent(full, m.Path))];
        if (found.Count == 0)
        {
            return AiResult<string>.Fail($"Linked {full}, but no model was found in it (a model folder holds config.json and .safetensors weights).");
        }

        string names = string.Join(", ", found.Select(m => m.IsUsable ? $"{m.Name} ({ModelTierPolicy.SlotFor(m.Role)})" : $"{m.Name} (not used: {m.Rejection})"));
        return new AiResult<string>(AiCapabilityStatus.Ready, full, $"Linked {full}: {names}.");
    }

    public async Task SetTierAsync(AiModelTier tier, CancellationToken ct = default)
    {
        if (_settings.Current.ModelTier != tier)
        {
            await _settings.SaveAsync(_settings.Current with { ModelTier = tier }, ct).ConfigureAwait(false);
        }
    }

    public IReadOnlyList<DetectedComputeDevice> GetDevices() => _devices.GetDetectedDevices();

    public string GetDeviceSetting(AiModelSlot? slot)
    {
        AppSettings s = _settings.Current;
        if (slot is null)
        {
            return string.IsNullOrWhiteSpace(s.AiDevice) ? DeviceSelector.Auto : s.AiDevice;
        }

        return AiSettingLists.Map(s.AiSlotDevices).TryGetValue(slot.Value.ToString(), out string? own) && !string.IsNullOrWhiteSpace(own) ? own : "global";
    }

    public async Task SetDeviceSettingAsync(AiModelSlot? slot, string setting, CancellationToken ct = default)
    {
        AppSettings s = _settings.Current;
        string value = string.IsNullOrWhiteSpace(setting) ? DeviceSelector.Auto : setting.Trim();
        if (slot is null)
        {
            await _settings.SaveAsync(s with { AiDevice = value }, ct).ConfigureAwait(false);
            return;
        }

        var map = new Dictionary<string, string>(AiSettingLists.Map(s.AiSlotDevices), StringComparer.OrdinalIgnoreCase);
        if (value.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            map.Remove(slot.Value.ToString());
        }
        else
        {
            map[slot.Value.ToString()] = value;
        }

        await _settings.SaveAsync(s with { AiSlotDevices = AiSettingLists.JoinMap(map) }, ct).ConfigureAwait(false);
    }

    public string DescribeDevice(AiModelSlot slot)
    {
        DiscoveredIdrakModel? model = _locator.Resolve(slot, CurrentTier, _machine.GetProfile(), _readiness.DeviceFor).Chosen;
        return (model is null ? _devices.ChooseFor(slot, 0) : _readiness.DeviceFor(model)).Describe();
    }

    public void Refresh() => _locator.Invalidate();

    private bool CanRemove(DiscoveredIdrakModel model)
    {
        if (model.IsLinked || IsLinkedPath(model.Path))
        {
            return true;                                                     // removal = unlink
        }

        IEnumerable<string> managed = IdrakModelLocator.IdrakCacheRoots().Append(IdrakModelLocator.DefaultModelsDirectory).Append(_locator.GetDownloadsCacheDirectory());
        return managed.Any(root => IsSameOrParent(root, model.Path) && !string.Equals(Path.GetFullPath(root), Path.GetFullPath(model.Path), StringComparison.OrdinalIgnoreCase));
    }

    private bool IsLinkedPath(string path) => _locator.GetLinkedFolders().Any(l => IsSameOrParent(l, path));

    private static bool IsSameOrParent(string parent, string path)
    {
        string p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        string c = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        return c.Equals(p, StringComparison.OrdinalIgnoreCase) || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static IdrakModelRole RoleOf(AiModelSlot slot) => ModelTierPolicy.RoleFor(slot) ?? IdrakModelRole.Unknown;

    private void OnModelsChanged() => ModelsChanged?.Invoke();

    public void Dispose() => _locator.ModelsChanged -= OnModelsChanged;
}
