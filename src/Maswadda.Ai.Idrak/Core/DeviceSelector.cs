using Idrak.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>Where a model runs: the device's id ("cpu", "cuda:0", "vulkan:1"), its memory, and why when it is a fallback.</summary>
public sealed record DeviceChoice(string DeviceId, string Name, bool IsGpu, long? MemoryBytes, string? Notice)
{
    public static DeviceChoice Cpu(string? notice = null) => new("cpu", "CPU", false, null, notice);

    /// <summary>Auto: Idrak chooses the device (<see cref="global::Idrak.Abstraction.Device.Default"/>); Maswadda never ranks devices itself.</summary>
    public static DeviceChoice IdrakDefault() => new(DeviceSelector.Auto, "Idrak's default device", false, null, null);

    /// <summary>True when the device is left to Idrak.</summary>
    public bool IsIdrakDefault => string.Equals(DeviceId, DeviceSelector.Auto, StringComparison.OrdinalIgnoreCase);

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
/// Maps a device setting ("auto", "cpu", or a device id) to a device. Auto is Idrak's decision, not Maswadda's: it
/// returns <see cref="DeviceChoice.IdrakDefault"/>, which resolves to <see cref="global::Idrak.Abstraction.Device.Default"/>.
/// An explicitly chosen device is passed through; one that is missing or unavailable falls back to the CPU with a notice.
/// </summary>
public static class DeviceSelector
{
    public const string Auto = "auto";
    public const string CpuId = "cpu";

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
            return DeviceChoice.IdrakDefault();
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

        return new DeviceChoice(device.Id, device.Name, true, device.MemoryBytes, SplitNotice(modelBytes, device.Id, device.MemoryBytes));
    }

    /// <summary>The notice that Idrak will split a model too big for the device between the GPU and the CPU, or null.</summary>
    public static string? SplitNotice(long modelBytes, string deviceId, long? deviceMemory) =>
        deviceMemory is { } memory && modelBytes > memory
            ? $"the model needs about {AiGuidance.FormatBytes(modelBytes)} and {deviceId} has {AiGuidance.FormatBytes(memory)}: Idrak splits it between the GPU and the CPU"
            : null;

    /// <summary>Whether the device is a GPU (any kind but the CPU).</summary>
    public static bool IsGpu(DetectedComputeDevice device) =>
        !device.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase) && device.Id.Contains(':', StringComparison.Ordinal);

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
