using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Arena;

/// <summary>
/// Decides which installed models a run may use: every model is listed, but one above the chosen tier or one the can-run
/// check says will not fit is disabled with the reason and the fix.
/// </summary>
/// <remarks>The size rule is <see cref="AiTierLimits"/>, the one the AI layer's tier policy and readiness checks use.</remarks>
public static class ArenaModelGate
{
    private static readonly AiModelTier[] Tiers = [AiModelTier.Tiny, AiModelTier.Standard, AiModelTier.Large];

    /// <summary>The smallest tier that allows <paramref name="model"/>.</summary>
    public static AiModelTier RequiredTier(ArenaModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.ParameterCount is { } parameters && parameters > 0)
        {
            // Speech models are encoders as far as the size rule goes (whisper-tiny/base Tiny, small/medium Standard).
            return Tiers.First(t => parameters <= (model.IsSpeechModel
                ? AiTierLimits.For(t).MaxEncoderParameters
                : AiTierLimits.For(t).MaxDecoderParameters));
        }

        if (model.WeightBytes > 0)
        {
            return Tiers.First(t => model.WeightBytes <= AiTierLimits.For(t).MaxDecoderDiskBytes);
        }

        // Unknown size: allowed at the default tier (the can-run check still runs when it loads).
        return AiModelTier.Tiny;
    }

    /// <summary>Whether <paramref name="model"/> may run at <paramref name="tier"/> on this machine, and if not, why.</summary>
    public static ArenaCandidate Evaluate(ArenaModelInfo model, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(model);
        AiModelTier required = RequiredTier(model);

        if (model.FitVerdict == ModelFitVerdict.TooBig)
        {
            string fix = string.IsNullOrWhiteSpace(model.FitSuggestion) ? "Use a smaller model or quantization." : model.FitSuggestion!;
            return new ArenaCandidate(model, false, $"Can't run on this machine: {Trim(model.FitReason)} {fix}", required);
        }

        if (required > tier)
        {
            string size = model.ParameterCount is { } p && p > 0
                ? $"{ModelFitRules.FormatCount(p)} parameters"
                : ModelFitRules.FormatBytes(model.WeightBytes);
            return new ArenaCandidate(
                model,
                false,
                $"Above the {tier} tier ({size}). Switch the tier to {required} above (or in Settings → AI & Models) to compare it; it needs about {ModelFitRules.FormatBytes(model.EstimatedBytes)}.",
                required);
        }

        return new ArenaCandidate(model, true, null, required);
    }

    /// <summary>All of <paramref name="models"/> evaluated at <paramref name="tier"/>, runnable ones first, then by size.</summary>
    public static IReadOnlyList<ArenaCandidate> EvaluateAll(IEnumerable<ArenaModelInfo> models, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(models);
        return
        [
            .. models
                .Select(m => Evaluate(m, tier))
                .OrderByDescending(c => c.IsEnabled)
                .ThenBy(c => c.Model.ParameterCount ?? (c.Model.WeightBytes > 0 ? c.Model.WeightBytes / 2 : long.MaxValue))
                .ThenBy(c => c.Model.Name, StringComparer.OrdinalIgnoreCase)
        ];
    }

    private static string Trim(string reason) => reason.TrimEnd().EndsWith('.') ? reason.Trim() : reason.Trim() + ".";
}
