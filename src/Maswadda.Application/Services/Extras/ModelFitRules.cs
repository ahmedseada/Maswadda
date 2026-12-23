using System.Globalization;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Extras;

/// <summary>What a model's headers say about its size (S-F1); read without loading any weights.</summary>
/// <param name="WeightBytes">Weight bytes as stored.</param>
/// <param name="ParameterCount">Weights, when known.</param>
/// <param name="Layers">Decoder layers (null for non-decoder models).</param>
/// <param name="KeyValueHeads">Key/value heads per layer.</param>
/// <param name="HeadDimension">Size of one attention head.</param>
/// <param name="MaxContext">The longest context the model supports, when known.</param>
public sealed record ModelSizeFacts(
    long WeightBytes,
    long? ParameterCount,
    int? Layers,
    int? KeyValueHeads,
    int? HeadDimension,
    int? MaxContext);

/// <summary>The memory a device offers (S-F1).</summary>
/// <param name="Name">The device's display name.</param>
/// <param name="TotalBytes">Its memory (physical RAM for the CPU, VRAM for a GPU).</param>
/// <param name="IsGpu">Whether it is a GPU (the cache is half-precision there).</param>
public sealed record DeviceMemoryBudget(string Name, long TotalBytes, bool IsGpu);

/// <summary>
/// The tiny-model rule as arithmetic (S-F1): weights + attention cache + runtime overhead against a share of the
/// device's memory. Pure, so the verdict is the same in the Settings page, the download dialog and tests.
/// </summary>
public static class ModelFitRules
{
    /// <summary>The tiny-model rule: about 1.1B parameters (owned by <see cref="AiTierLimits"/>, the tier policy's numbers).</summary>
    public const long TinyMaxParameters = AiTierLimits.TinyMaxDecoderParameters;

    /// <summary>The tiny-model rule on disk (about a 1.1B model in bfloat16), from <see cref="AiTierLimits"/>.</summary>
    public const long TinyMaxWeightBytes = AiTierLimits.TinyMaxDecoderDiskBytes;

    /// <summary>The share of device memory AI work may take while Maswadda and the OS keep running.</summary>
    public const double UsableShare = 0.6;

    /// <summary>Runtime overhead over weights and cache (activations, workspaces, tokenizer).</summary>
    public const double OverheadShare = 0.15;

    /// <summary>The attention cache's bytes: keys and values for every layer at <paramref name="contextTokens"/>.</summary>
    public static long KeyValueCacheBytes(ModelSizeFacts facts, int contextTokens, int bytesPerValue)
    {
        if (facts.Layers is not { } layers || facts.KeyValueHeads is not { } heads || facts.HeadDimension is not { } dim
            || layers <= 0 || heads <= 0 || dim <= 0 || contextTokens <= 0)
        {
            return 0;
        }

        return 2L * layers * heads * dim * contextTokens * bytesPerValue;
    }

    /// <summary>Judges one model; <paramref name="name"/>, <paramref name="path"/> and <paramref name="role"/> are carried into the result.</summary>
    public static ModelFitAssessment Judge(
        string name,
        string path,
        string role,
        ModelSizeFacts facts,
        DeviceMemoryBudget device,
        int contextTokens,
        AiModelTier tier = AiModelTier.Tiny)
    {
        ArgumentNullException.ThrowIfNull(facts);
        TierLimits limits = AiTierLimits.For(tier);
        ArgumentNullException.ThrowIfNull(device);

        int context = facts.MaxContext is { } max && max > 0 ? Math.Min(contextTokens, max) : contextTokens;
        int cacheBytesPerValue = device.IsGpu ? 2 : 4;
        long cache = KeyValueCacheBytes(facts, context, cacheBytesPerValue);
        long estimated = (long)((facts.WeightBytes + cache) * (1 + OverheadShare));
        long budget = (long)(device.TotalBytes * UsableShare);

        if (facts.WeightBytes <= 0)
        {
            return new ModelFitAssessment(name, path, role, facts.ParameterCount, 0, 0, 0, budget, context, device.Name,
                ModelFitVerdict.Unknown, "Its weight files could not be found or read.");
        }

        bool tinyBySize = facts.ParameterCount is { } parameters
            ? parameters <= limits.MaxDecoderParameters
            : facts.WeightBytes <= limits.MaxDecoderDiskBytes;
        bool fits = budget <= 0 || estimated <= budget;

        string sizeText = facts.ParameterCount is { } p ? $"{FormatCount(p)} parameters, " : string.Empty;
        string need = $"{sizeText}needs about {FormatBytes(estimated)} at {context.ToString("N0", CultureInfo.InvariantCulture)} tokens";
        string offer = budget > 0 ? $"; {device.Name} offers {FormatBytes(budget)}" : string.Empty;

        if (!fits)
        {
            return new ModelFitAssessment(name, path, role, facts.ParameterCount, facts.WeightBytes, cache, estimated, budget,
                context, device.Name, ModelFitVerdict.TooBig, $"Too big: {need}{offer}.",
                SuggestFit(facts, device, context, budget));
        }

        if (!tinyBySize)
        {
            return new ModelFitAssessment(name, path, role, facts.ParameterCount, facts.WeightBytes, cache, estimated, budget,
                context, device.Name, ModelFitVerdict.TooLargeForTinyRule,
                $"Fits ({need}{offer}) but is above the {AiGuidance.TierLabel(tier)} tier's limit ({AiGuidance.TierLimitText(tier)}), so AI features will not use it.",
                tier == AiModelTier.Tiny
                    ? "Pick a model of about 1B parameters or fewer (for example Qwen3-0.6B or Qwen2.5-Coder-0.5B), or switch tier in " + AiGuidance.SettingsPath + "."
                    : "Pick a smaller model, or switch to a higher tier in " + AiGuidance.SettingsPath + ".");
        }

        return new ModelFitAssessment(name, path, role, facts.ParameterCount, facts.WeightBytes, cache, estimated, budget,
            context, device.Name, ModelFitVerdict.Tiny, $"Tiny: {need}{offer}.");
    }

    /// <summary>A way to make a too-big model fit, or null when none of the simple ones is enough.</summary>
    public static string? SuggestFit(ModelSizeFacts facts, DeviceMemoryBudget device, int contextTokens, long budget)
    {
        long weightsWithOverhead = (long)(facts.WeightBytes * (1 + OverheadShare));
        if (weightsWithOverhead > budget)
        {
            return "The weights alone exceed this device's memory: use a smaller model or a 4-bit (Q4) quantization.";
        }

        long int8Cache = KeyValueCacheBytes(facts, contextTokens, 1);
        if ((long)((facts.WeightBytes + int8Cache) * (1 + OverheadShare)) <= budget)
        {
            return "An int8 attention cache would cut the cache to a quarter and make it fit.";
        }

        for (int context = contextTokens / 2; context >= 512; context /= 2)
        {
            long cache = KeyValueCacheBytes(facts, context, device.IsGpu ? 2 : 4);
            if ((long)((facts.WeightBytes + cache) * (1 + OverheadShare)) <= budget)
            {
                return $"Lower the context to {context.ToString("N0", CultureInfo.InvariantCulture)} tokens.";
            }
        }

        return null;
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.0} GB"),
        >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, bytes) / 1024.0:0} KB"),
    };

    public static string FormatCount(long count) => count switch
    {
        >= 1_000_000_000 => string.Create(CultureInfo.InvariantCulture, $"{count / 1e9:0.#}B"),
        >= 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"{count / 1e6:0}M"),
        _ => count.ToString("N0", CultureInfo.InvariantCulture),
    };
}
