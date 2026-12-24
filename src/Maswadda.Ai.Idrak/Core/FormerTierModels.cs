using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Runs once for settings saved when Maswadda had model size tiers: someone on the Standard or Large tier used the largest
/// model that tier allowed. That model is stored as their choice, so they keep it, and the tier is cleared. Never used after.
/// </summary>
public static class FormerTierModels
{
    public static async Task KeepAsync(ISettingsService settings, IdrakModelLocator locator, IdrakFeatureReadinessService readiness, CancellationToken ct = default)
    {
        AiModelTier tier = settings.Current.ModelTier;
        if (tier == AiModelTier.Tiny)
        {
            return;
        }

        Dictionary<string, string> used = [];
        foreach (AiModelSlot slot in new[] { AiModelSlot.Chat, AiModelSlot.Coder, AiModelSlot.Embedding, AiModelSlot.Speech })
        {
            if (locator.Resolve(slot).Candidates
                    .Where(m => (tier == AiModelTier.Large || WasStandard(m)) && readiness.PlanFor(m).Verdict != MachineFitVerdict.DoesNotFit)
                    .OrderByDescending(m => m.Parameters ?? m.DiskBytes / 2).ThenBy(m => m.IsGguf).FirstOrDefault() is { } model)
            {
                used[slot.ToString()] = model.Path;
            }
        }

        AppSettings now = settings.Current;
        foreach ((string slot, string path) in used)
        {
            now = ModelSlotBindings.TryGetPath(now, slot) is null ? ModelSlotBindings.With(now, slot, path) : now;
        }

        await settings.SaveAsync(now with { ModelTier = AiModelTier.Tiny }, ct).ConfigureAwait(false);
    }

    // The limits the Standard tier had.
    private static bool WasStandard(DiscoveredIdrakModel m) => m.Role switch
    {
        IdrakModelRole.Embedding => m.Parameters is null or <= 1_200_000_000,
        IdrakModelRole.SpeechWhisper => m.AudioWidth is null or <= 768,
        _ => m.Parameters is null or <= 4_500_000_000
    };
}
