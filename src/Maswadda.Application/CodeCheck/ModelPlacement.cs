namespace Maswadda.Application.CodeCheck;

/// <summary>Where a model's weights run.</summary>
public enum ModelPlacementKind
{
    /// <summary>Everything on the CPU, weights in system memory.</summary>
    Cpu = 0,

    /// <summary>Everything on the GPU, weights in VRAM.</summary>
    Gpu = 1,

    /// <summary>The first layers on the GPU as far as VRAM allows, the rest on the CPU (Idrak's split / auto placement).</summary>
    GpuCpuSplit = 2
}

/// <summary>
/// How Idrak will run a model here, as its load plan says (the weights' format, the memory it counted and what the device
/// reported free, and its layer split when the layers do not all fit the device). Maswadda never estimates it itself.
/// </summary>
public sealed record ModelPlacement(
    ModelPlacementKind Kind,
    string DeviceName,
    long NeededBytes,
    long? AvailableBytes,
    int? TotalLayers,
    int? DeviceLayers,
    string Summary)
{
    /// <summary>The placement for Idrak's plan on <paramref name="deviceName"/>: <paramref name="layers"/> is its layer split, if it made one.</summary>
    public static ModelPlacement From(string deviceName, long neededBytes, long? availableBytes, (int Layers, int DeviceLayers, bool Split)? layers, string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);
        ModelPlacementKind kind = deviceName.Equals("CPU", StringComparison.OrdinalIgnoreCase) ? ModelPlacementKind.Cpu
            : layers is { Split: true } ? ModelPlacementKind.GpuCpuSplit
            : ModelPlacementKind.Gpu;
        return new ModelPlacement(kind, deviceName, neededBytes, availableBytes, layers?.Layers, layers?.DeviceLayers, summary);
    }
}
