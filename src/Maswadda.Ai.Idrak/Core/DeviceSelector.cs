using Idrak.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>Where a model runs: the device's id ("cpu", "cuda:0", "vulkan:1"), its memory, and why when it is a fallback.</summary>
public sealed record DeviceChoice(string DeviceId, string Name, bool IsGpu, long? MemoryBytes, string? Notice)
{
    public static DeviceChoice Cpu(string? notice = null) => new("cpu", "CPU", false, null, notice);

    /// <summary>"CPU", "NVIDIA RTX 5050 (cuda:0)", with the fallback notice when there is one.</summary>
    public string Describe() => (IsGpu ? $"{Name} ({DeviceId})" : "CPU") + (Notice is null ? string.Empty : $" — {Notice}");
}

/// <summary>Every compute device Idrak exposes on this machine.</summary>
public interface IComputeDeviceSource
{
    IReadOnlyList<DetectedComputeDevice> List();
}

/// <summary>The devices from Idrak's listing (CPU, each CUDA, Vulkan and HIP device), read once and cached.</summary>
public sealed class IdrakComputeDeviceSource : IComputeDeviceSource
{
    private readonly Lazy<IReadOnlyList<DetectedComputeDevice>> _devices = new(Read, LazyThreadSafetyMode.ExecutionAndPublication);

    public IReadOnlyList<DetectedComputeDevice> List() => _devices.Value;

    private static IReadOnlyList<DetectedComputeDevice> Read()
    {
        var results = new List<DetectedComputeDevice>();
        try
        {
            foreach (DeviceInfo info in DeviceListing.All())
            {
                if (string.Equals(info.Kind, "deferred", StringComparison.OrdinalIgnoreCase))
                {
                    continue;                                                   // not a compute device
                }

                results.Add(new DetectedComputeDevice(
                    info.Device,
                    info.Kind,
                    info.Backend,
                    string.IsNullOrWhiteSpace(info.Name) ? info.Backend : info.Name,
                    info.MemoryBytes,
                    string.IsNullOrWhiteSpace(info.Error),
                    info.Error));
            }

            foreach (BackendInfo backend in DeviceListing.Backends.Where(b => b.Count == 0))
            {
                results.Add(new DetectedComputeDevice(backend.Kind, backend.Kind, backend.Display, backend.Display, null, false,
                    backend.UnavailableReason ?? "no compatible device found"));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            results.Clear();
        }

        if (!results.Any(d => d.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase)))
        {
            results.Insert(0, new DetectedComputeDevice("cpu", "cpu", "CPU", $"CPU ({Environment.ProcessorCount} logical cores)", null, true));
        }

        return results;
    }
}

/// <summary>
/// Chooses the device a model runs on from a device setting: "auto", "cpu", or a device id. Auto never assumes CUDA:
/// tiny models (the default tier) run on the CPU, which every machine has and which leaves the GPU free; larger models go
/// to the available GPU (any backend Idrak exposes) with the most memory that fits them, else the CPU. A chosen device
/// that is missing or unavailable falls back to the CPU with a notice saying why.
/// </summary>
public static class DeviceSelector
{
    public const string Auto = "auto";
    public const string CpuId = "cpu";

    /// <summary>Models whose runtime memory is at most this stay on the CPU under Auto at the Tiny tier.</summary>
    public const long TinyCpuBytes = 1_800L << 20;

    public static DeviceChoice Choose(string? setting, IReadOnlyList<DetectedComputeDevice> devices, long modelBytes, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(devices);
        string spec = string.IsNullOrWhiteSpace(setting) ? Auto : setting.Trim().ToLowerInvariant();
        if (spec == CpuId)
        {
            return DeviceChoice.Cpu();
        }

        if (spec == Auto)
        {
            return ChooseAuto(devices, modelBytes, tier);
        }

        DetectedComputeDevice? device = devices.FirstOrDefault(d => d.Id.Equals(spec, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d => d.IsAvailable && d.Kind.Equals(spec, StringComparison.OrdinalIgnoreCase) && IsGpu(d));
        if (device is null)
        {
            return DeviceChoice.Cpu($"{spec} is not on this machine; using the CPU");
        }

        if (!device.IsAvailable)
        {
            return DeviceChoice.Cpu($"{device.Name} ({device.Id}) is unavailable ({device.UnavailableReason ?? "no driver"}); using the CPU");
        }

        if (!IsGpu(device))
        {
            return DeviceChoice.Cpu();
        }

        string? tight = device.MemoryBytes is { } memory && modelBytes > memory
            ? $"the model needs about {AiGuidance.FormatBytes(modelBytes)} and {device.Id} has {AiGuidance.FormatBytes(memory)}: Idrak splits it between the GPU and the CPU"
            : null;
        return new DeviceChoice(device.Id, device.Name, true, device.MemoryBytes, tight);
    }

    private static DeviceChoice ChooseAuto(IReadOnlyList<DetectedComputeDevice> devices, long modelBytes, AiModelTier tier)
    {
        if (tier == AiModelTier.Tiny && modelBytes <= TinyCpuBytes)
        {
            return DeviceChoice.Cpu();
        }

        DetectedComputeDevice? best = devices
            .Where(d => d.IsAvailable && IsGpu(d) && d.MemoryBytes is { } m && m >= modelBytes * 1.15)
            .OrderByDescending(d => d.MemoryBytes)
            .ThenBy(d => BackendRank(d.Kind))
            .FirstOrDefault();
        return best is null ? DeviceChoice.Cpu() : new DeviceChoice(best.Id, best.Name, true, best.MemoryBytes, null);
    }

    /// <summary>Whether the device is a GPU (any kind but the CPU).</summary>
    public static bool IsGpu(DetectedComputeDevice device) =>
        !device.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase) && device.Id.Contains(':', StringComparison.Ordinal);

    // On ties prefer the native backends over Vulkan.
    private static int BackendRank(string kind) => kind.ToLowerInvariant() switch
    {
        "cuda" => 0,
        "hip" => 1,
        "metal" => 2,
        "vulkan" => 3,
        _ => 4
    };

    /// <summary>The device setting for <paramref name="slot"/>: its own choice, else the global one.</summary>
    public static string SettingFor(AppSettings settings, AiModelSlot slot)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (AiSettingLists.Map(settings.AiSlotDevices).TryGetValue(slot.ToString(), out string? own) && !string.IsNullOrWhiteSpace(own))
        {
            return own;
        }

        if (!string.IsNullOrWhiteSpace(settings.AiDevice) && !settings.AiDevice.Equals(Auto, StringComparison.OrdinalIgnoreCase))
        {
            return settings.AiDevice;
        }

        // Settings saved before device ids existed: an explicit backend choice still counts.
        IdrakComputeDevice legacy = slot switch
        {
            AiModelSlot.Chat or AiModelSlot.Coder => settings.TextModelDevice,
            AiModelSlot.Speech or AiModelSlot.SpeechSynthesis => settings.SpeechModelDevice,
            AiModelSlot.Embedding => settings.EmbeddingModelDevice,
            AiModelSlot.LineOcr => settings.VisionModelDevice,
            _ => IdrakComputeDevice.Auto
        };
        if (legacy == IdrakComputeDevice.Auto)
        {
            legacy = settings.PreferredIdrakDevice;
        }

        return legacy switch
        {
            IdrakComputeDevice.Cpu => CpuId,
            IdrakComputeDevice.Cuda => "cuda",
            IdrakComputeDevice.Vulkan => "vulkan",
            IdrakComputeDevice.Hip => "hip",
            _ => Auto
        };
    }
}
