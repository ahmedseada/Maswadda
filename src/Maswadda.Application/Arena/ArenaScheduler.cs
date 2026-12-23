using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Arena;

/// <summary>A model to schedule and the memory it needs once loaded (0 when unknown).</summary>
public sealed record ArenaScheduleItem(string ModelId, long EstimatedBytes);

/// <summary>
/// The order models run in: each wave's models are loaded together and run side by side; waves run one after another,
/// with the previous wave's models released first.
/// </summary>
public sealed record ArenaSchedule(IReadOnlyList<IReadOnlyList<string>> Waves, bool IsParallel, string Summary);

/// <summary>
/// Plans a run within the memory budget (L4.10): sequential by default so only one model is in memory at a time; models
/// share a wave only when parallel runs are allowed and the can-run estimates of the wave fit the device's budget together.
/// </summary>
public static class ArenaScheduler
{
    /// <summary>Plans <paramref name="models"/> against <paramref name="budgetBytes"/>.</summary>
    public static ArenaSchedule Plan(IReadOnlyList<ArenaScheduleItem> models, long budgetBytes, bool allowParallel)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (models.Count == 0)
        {
            return new ArenaSchedule([], false, "Nothing to run.");
        }

        if (!allowParallel || models.Count == 1)
        {
            return Sequential(models, "Sequential: one model in memory at a time.");
        }

        (bool canParallel, string reason) = CanRunTogether(models, budgetBytes);
        if (!canParallel && models.Any(m => m.EstimatedBytes <= 0 || m.EstimatedBytes > budgetBytes))
        {
            return Sequential(models, $"Sequential: {reason}");
        }

        // First-fit decreasing: the biggest models first, each into the first wave it still fits in.
        var waves = new List<(List<string> Ids, long Bytes)>();
        foreach (ArenaScheduleItem item in models.OrderByDescending(m => m.EstimatedBytes).ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase))
        {
            int slot = waves.FindIndex(w => w.Bytes + item.EstimatedBytes <= budgetBytes);
            if (slot < 0)
            {
                waves.Add(([item.ModelId], item.EstimatedBytes));
            }
            else
            {
                waves[slot].Ids.Add(item.ModelId);
                waves[slot] = (waves[slot].Ids, waves[slot].Bytes + item.EstimatedBytes);
            }
        }

        IReadOnlyList<IReadOnlyList<string>> planned = [.. waves.Select(w => (IReadOnlyList<string>)w.Ids)];
        bool parallel = planned.Any(w => w.Count > 1);
        string summary = canParallel
            ? $"Parallel: all {models.Count} models fit in memory together ({reason})."
            : parallel
                ? $"Mixed: {planned.Count} waves so each wave fits the memory budget of {ModelFitRules.FormatBytes(budgetBytes)}."
                : $"Sequential: {reason}";
        return new ArenaSchedule(planned, parallel, summary);
    }

    /// <summary>Whether every model fits in memory at once, with the numbers as one readable sentence.</summary>
    public static (bool CanRun, string Reason) CanRunTogether(IReadOnlyList<ArenaScheduleItem> models, long budgetBytes)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (models.Count < 2)
        {
            return (false, "pick at least two models.");
        }

        if (budgetBytes <= 0)
        {
            return (false, "this device's memory could not be read.");
        }

        if (models.Any(m => m.EstimatedBytes <= 0))
        {
            return (false, "the memory a model needs could not be estimated.");
        }

        long total = models.Sum(m => m.EstimatedBytes);
        string numbers = $"{ModelFitRules.FormatBytes(total)} needed, {ModelFitRules.FormatBytes(budgetBytes)} available";
        return total <= budgetBytes
            ? (true, numbers)
            : (false, $"the models don't fit in memory together ({numbers}).");
    }

    private static ArenaSchedule Sequential(IReadOnlyList<ArenaScheduleItem> models, string summary) =>
        new([.. models.Select(m => (IReadOnlyList<string>)[m.ModelId])], false, summary);
}
