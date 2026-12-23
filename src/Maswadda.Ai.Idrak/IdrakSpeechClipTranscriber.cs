using Idrak.Audio.Abstractions;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Voice input's transcriber: runs the tiny local Whisper model (tiny or base, CPU-capable) on in-memory phrases with the
/// chosen language (Arabic, English, or detected), without a temporary file or a progress entry per phrase. Speech never
/// leaves the machine.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: E1 moves this onto IdrakAiServiceBase: CheckReadiness → Ai.Readiness.Check(AiFeatureId.LiveDictation)
/// (tier, RAM/VRAM fit, missing model with its download size), the model → Ai.Readiness.ResolveModel(LiveDictation),
/// and loading → Ai.Host.LeaseSpeechAsync, keeping it QUIET (no operation per phrase: live dictation calls it about once
/// a second).
/// </remarks>
public sealed class IdrakSpeechClipTranscriber : ISpeechClipTranscriptionPort
{
    private const string ArabicPrompt = "تفريغ صوتي باللغة العربية.";

    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakModelHost _host;
    private readonly ILogger<IdrakSpeechClipTranscriber> _logger;

    public IdrakSpeechClipTranscriber(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakModelHost host,
        ILogger<IdrakSpeechClipTranscriber> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public VoiceReadiness CheckReadiness() => Check(out _);

    /// <inheritdoc />
    public async Task<AiResult<SpeechClipTranscript>> TranscribeAsync(SpeechClip clip, VoiceLanguage language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        VoiceReadiness readiness = Check(out DiscoveredIdrakModel? model);
        if (!readiness.CanRun || model is null)
        {
            return new AiResult<SpeechClipTranscript>(AiCapabilityStatus.NotConfigured, null, readiness.Describe());
        }

        if (clip.Samples.Length == 0)
        {
            return AiResult<SpeechClipTranscript>.Fail("The clip is empty.");
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            ISpeechRecognizer recognizer = await _host.GetOrLoadSpeechAsync(model.Path, ct).ConfigureAwait(false);
            string? code = language switch
            {
                VoiceLanguage.Arabic => "ar",
                VoiceLanguage.English => "en",
                _ => null
            };

            if (code is not null && !recognizer.Languages.Contains(code))
            {
                return new AiResult<SpeechClipTranscript>(
                    AiCapabilityStatus.NotConfigured,
                    null,
                    $"The installed speech model ({model.Name}) cannot transcribe {(code == "ar" ? "Arabic" : "English")}. Choose Auto, or install the multilingual whisper-tiny or whisper-base.");
            }

            var options = new TranscriptionOptions
            {
                Language = code,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu,
                Prompt = code == "ar" ? ArabicPrompt : null
            };

            var audio = new AudioData(clip.Samples, 1, Math.Max(8000, clip.SampleRate));
            Transcription result = await Task.Run(() => recognizer.Transcribe(audio, options, null, ct), ct).ConfigureAwait(false);
            return AiResult<SpeechClipTranscript>.Ok(new SpeechClipTranscript(result.Text.Trim(), result.Language ?? code));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Voice phrase transcription failed with {Model}.", model.Name);
            return AiResult<SpeechClipTranscript>.Fail($"Speech recognition failed: {ex.Message}");
        }
    }

    private VoiceReadiness Check(out DiscoveredIdrakModel? model)
    {
        model = null;
        AppSettings settings = _settings.Current;
        if (!settings.EnableAiFeatures)
        {
            return VoiceReadiness.Blocked(
                "Voice input uses the local Whisper speech model, and the AI features are off.",
                "Turn on AI in Settings → AI & Models.");
        }

        if (!settings.EnableVoiceTranscription)
        {
            return VoiceReadiness.Blocked("Voice transcription is switched off.", "Turn on Voice Transcription in Settings → AI & Models.");
        }

        model = _locator.FindTinyWhisperModel();
        return model is null
            ? VoiceReadiness.Blocked(
                "No Whisper speech model is installed (voice input uses whisper-tiny, about 150 MB, or whisper-base, about 290 MB; both run on the CPU).",
                "Download whisper-tiny, or point Settings → AI & Models → Idrak Models Directory at a folder that has it.")
            : VoiceReadiness.Ready($"Speech is transcribed on this machine with {model.Name}.");
    }
}
