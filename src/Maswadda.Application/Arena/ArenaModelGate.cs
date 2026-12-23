using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Arena;

/// <summary>
/// Decides which installed models a run may use: every model is listed, but one above the chosen tier or one the can-run
/// check says will not fit is disabled with the reason and the fix.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: (N model-arena) replace the tier limits below with E1's <c>ModelTierPolicy.SizeVerdict</c> /
/// <c>AiTierLimits.For(tier)</c> and the fit verdict with E1's <c>ModelTierPolicy.MachineFit</c> once merged.
/// </remarks>
public static class ArenaModelGate
{
    // Decoder limits per tier (parameters): E1's AiTierLimits (Tiny 1.1B, Standard 4.5B, Large unlimited).
    private const long TinyMaxDecoderParameters = 1_100_000_000;
    private const long StandardMaxDecoderParameters = 4_500_000_000;

    // Speech/encoder limits per tier (parameters): whisper-tiny/base are Tiny, whisper-small/medium Standard.
    private const long TinyMaxSpeechParameters = 350_000_000;
    private const long StandardMaxSpeechParameters = 1_200_000_000;

    // Disk limits when the parameter count is unknown.
    private const long TinyMaxDiskBytes = ModelFitRules.TinyMaxWeightBytes;
    private const long StandardMaxDiskBytes = 10L << 30;

    /// <summary>The smallest tier that allows <paramref name="model"/>.</summary>
    public static AiModelTier RequiredTier(ArenaModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.ParameterCount is { } parameters && parameters > 0)
        {
            (long tiny, long standard) = model.IsSpeechModel
                ? (TinyMaxSpeechParameters, StandardMaxSpeechParameters)
                : (TinyMaxDecoderParameters, StandardMaxDecoderParameters);
            return parameters <= tiny ? AiModelTier.Tiny : parameters <= standard ? AiModelTier.Standard : AiModelTier.Large;
        }

        if (model.WeightBytes > 0)
        {
            return model.WeightBytes <= TinyMaxDiskBytes ? AiModelTier.Tiny
                : model.WeightBytes <= StandardMaxDiskBytes ? AiModelTier.Standard
                : AiModelTier.Large;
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
