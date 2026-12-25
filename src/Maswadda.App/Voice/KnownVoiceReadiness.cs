using Maswadda.Application.Ports;
using Maswadda.Application.Voice;

namespace Maswadda.App.Voice;

/// <summary>
/// The last answers of <see cref="IVoiceStudyReadinessPort"/> for text and buttons on the window. A check makes Idrak open
/// the installed models, which takes seconds, so the window shows what is known and never waits for one.
/// </summary>
public sealed class KnownVoiceReadiness(IVoiceStudyReadinessPort port)
{
    private Dictionary<VoiceStudyCapability, CapabilityReadiness> _known = [];
    private int _reads;

    public bool IsKnown => _known.Count > 0;

    /// <summary>The last answer, or "checking" (which cannot run) before the first one.</summary>
    public CapabilityReadiness this[VoiceStudyCapability capability] =>
        _known.GetValueOrDefault(capability)
        ?? new CapabilityReadiness(capability, false, VoiceStudyReadinessText.Label(capability), "Checking whether it can run here…");

    /// <summary>Asks for one capability now, away from the caller's thread.</summary>
    public Task<CapabilityReadiness> CheckAsync(VoiceStudyCapability capability) => Task.Run(() => port.Check(capability));

    /// <summary>Asks for all of them; false when a later call will bring the answer. Call and await it on the window's thread.</summary>
    public async Task<bool> RefreshAsync()
    {
        int read = ++_reads;
        IReadOnlyList<CapabilityReadiness> all = await Task.Run(port.CheckAll).ConfigureAwait(true);
        if (read != _reads)
        {
            return false;
        }

        _known = all.ToDictionary(r => r.Capability);
        return true;
    }
}
