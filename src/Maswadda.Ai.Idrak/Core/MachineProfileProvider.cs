using Idrak.Abstraction;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>This machine's RAM, devices and CPU, as the readiness checks and the tier policy use them.</summary>
public interface IMachineProfileProvider
{
    /// <param name="includeDevices">List the GPUs too (starts their drivers once); readiness checks leave it off.</param>
    MachineProfileInfo GetProfile(bool includeDevices = false);
}

/// <summary>Reads RAM from the runtime and the devices from Idrak's listing (through <see cref="IdrakDeviceResolver"/>).</summary>
public sealed class MachineProfileProvider : IMachineProfileProvider
{
    private readonly IdrakDeviceResolver _devices;

    public MachineProfileProvider(IdrakDeviceResolver devices)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
    }

    public MachineProfileInfo GetProfile(bool includeDevices = false)
    {
        GCMemoryInfo info = GC.GetGCMemoryInfo();
        long total = info.TotalAvailableMemoryBytes;
        long available = Math.Max(0, total - info.MemoryLoadBytes);
        IReadOnlyList<DetectedComputeDevice> devices = includeDevices ? _devices.GetDetectedDevices() : [];
        DetectedComputeDevice? gpu = devices
            .Where(d => d.IsAvailable && DeviceSelector.IsGpu(d) && d.MemoryBytes is > 0)
            .OrderByDescending(d => d.MemoryBytes)
            .FirstOrDefault();
        return new MachineProfileInfo(
            Environment.ProcessorCount,
            total,
            available,
            gpu?.Name,
            gpu?.MemoryBytes,
            _devices.ChooseFor(AiModelSlot.Chat, 0).Describe(),
            ComputeResources.MaxCpuThreads,
            devices);
    }
}
