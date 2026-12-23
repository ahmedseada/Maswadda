using System.Globalization;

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

/// <summary>An estimate of how a model will run here: needed vs available VRAM and RAM, and the layer split.</summary>
public sealed record ModelPlacement(
    ModelPlacementKind Kind,
    string DeviceName,
    long? VramBytes,
    long NeededVramBytes,
    long NeededRamBytes,
    long? FreeRamBytes,
    int? TotalLayers,
    int? GpuLayers,
    string Summary)
{
    /// <summary>False when the RAM part does not fit the free memory (when that is known).</summary>
    public bool Fits => FreeRamBytes is not long free || NeededRamBytes <= free;
}

/// <summary>
/// Estimates a model's placement on this machine from its weight size, layer count and the GPU's VRAM, mirroring Idrak's
/// auto placement (all on the device when it fits, else the first layers on the device and the rest on the CPU).
/// </summary>
/// <remarks>WAVE2-MERGE: agent E1's can-run report (adapter base) should own this estimate; keep one implementation.</remarks>
public static class ModelPlacementEstimator
{
    /// <summary>Runtime, tokenizer and working memory on the CPU side.</summary>
    public const long CpuOverheadBytes = 384L * 1024 * 1024;

    /// <summary>Attention cache and workspaces on the GPU at a 4K context.</summary>
    public const long GpuOverheadBytes = 640L * 1024 * 1024;

    /// <summary>Share of VRAM the model may take (the desktop and other apps keep the rest).</summary>
    public const double UsableVramShare = 0.9;

    /// <summary>
    /// <paramref name="weightBytes"/> as stored; <paramref name="quantized"/> for GGUF/Q4-style weights (kept packed on the
    /// CPU) versus bf16 safetensors (expanded to about twice their size on the CPU, as measured for the Checker).
    /// </summary>
    public static ModelPlacement Estimate(long weightBytes, int? layers, string? gpuName, long? vramBytes, long? freeRamBytes, bool quantized)
    {
        double cpuFactor = quantized ? 1.2 : 2.0;
        long cpuNeeded = (long)(weightBytes * cpuFactor) + CpuOverheadBytes;
        string free = freeRamBytes is long f ? Format(f) + " free" : "free RAM unknown";
        if (string.IsNullOrWhiteSpace(gpuName) || vramBytes is not > 0)
        {
            return new ModelPlacement(ModelPlacementKind.Cpu, "CPU", null, 0, cpuNeeded, freeRamBytes, layers, 0,
                $"CPU only: needs ~{Format(cpuNeeded)} of RAM ({free}).");
        }

        long vram = vramBytes.Value;
        long usable = (long)(vram * UsableVramShare);
        long gpuNeeded = (long)(weightBytes * 1.15) + GpuOverheadBytes;
        if (gpuNeeded <= usable)
        {
            return new ModelPlacement(ModelPlacementKind.Gpu, gpuName!, vram, gpuNeeded, CpuOverheadBytes, freeRamBytes, layers, layers,
                $"All on the GPU ({gpuName}): needs ~{Format(gpuNeeded)} of {Format(vram)} VRAM; ~{Format(CpuOverheadBytes)} of RAM ({free}).");
        }

        double fraction = Math.Clamp((usable - GpuOverheadBytes) / (weightBytes * 1.15), 0, 1);
        if (fraction < 0.05)
        {
            return new ModelPlacement(ModelPlacementKind.Cpu, "CPU", vram, 0, cpuNeeded, freeRamBytes, layers, 0,
                $"CPU only (the GPU's {Format(vram)} VRAM is too small to help): needs ~{Format(cpuNeeded)} of RAM ({free}).");
        }

        int? gpuLayers = layers is int total ? (int)Math.Floor(total * fraction) : null;
        long ramNeeded = (long)(weightBytes * (1 - fraction) * cpuFactor) + CpuOverheadBytes;
        string split = layers is int all && gpuLayers is int onGpu
            ? $"about {onGpu} of {all} layers on the GPU"
            : $"about {fraction.ToString("P0", CultureInfo.InvariantCulture)} of the weights on the GPU";
        return new ModelPlacement(ModelPlacementKind.GpuCpuSplit, gpuName!, vram, usable, ramNeeded, freeRamBytes, layers, gpuLayers,
            $"GPU+CPU split: {split} ({gpuName}, ~{Format(usable)} of {Format(vram)} VRAM), the rest on the CPU (~{Format(ramNeeded)} of RAM, {free}). Slower than all-GPU.");
    }

    /// <summary>Parameters in billions from a model name such as "Qwen2.5-Coder-7B-Instruct" (7), "Qwen3-0.6B" (0.6) or "gemma-3-270m" (0.27).</summary>
    public static double? ParameterBillionsFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
            name, @"(?<![A-Za-z0-9.])(?<n>\d+(?:\.\d+)?)\s*(?<unit>[bBmM])(?![A-Za-z])");
        if (!match.Success || !double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return null;
        }

        return match.Groups["unit"].Value is "m" or "M" ? value / 1000.0 : value;
    }

    /// <summary>The tier of a model of <paramref name="billions"/> parameters: Tiny ≤ 1.2B, Standard ≤ 4.5B, Large above.</summary>
    public static AiModelTier TierForParameters(double billions) =>
        billions <= 1.2 ? AiModelTier.Tiny : billions <= 4.5 ? AiModelTier.Standard : AiModelTier.Large;

    public static string Format(long bytes) => AiModelReadiness.FormatBytes(bytes);
}
