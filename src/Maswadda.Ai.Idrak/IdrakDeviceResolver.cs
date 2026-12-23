using System.Collections.Concurrent;
using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Turns the device settings (<see cref="AppSettings.AiDevice"/>, per-slot <see cref="AppSettings.AiSlotDevices"/>) into
/// Idrak devices (L1.13). Every device Idrak exposes can be chosen (the CPU, each CUDA, Vulkan or HIP device), each model
/// slot on its own device; Auto never assumes CUDA (<see cref="DeviceSelector"/>). A device that is missing or fails to
/// start falls back to the CPU with a notice. Also applies the AI CPU-thread cap (<see cref="AppSettings.AiMaxCpuThreads"/>;
/// automatic: every logical core but one) to <see cref="ComputeResources.MaxCpuThreads"/>.
/// </summary>
public sealed class IdrakDeviceResolver : IComputeDeviceCatalogPort, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IComputeDeviceSource _devices;
    private readonly ILogger<IdrakDeviceResolver> _logger;
    private readonly ConcurrentDictionary<string, string> _startFailures = new(StringComparer.OrdinalIgnoreCase);

    private readonly IEcoModePort? _ecoMode;

    public IdrakDeviceResolver(
        ISettingsService settingsService,
        ILogger<IdrakDeviceResolver> logger,
        IComputeDeviceSource? devices = null,
        IEcoModePort? ecoMode = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _devices = devices ?? new IdrakComputeDeviceSource();
        _ecoMode = ecoMode;
        ApplyThreadCap(_settingsService.Current);
        _settingsService.SettingsChanged += ApplyThreadCap;
        if (_ecoMode is not null)
        {
            _ecoMode.StatusChanged += OnEcoChanged;
        }
    }

    private void OnEcoChanged(EcoModeStatus status) => ApplyThreadCap(_settingsService.Current);

    /// <summary>The CPU threads AI uses for <paramref name="settings"/>: the setting, or every logical core but one.</summary>
    public static int ThreadsFor(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int cores = Environment.ProcessorCount;
        return settings.AiMaxCpuThreads > 0 ? Math.Min(settings.AiMaxCpuThreads, cores) : Math.Max(1, cores - 1);
    }

    /// <inheritdoc />
    public IReadOnlyList<DetectedComputeDevice> GetDetectedDevices() => _devices.List();

    /// <summary>The device <paramref name="slot"/>'s model (of about <paramref name="modelBytes"/> when loaded) runs on.</summary>
    public DeviceChoice ChooseFor(AiModelSlot slot, long modelBytes)
    {
        AppSettings settings = _settingsService.Current;
        string setting = DeviceSelector.SettingFor(settings, slot);

        if (setting.Equals(DeviceSelector.CpuId, StringComparison.OrdinalIgnoreCase))
        {
            return DeviceChoice.Cpu();
        }

        // Auto is Idrak's choice (Device.Default: its best GPU, else the CPU); only an explicit device is Maswadda's to pass on.
        DeviceChoice choice = setting.Equals(DeviceSelector.Auto, StringComparison.OrdinalIgnoreCase)
            ? FromIdrakDefault(modelBytes)
            : DeviceSelector.Choose(setting, _devices.List(), modelBytes, settings.ModelTier);
        return choice.IsGpu && _startFailures.TryGetValue(choice.DeviceId, out string? failure)
            ? DeviceChoice.Cpu($"{choice.Name} ({choice.DeviceId}) failed to start ({failure}); using the CPU")
            : choice;
    }

    // Idrak's own default device, described for the readiness text; the CPU if Idrak cannot list devices.
    private DeviceChoice FromIdrakDefault(long modelBytes)
    {
        Device device;
        try
        {
            device = Device.Default;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Idrak could not choose a default device; using the CPU.");
            return DeviceChoice.Cpu("Idrak could not list the devices; using the CPU");
        }

        if (device.Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceChoice.Cpu();
        }

        string id = device.ToString();
        long? memory = _devices.List().FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.MemoryBytes;
        return new DeviceChoice(id, device.Name, true, memory, DeviceSelector.SplitNotice(modelBytes, id, memory));
    }

    /// <summary>The Idrak device of <paramref name="choice"/>; the CPU (and a remembered notice) when it fails to start.</summary>
    public Device ToDevice(DeviceChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (choice.IsIdrakDefault)
        {
            return Device.Default;
        }

        if (!choice.IsGpu)
        {
            return Device.Cpu;
        }

        try
        {
            string[] parts = choice.DeviceId.Split(':');
            int ordinal = parts.Length > 1 && int.TryParse(parts[1], out int o) ? o : 0;
            IDeviceProvider? provider = DeviceProviders.Find(parts[0]);
            if (provider is null || provider.Count <= ordinal)
            {
                throw new InvalidOperationException(provider?.UnavailableReason ?? "no such device");
            }

            Device device = Device.Get(parts[0], ordinal);
            _ = device.Backend.Name;                                            // starts the driver: faults surface here
            return device;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _startFailures[choice.DeviceId] = ex.Message;
            _logger.LogWarning(ex, "Device {Device} failed to start; using the CPU.", choice.DeviceId);
            return Device.Cpu;
        }
    }

    /// <summary>Records that loading on <paramref name="deviceId"/> failed, so later choices fall back to the CPU and say why.</summary>
    public void ReportFailure(string deviceId, string reason) => _startFailures[deviceId] = reason;

    /// <summary>The device of a workload (for code that has no model size yet).</summary>
    public Device ResolveForWorkload(IdrakWorkloadKind workload) => ToDevice(ChooseFor(SlotOf(workload), 0));

    /// <summary>The device of the global choice.</summary>
    public Device ResolveCurrent() => ResolveForWorkload(IdrakWorkloadKind.General);

    /// <summary>A legacy backend choice as a device (CPU when unavailable).</summary>
    public Device Resolve(IdrakComputeDevice preferred) => preferred switch
    {
        IdrakComputeDevice.Cuda => ToDevice(DeviceSelector.Choose("cuda", _devices.List(), 0, AiModelTier.Large)),
        IdrakComputeDevice.Vulkan => ToDevice(DeviceSelector.Choose("vulkan", _devices.List(), 0, AiModelTier.Large)),
        IdrakComputeDevice.Hip => ToDevice(DeviceSelector.Choose("hip", _devices.List(), 0, AiModelTier.Large)),
        _ => Device.Cpu
    };

    /// <inheritdoc />
    public string DescribeWorkloadDevice(IdrakWorkloadKind workload) => ChooseFor(SlotOf(workload), 0).Describe();

    /// <summary>The slot a workload's models fill.</summary>
    public static AiModelSlot SlotOf(IdrakWorkloadKind workload) => workload switch
    {
        IdrakWorkloadKind.Speech => AiModelSlot.Speech,
        IdrakWorkloadKind.Embedding => AiModelSlot.Embedding,
        IdrakWorkloadKind.Vision => AiModelSlot.LineOcr,
        _ => AiModelSlot.Chat
    };

    private void ApplyThreadCap(AppSettings settings)
    {
        try
        {
            int threads = ThreadsFor(settings);
            if (_ecoMode?.Current is { Enabled: true, CpuThreads: > 0 } eco)
            {
                threads = Math.Min(threads, eco.CpuThreads);              // eco mode's cap wins while it is on
            }

            ComputeResources.MaxCpuThreads = threads;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _logger.LogWarning(ex, "Could not apply the AI CPU thread cap.");
        }
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= ApplyThreadCap;
        if (_ecoMode is not null)
        {
            _ecoMode.StatusChanged -= OnEcoChanged;
        }
    }
}
