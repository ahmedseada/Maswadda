using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Extras;

/// <summary>
/// The audio presets of S-B1 as data: one place for labels, tooltips and Idrak <c>AudioPipeline</c> chains, shared by
/// the Audio card's "Enhance ▸" menu, the Settings page and the MCP media tool.
/// </summary>
public static class AudioEnhancePresets
{
    /// <summary>The L1.11 cleanup when the RNNoise model is installed.</summary>
    public const string CleanVoiceRnNoiseChain = "highpass=80, rnnoise, normalize=-18";

    /// <summary>The L1.11 cleanup without RNNoise (spectral gating).</summary>
    public const string CleanVoiceSpectralChain = "highpass=80, denoise=1.5, normalize=-18";

    /// <summary>The presets in menu order.</summary>
    public static IReadOnlyList<AudioEnhancePresetInfo> All { get; } =
    [
        new(AudioEnhancePreset.CleanVoice, "Clean voice",
            "Removes background noise and rumble from a voice note and evens its level.",
            CleanVoiceSpectralChain),
        new(AudioEnhancePreset.Podcast, "Podcast (−16 LUFS)",
            "Rumble and hum cut, sibilance tamed, gentle compression, clearer speech, streaming loudness.",
            "highpass=80, dehum=50, deess, compress, presence, loudness=-16"),
        new(AudioEnhancePreset.Lecture, "Lecture",
            "For room recordings: noise and room echo reduced, level evened, broadcast loudness.",
            "highpass=100, denoise, dereverb, compress, loudness=-18"),
        new(AudioEnhancePreset.PhoneCall, "Phone call",
            "Narrows to the speech band, removes line noise and lifts clarity.",
            "highpass=200, lowpass=3800, denoise, presence, compress, loudness=-16"),
        new(AudioEnhancePreset.HumRemoval, "Hum removal",
            "Takes out 50 Hz and 60 Hz mains hum and their harmonics; nothing else changes.",
            "highpass=40, dehum=50, dehum=60"),
        new(AudioEnhancePreset.Repair, "Repair clicks and clipping",
            "Fills clicks, rebuilds clipped peaks, tames harsh S sounds and room echo.",
            "declick, declip, deess, dereverb, peaknorm=-1"),
    ];

    /// <summary>The preset's info; null for <see cref="AudioEnhancePreset.Custom"/> or an unknown value.</summary>
    public static AudioEnhancePresetInfo? Find(AudioEnhancePreset preset) =>
        All.FirstOrDefault(p => p.Preset == preset);

    /// <summary>
    /// The chain to run for <paramref name="preset"/>: <paramref name="customChain"/> for Custom, and the RNNoise chain
    /// for Clean voice when <paramref name="rnNoiseAvailable"/>.
    /// </summary>
    public static string ResolveChain(AudioEnhancePreset preset, string? customChain, bool rnNoiseAvailable)
    {
        if (preset == AudioEnhancePreset.Custom)
        {
            return string.IsNullOrWhiteSpace(customChain)
                ? throw new ArgumentException("A custom chain is empty.", nameof(customChain))
                : customChain.Trim();
        }

        if (preset == AudioEnhancePreset.CleanVoice)
        {
            return rnNoiseAvailable ? CleanVoiceRnNoiseChain : CleanVoiceSpectralChain;
        }

        return Find(preset)?.Chain ?? throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown audio preset.");
    }
}
