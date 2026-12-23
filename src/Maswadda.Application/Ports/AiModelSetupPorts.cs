using Maswadda.Application.Ai;
using Maswadda.Application.Models;

namespace Maswadda.Application.Ports;

/// <summary>Why a feature can or cannot run on this machine right now.</summary>
public enum AiReadinessState
{
    /// <summary>The feature's model is installed, fits the tier and this machine.</summary>
    Ready = 0,

    /// <summary>The feature runs, but with its fallback (no model for it).</summary>
    ReadyWithFallback = 1,

    AiOff = 2,
    FeatureOff = 3,
    ModelMissing = 4,
    ModelTooBigForTier = 5,
    NotEnoughMemory = 6,
    NeedsHigherTier = 7,
    TierNeedsHardware = 8,
    Unavailable = 9
}

/// <summary>The one-click fix a readiness message offers.</summary>
public enum AiFixKind
{
    None = 0,
    TurnOnAi = 1,
    TurnOnFeature = 2,
    DownloadModel = 3,
    SwitchTier = 4,
    UseTinyAlternative = 5,
    OpenSettings = 6
}

/// <summary>A fix: its label, and the model to download or tier to switch to.</summary>
public sealed record AiFixAction(AiFixKind Kind, string Label, string? ModelKey = null, AiModelTier? Tier = null);

/// <summary>
/// Whether <see cref="Feature"/> can run here, the plain reason when it cannot (what is needed against what this machine
/// has, or the missing model and its size), and the fix. Bind a button's IsEnabled to <see cref="CanRun"/> and its
/// tooltip to <see cref="Message"/>.
/// </summary>
public sealed record AiFeatureReadiness(
    AiFeatureId Feature,
    string FeatureName,
    AiReadinessState State,
    string Message,
    string? ModelName = null,
    string? Needed = null,
    string? Available = null,
    AiFixAction? Fix = null)
{
    public bool CanRun => State is AiReadinessState.Ready or AiReadinessState.ReadyWithFallback;
}

/// <summary>Checks every AI feature against the tier, the installed models and this machine's RAM, VRAM and CPU.</summary>
public interface IAiFeatureReadinessPort
{
    AiFeatureReadiness Check(AiFeatureId feature);
    IReadOnlyList<AiFeatureReadiness> CheckAll();

    /// <summary>Raised when settings, installed models or the tier change (re-query buttons and tooltips then).</summary>
    event Action? ReadinessChanged;
}

/// <summary>Whether a model is small enough for the tier.</summary>
public enum ModelSizeVerdict
{
    Tiny = 0,
    Ok = 1,
    TooBig = 2,
    Unknown = 3
}

/// <summary>Whether a model fits this machine's memory.</summary>
public enum MachineFitVerdict
{
    Fits = 0,
    Tight = 1,
    DoesNotFit = 2,
    Unknown = 3
}

/// <summary>This machine as the AI policy sees it.</summary>
public sealed record MachineProfileInfo(
    int LogicalCores,
    long TotalRamBytes,
    long AvailableRamBytes,
    string? GpuName,
    long? GpuMemoryBytes,
    string ComputeDevice,
    int AiCpuThreads,
    IReadOnlyList<DetectedComputeDevice>? Devices = null);

/// <summary>A curated model Maswadda recommends for one slot at one tier.</summary>
public sealed record RecommendedModelInfo(
    string Key,
    AiModelSlot Slot,
    AiModelTier Tier,
    string DisplayName,
    string Source,
    string SourceUrl,
    long DownloadBytes,
    long Parameters,
    string License,
    string Purpose,
    bool IsInstalled,
    string? InstalledPath,
    MachineFitVerdict Fit,
    bool CanDownload,
    string? DownloadNote);

/// <summary>A model found on disk, with the policy's verdict.</summary>
public sealed record InstalledModelInfo(
    string Name,
    string Path,
    AiModelSlot Slot,
    string? Architecture,
    long? Parameters,
    long DiskBytes,
    ModelSizeVerdict SizeVerdict,
    MachineFitVerdict Fit,
    bool IsUsable,
    string? RejectionReason,
    bool IsLinked,
    bool CanRemove,
    bool IsInUse);

/// <summary>Progress of a model download.</summary>
public sealed record ModelDownloadProgress(string Key, long Received, long Total, string? File)
{
    public double? Percent => Total > 0 ? Math.Clamp(100.0 * Received / Total, 0, 100) : null;
}

/// <summary>Everything the "AI models" setup control shows and does.</summary>
public interface IAiModelSetupPort
{
    AiModelTier CurrentTier { get; }
    MachineProfileInfo GetMachineProfile();
    IReadOnlyList<string> GetSearchFolders();
    IReadOnlyList<AiFeatureReadiness> GetFeatureReadiness();
    IReadOnlyList<RecommendedModelInfo> GetRecommendedModels();
    IReadOnlyList<InstalledModelInfo> GetInstalledModels();

    /// <summary>Downloads one recommended model (only on the user's click); refuses models over the tier's gate.</summary>
    Task<AiResult<string>> DownloadAsync(string key, IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Downloads every recommended model of the current tier that is not installed yet.</summary>
    Task<AiResult<string>> DownloadRecommendedAsync(IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Removes a downloaded model, or unlinks a linked folder (linked folders are never deleted).</summary>
    Task<AiResult<string>> RemoveAsync(string path, CancellationToken ct = default);

    /// <summary>Links an existing model folder (e.g. a CRNN OCR model) so Maswadda uses it without copying it.</summary>
    Task<AiResult<string>> LinkFolderAsync(string folder, CancellationToken ct = default);

    /// <summary>Switches the tier (persisted in settings).</summary>
    Task SetTierAsync(AiModelTier tier, CancellationToken ct = default);

    /// <summary>Every compute device Idrak exposes (CPU, each CUDA, Vulkan and HIP device), with memory and availability.</summary>
    IReadOnlyList<DetectedComputeDevice> GetDevices();

    /// <summary>The device setting of <paramref name="slot"/> ("global" when it follows the global choice), or the global one when null.</summary>
    string GetDeviceSetting(AiModelSlot? slot);

    /// <summary>Sets the global device ("auto", "cpu", a device id) or a slot's ("global" to follow the global choice).</summary>
    Task SetDeviceSettingAsync(AiModelSlot? slot, string setting, CancellationToken ct = default);

    /// <summary>Where <paramref name="slot"/>'s model runs now, with a fallback notice when the chosen device is unavailable.</summary>
    string DescribeDevice(AiModelSlot slot);

    /// <summary>Rescans the model folders.</summary>
    void Refresh();

    event Action? ModelsChanged;
}
