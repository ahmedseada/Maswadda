using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Maswadda's model size policy. Tiny is the default and the baseline every feature runs at on any device (about 1.1B
/// parameters or less, CPU only); Standard (about 1.5B-4B) and Large (7B+, GPU recommended) are opt-in. At Tiny the
/// smallest eligible model is chosen; at higher tiers the largest that fits this machine. A vision-language model is never
/// used for a text role at any tier.
/// </summary>
public static class ModelTierPolicy
{
    /// <summary>Chat models below this are test or toy checkpoints and are not picked.</summary>
    public const long MinChatParameters = 30_000_000;

    /// <summary>The Tiny tier's decoder limit (<see cref="AiTierLimits"/> owns the numbers).</summary>
    public const long TinyMaxDecoderParameters = AiTierLimits.TinyMaxDecoderParameters;

    private static TierLimits Tiny => AiTierLimits.Tiny;

    /// <summary>The limits of <paramref name="tier"/>.</summary>
    public static TierLimits Limits(AiModelTier tier) => AiTierLimits.For(tier);

    /// <summary>Whether <paramref name="model"/> is within <paramref name="tier"/>'s limits (unknown sizes count as within).</summary>
    public static bool IsWithinTier(DiscoveredIdrakModel model, AiModelTier tier) => SizeVerdict(model, tier) != ModelSizeVerdict.TooBig;

    /// <summary>Tiny when within the Tiny limits, Ok when within <paramref name="tier"/>'s, TooBig otherwise.</summary>
    public static ModelSizeVerdict SizeVerdict(DiscoveredIdrakModel model, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (Fits(model, Tiny) is { } tiny && tiny)
        {
            return ModelSizeVerdict.Tiny;
        }

        bool? withinTier = Fits(model, Limits(tier));
        return withinTier switch
        {
            null => ModelSizeVerdict.Unknown,
            true => ModelSizeVerdict.Ok,
            false => ModelSizeVerdict.TooBig
        };
    }

    // True/false when the model's size is known against the limits; null when nothing is known about it.
    private static bool? Fits(DiscoveredIdrakModel model, TierLimits limits)
    {
        switch (model.Role)
        {
            case IdrakModelRole.Chat or IdrakModelRole.Coding:
                return model.Parameters is { } p ? p <= limits.MaxDecoderParameters : model.DiskBytes > 0 ? model.DiskBytes <= limits.MaxDecoderDiskBytes : null;
            case IdrakModelRole.Embedding:
                return model.Parameters is { } e ? e <= limits.MaxEncoderParameters : null;
            case IdrakModelRole.SpeechWhisper:
                return model.AudioWidth is { } w ? w <= limits.MaxWhisperWidth : model.Parameters is { } wp ? wp <= limits.MaxEncoderParameters : null;
            default:
                return model.DiskBytes > 0 ? model.DiskBytes <= limits.MaxOtherBytes : null;
        }
    }

    /// <summary>
    /// The model to use among <paramref name="candidates"/> (all of one role, structurally usable): at Tiny the smallest;
    /// at Standard and Large the largest Idrak can load here (<paramref name="fit"/>, Idrak's plan; the smallest when none
    /// can). Ties prefer safetensors (faster than GGUF) then the name.
    /// </summary>
    public static DiscoveredIdrakModel? Pick(
        IEnumerable<DiscoveredIdrakModel> candidates,
        AiModelTier tier,
        Func<DiscoveredIdrakModel, MachineFitVerdict>? fit = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        List<DiscoveredIdrakModel> eligible = [.. candidates.Where(m => m.IsUsable && IsWithinTier(m, tier) && !IsToyChatModel(m))];
        if (eligible.Count == 0)
        {
            return null;
        }

        IOrderedEnumerable<DiscoveredIdrakModel> bySize = eligible
            .OrderBy(SizeKey)
            .ThenBy(m => m.IsGguf)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase);

        if (tier == AiModelTier.Tiny)
        {
            return bySize.First();
        }

        DiscoveredIdrakModel? largestThatFits = eligible
            .Where(m => fit is null || fit(m) != MachineFitVerdict.DoesNotFit)
            .OrderByDescending(SizeKey)
            .ThenBy(m => m.IsGguf)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return largestThatFits ?? bySize.First();
    }

    /// <summary>A decoder too small to be a real chat model (random-weight test checkpoints).</summary>
    public static bool IsToyChatModel(DiscoveredIdrakModel model) =>
        model.Role is IdrakModelRole.Chat or IdrakModelRole.Coding && model.Parameters is { } p && p < MinChatParameters;

    private static long SizeKey(DiscoveredIdrakModel m) => m.Parameters ?? (m.DiskBytes > 0 ? m.DiskBytes / 2 : long.MaxValue);

    /// <summary>The roles a slot is served by.</summary>
    public static IdrakModelRole? RoleFor(AiModelSlot slot) => slot switch
    {
        AiModelSlot.Chat => IdrakModelRole.Chat,
        AiModelSlot.Coder => IdrakModelRole.Coding,
        AiModelSlot.Embedding => IdrakModelRole.Embedding,
        AiModelSlot.Speech => IdrakModelRole.SpeechWhisper,
        AiModelSlot.LineOcr => IdrakModelRole.LineOcrCrnn,
        AiModelSlot.SpeechSynthesis => IdrakModelRole.SpeechVits,
        AiModelSlot.Denoise => IdrakModelRole.Denoiser,
        _ => null
    };

    /// <summary>The slot a role serves (None for roles no feature uses).</summary>
    public static AiModelSlot SlotFor(IdrakModelRole role) => role switch
    {
        IdrakModelRole.Chat => AiModelSlot.Chat,
        IdrakModelRole.Coding => AiModelSlot.Coder,
        IdrakModelRole.Embedding => AiModelSlot.Embedding,
        IdrakModelRole.SpeechWhisper => AiModelSlot.Speech,
        IdrakModelRole.LineOcrCrnn => AiModelSlot.LineOcr,
        IdrakModelRole.SpeechVits => AiModelSlot.SpeechSynthesis,
        IdrakModelRole.Denoiser => AiModelSlot.Denoise,
        _ => AiModelSlot.None
    };
}
