using System.Globalization;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// "Can run / can't run on this machine" for the voice experiences (S-B7, L4.13): which voice, speech, embedding and chat
/// models are installed, how much memory each needs against what this PC has free, and the fix when one is missing.
/// Results are cached for a short time because model discovery scans the models folder.
/// </summary>
// WAVE2-MERGE: implement over E1's AiReadiness.Check(AiFeatureId.TextToSpeech / SpeechRecognition / Embedding / Chat)
// once it is on main, so the tier (Tiny / Standard / Large) and the download control are the shared ones.
public sealed class IdrakVoiceStudyReadiness : IVoiceStudyReadinessPort
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(20);

    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly object _gate = new();
    private IReadOnlyList<DiscoveredIdrakModel>? _installed;
    private DateTime _installedAt;

    public IdrakVoiceStudyReadiness(ISettingsService settings, IdrakModelLocator locator)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
    }

    public CapabilityReadiness Check(VoiceStudyCapability capability)
    {
        string label = VoiceStudyReadinessText.Label(capability);
        string fallback = VoiceStudyReadinessText.Fallback(capability);
        AppSettings settings = _settings.Current;
        if (!settings.EnableAiFeatures)
        {
            return new CapabilityReadiness(capability, false, label, $"{label} can't run: AI features are turned off.", $"Turn on AI features in Settings. {fallback}");
        }

        if (capability == VoiceStudyCapability.SpeechRecognition && !settings.EnableVoiceTranscription)
        {
            return new CapabilityReadiness(capability, false, label, $"{label} can't run: voice transcription is turned off.", $"Turn on voice transcription in Settings. {fallback}");
        }

        IReadOnlyList<DiscoveredIdrakModel> installed = Installed();
        (DiscoveredIdrakModel? model, string wanted, long typicalBytes) = capability switch
        {
            VoiceStudyCapability.ReadAloudArabic => (IdrakVoiceModels.FindVitsModelFor(installed, "ar"), "facebook/mms-tts-ara", IdrakVoiceModels.MmsVoiceBytes),
            VoiceStudyCapability.ReadAloudEnglish => (IdrakVoiceModels.FindVitsModelFor(installed, "en") ?? GenericVits(installed), "facebook/mms-tts-eng", IdrakVoiceModels.MmsVoiceBytes),
            VoiceStudyCapability.SpeechRecognition => (Safe(_locator.FindTinyWhisperModel), "openai/whisper-tiny", IdrakVoiceModels.WhisperTinyBytes),
            VoiceStudyCapability.AnswerMeaning => (Safe(_locator.FindEmbeddingModel), "sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2", IdrakVoiceModels.MultilingualMiniLmBytes),
            _ => (Safe(_locator.FindTinyChatModel), "Qwen/Qwen3-0.6B", IdrakVoiceModels.TinyChatBytes)
        };

        if (model is null)
        {
            string fix = capability == VoiceStudyCapability.ReadAloudArabic && GenericVits(installed) is { } other
                ? $"Download {wanted} (about {Size(typicalBytes)}) in Settings → AI models; until then Arabic cards are read with {other.Name}."
                : $"Download {wanted} (about {Size(typicalBytes)}) in Settings → AI models. {fallback}";
            return new CapabilityReadiness(capability, false, label, $"{label} can't run: {wanted} is not installed.", fix);
        }

        long bytes = IdrakVoiceModels.WeightBytes(model);
        long needed = (long)(Math.Max(bytes, typicalBytes / 4) * 1.6) + (150L * 1024 * 1024);
        long available = AvailableMemoryBytes();
        string tier = capability == VoiceStudyCapability.AnswerJudge ? " Offered at the Standard tier: each judgement takes a few seconds on CPU." : string.Empty;
        if (available > 0 && needed > available)
        {
            return new CapabilityReadiness(
                capability,
                false,
                label,
                $"{label} can't run: {model.Name} needs about {Size(needed)} of memory and {Size(available)} is free.",
                $"Close other apps or use a smaller model. {fallback}");
        }

        string memory = available > 0 ? $"needs about {Size(needed)} of memory, {Size(available)} free" : $"needs about {Size(needed)} of memory";
        return new CapabilityReadiness(capability, true, label, $"{label} can run: {model.Name} ({Size(bytes)}), {memory}.{tier}");
    }

    private IReadOnlyList<DiscoveredIdrakModel> Installed()
    {
        lock (_gate)
        {
            if (_installed is null || DateTime.UtcNow - _installedAt > CacheLifetime)
            {
                try
                {
                    _installed = _locator.DiscoverInstalledModels();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _installed = [];
                }

                _installedAt = DateTime.UtcNow;
            }

            return _installed;
        }
    }

    private static DiscoveredIdrakModel? GenericVits(IReadOnlyList<DiscoveredIdrakModel> installed) =>
        installed.FirstOrDefault(m => m.Role == IdrakModelRole.SpeechVits);

    private static DiscoveredIdrakModel? Safe(Func<DiscoveredIdrakModel?> find)
    {
        try
        {
            return find();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long AvailableMemoryBytes()
    {
        try
        {
            GCMemoryInfo info = GC.GetGCMemoryInfo();
            long total = info.TotalAvailableMemoryBytes;
            long load = info.MemoryLoadBytes;
            return total > 0 ? Math.Max(0, total - load) : 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private static string Size(long bytes) =>
        bytes >= 1L << 30
            ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : Math.Max(1, bytes >> 20).ToString(CultureInfo.InvariantCulture) + " MB";
}
