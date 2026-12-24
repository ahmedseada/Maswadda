using System.Diagnostics;
using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Idrak.Diagnostics;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak live hardware telemetry provider reporting active compute backend, VRAM/RAM usage,
/// loaded model count, and live generation throughput (<c>tok/s</c>) (L1.14).
/// </summary>
public sealed class IdrakHardwareTelemetryService : IHardwareTelemetryPort, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly IdrakModelHost _modelHost;

    private double _lastTokensPerSecond;
    private bool _disposed;

    public IdrakHardwareTelemetryService(
        ISettingsService settingsService,
        IdrakDeviceResolver deviceResolver,
        IdrakModelHost modelHost)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _deviceResolver = deviceResolver ?? throw new ArgumentNullException(nameof(deviceResolver));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));

        _settingsService.SettingsChanged += OnSettingsChanged;
        _modelHost.LoadedModelsChanged += OnModelsChanged;
    }

    public event Action<HardwareTelemetrySnapshot>? SnapshotChanged;

    public HardwareTelemetrySnapshot GetSnapshot()
    {
        string backend = "CPU";
        string deviceName = $"{Environment.ProcessorCount}T Host";
        long? usedBytes = null;
        long? totalBytes = null;

        try
        {
            Device device = _deviceResolver.ResolveForWorkload(IdrakWorkloadKind.Text);
            backend = device.Type.ToString().ToUpperInvariant();
            DeviceInfo info = DeviceListing.Describe(device);
            deviceName = string.IsNullOrWhiteSpace(info.Name) ? device.ToString() : info.Name;
            totalBytes = info.MemoryBytes;

            if (device.IsGpu && device.Backend is IMemoryReport memoryReport)
            {
                long? free = memoryReport.ReportFreeMemory();
                if (free.HasValue && totalBytes.HasValue && totalBytes.Value >= free.Value)
                {
                    usedBytes = totalBytes.Value - free.Value;
                }
            }
        }
        catch
        {
            // Keep safe CPU telemetry on probe failure.
        }

        if (!usedBytes.HasValue)
        {
            try
            {
                usedBytes = Process.GetCurrentProcess().WorkingSet64;
            }
            catch
            {
                // Ignore restricted process queries.
            }
        }

        return new HardwareTelemetrySnapshot(
            backend,
            deviceName,
            usedBytes,
            totalBytes,
            Volatile.Read(ref _lastTokensPerSecond),
            _modelHost.LoadedCount,
            DateTimeOffset.UtcNow);
    }

    public void RecordGenerationMetrics(double tokensPerSecond, string? modelName = null)
    {
        double normalized = double.IsFinite(tokensPerSecond) && tokensPerSecond >= 0 ? tokensPerSecond : 0.0;
        Volatile.Write(ref _lastTokensPerSecond, normalized);
        EmitSnapshot();
    }

    private void OnSettingsChanged(AppSettings _) => EmitSnapshot();
    private void OnModelsChanged() => EmitSnapshot();

    private void EmitSnapshot()
    {
        if (!_disposed)
        {
            SnapshotChanged?.Invoke(GetSnapshot());
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _modelHost.LoadedModelsChanged -= OnModelsChanged;
    }
}
