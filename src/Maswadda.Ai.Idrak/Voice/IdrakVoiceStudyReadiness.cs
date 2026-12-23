using System.Globalization;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// "Can run / can't run on this machine" for the voice experiences (S-B7, L4.13), over the shared AI readiness check (the
/// tier, the installed model, needed vs available memory, the download fix), plus the voices' language: the Arabic and
/// English voices are separate MMS-TTS models, so a voice that is missing for one language is reported with its size.
/// </summary>
public sealed class IdrakVoiceStudyReadiness : IVoiceStudyReadinessPort
{
    private readonly IAiFeatureReadinessPort _readiness;
    private readonly IdrakModelLocator _locator;

    public IdrakVoiceStudyReadiness(IAiFeatureReadinessPort readiness, IdrakModelLocator locator)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
    }

    /// <summary>The shared AI feature that backs a voice-experience capability.</summary>
    public static AiFeatureId FeatureFor(VoiceStudyCapability capability) => capability switch
    {
        VoiceStudyCapability.ReadAloudArabic or VoiceStudyCapability.ReadAloudEnglish => AiFeatureId.TextToSpeech,
        VoiceStudyCapability.SpeechRecognition => AiFeatureId.LiveDictation,
        VoiceStudyCapability.AnswerMeaning => AiFeatureId.HybridSearch,
        _ => AiFeatureId.Summarize
    };

    public CapabilityReadiness Check(VoiceStudyCapability capability)
    {
        string label = VoiceStudyReadinessText.Label(capability);
        string fallback = VoiceStudyReadinessText.Fallback(capability);
        AiFeatureReadiness shared = _readiness.Check(FeatureFor(capability));

        // "Ready with fallback" means the feature's model-free fallback; the voice experience needs the model itself.
        if (shared.State != AiReadinessState.Ready)
        {
            string fix = shared.Fix is { } action ? $"{action.Label}. {fallback}" : fallback;
            return new CapabilityReadiness(capability, false, label, $"{label} can't run: {shared.Message}", fix);
        }

        if (capability is VoiceStudyCapability.ReadAloudArabic or VoiceStudyCapability.ReadAloudEnglish)
        {
            string language = capability == VoiceStudyCapability.ReadAloudArabic ? "ar" : "en";
            string wanted = language == "ar" ? "facebook/mms-tts-ara" : "facebook/mms-tts-eng";
            IReadOnlyList<DiscoveredIdrakModel> installed = Installed();
            DiscoveredIdrakModel? voice = IdrakVoiceModels.FindVitsModelFor(installed, language)
                ?? (language == "en" ? installed.FirstOrDefault(m => m.Role == IdrakModelRole.SpeechVits) : null);
            if (voice is null)
            {
                DiscoveredIdrakModel? other = installed.FirstOrDefault(m => m.Role == IdrakModelRole.SpeechVits);
                string fix = other is not null
                    ? $"Download {wanted} (about {Size(IdrakVoiceModels.MmsVoiceBytes)}) in Settings › AI & Models; until then Arabic cards are read with {other.Name}."
                    : $"Download {wanted} (about {Size(IdrakVoiceModels.MmsVoiceBytes)}) in Settings › AI & Models. {fallback}";
                return new CapabilityReadiness(capability, false, label, $"{label} can't run: {wanted} is not installed.", fix);
            }

            return new CapabilityReadiness(capability, true, label, $"{label} can run: {voice.Name}.");
        }

        string tier = capability == VoiceStudyCapability.AnswerJudge
            ? " Offered at the Standard tier: each judgement takes a few seconds on CPU."
            : string.Empty;
        return new CapabilityReadiness(capability, true, label, $"{label} can run: {shared.Message}{tier}");
    }

    private IReadOnlyList<DiscoveredIdrakModel> Installed()
    {
        try
        {
            return _locator.DiscoverInstalledModels();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Size(long bytes) =>
        bytes >= 1L << 30
            ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : Math.Max(1, bytes >> 20).ToString(CultureInfo.InvariantCulture) + " MB";
}
