using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Arena;

/// <summary>
/// "Use this model" (L4.10): makes an arena winner the model for its task's feature slot (chat, coder, speech, vision),
/// saved in <see cref="AppSettings.AiSlotModels"/> so every feature of that slot uses it from then on.
/// </summary>
/// <remarks>
/// The binding sits beside E1's per-slot device choice (<see cref="AppSettings.AiSlotDevices"/>), keyed by the same slot
/// names; the tier policy's Resolve(slot) uses it while the model is installed, within the tier and fits.
/// </remarks>
public sealed class ArenaModelBinding
{
    private readonly ISettingsService _settings;

    public ArenaModelBinding(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>The model currently bound to <paramref name="task"/>'s slot, or null when it is automatic.</summary>
    public string? BoundModel(ArenaTaskKind task) =>
        ModelSlotBindings.TryGetPath(_settings.Current, ArenaTaskCatalog.Get(task).ModelSlot);

    /// <summary>Whether <paramref name="modelId"/> is the model bound to <paramref name="task"/>'s slot.</summary>
    public bool IsBound(ArenaTaskKind task, string modelId) =>
        ModelSlotBindings.IsBound(_settings.Current, ArenaTaskCatalog.Get(task).ModelSlot, modelId);

    /// <summary>Binds <paramref name="modelId"/> to <paramref name="task"/>'s slot and saves the settings.</summary>
    /// <returns>A sentence saying what changed, for a toast.</returns>
    public async Task<string> UseAsync(ArenaTaskKind task, string modelId, string modelName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArenaTaskInfo info = ArenaTaskCatalog.Get(task);
        AppSettings updated = ModelSlotBindings.With(_settings.Current, info.ModelSlot, modelId);
        await _settings.SaveAsync(updated, ct).ConfigureAwait(false);
        return $"{modelName} is now the {info.SlotLabel.ToLowerInvariant()} for every feature that uses it.";
    }

    /// <summary>Returns <paramref name="task"/>'s slot to automatic model choice.</summary>
    public async Task ClearAsync(ArenaTaskKind task, CancellationToken ct = default)
    {
        AppSettings updated = ModelSlotBindings.With(_settings.Current, ArenaTaskCatalog.Get(task).ModelSlot, null);
        await _settings.SaveAsync(updated, ct).ConfigureAwait(false);
    }
}
