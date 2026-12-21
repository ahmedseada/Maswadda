using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Idrak.Diagnostics;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Resolves Maswadda's <see cref="IdrakComputeDevice"/> preference to an Idrak <see cref="Device"/>,
/// falling back safely to <see cref="Device.Cpu"/> whenever a GPU driver or backend is unavailable.
/// </summary>
public sealed class IdrakDeviceResolver
{
    private readonly ISettingsService _settingsService;
    private readonly ILogger<IdrakDeviceResolver> _logger;

    public IdrakDeviceResolver(ISettingsService settingsService, ILogger<IdrakDeviceResolver> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Resolves the currently configured compute device.</summary>
    public Device ResolveCurrent() => Resolve(_settingsService.Current.PreferredIdrakDevice);

    /// <summary>Resolves <paramref name="preferred"/> to a live <see cref="Device"/> with safe CPU fallback.</summary>
    public Device Resolve(IdrakComputeDevice preferred)
    {
        try
        {
            // Trigger LibraryDefaults discovery for Idrak.Gpu before inspecting providers.
            _ = DeviceListing.Backends;

            return preferred switch
            {
                IdrakComputeDevice.Cpu => Device.Cpu,
                IdrakComputeDevice.Cuda => TryProbe("cuda", Device.Cpu),
                IdrakComputeDevice.Vulkan => TryProbe("vulkan", Device.Cpu),
                IdrakComputeDevice.Hip => TryProbe("hip", Device.Cpu),
                _ => TryProbeDefault()
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Idrak device probe failed for {PreferredDevice}; falling back to CPU.", preferred);
            return Device.Cpu;
        }
    }

    /// <summary>Returns a human-readable summary of the resolved device for diagnostics and UI banners.</summary>
    public string DescribeCurrent()
    {
        Device device = ResolveCurrent();
        try
        {
            return $"{device} ({device.Name})";
        }
        catch
        {
            return device.ToString();
        }
    }

    private Device TryProbeDefault()
    {
        Device candidate = Device.Default;
        if (candidate.Type == DeviceType.Cpu)
        {
            return Device.Cpu;
        }

        try
        {
            // Accessing Backend initializes the GPU driver/context; catch driver faults cleanly.
            _ = candidate.Backend.Name;
            return candidate;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Default GPU device {Device} failed to initialize; falling back to CPU.", candidate);
            return Device.Cpu;
        }
    }

    private Device TryProbe(string kind, Device fallback)
    {
        try
        {
            IDeviceProvider? provider = DeviceProviders.Find(kind);
            if (provider is null || provider.Count <= 0)
            {
                _logger.LogInformation(
                    "Requested Idrak backend '{Kind}' is unavailable ({Reason}); falling back to {Fallback}.",
                    kind,
                    provider?.UnavailableReason ?? "no devices found",
                    fallback);
                return fallback;
            }

            Device device = Device.Get(kind, 0);
            _ = device.Backend.Name;
            return device;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize '{Kind}' device; falling back to {Fallback}.", kind, fallback);
            return fallback;
        }
    }
}
