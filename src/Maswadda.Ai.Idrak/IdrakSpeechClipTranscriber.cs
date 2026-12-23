using Idrak.Audio.Abstractions;
using Maswadda.Application.Ai;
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
/// Runs on the shared adapter base: the live-dictation readiness gate (tier, RAM/VRAM fit, missing model with its download
/// size), the tier policy's model and a leased recognizer, but QUIETLY: no operation entry per phrase, because live
/// dictation calls it about once a second.
/// </remarks>
public sealed class IdrakSpeechClipTranscriber : IdrakAiServiceBase, ISpeechClipTranscriptionPort
{
    private const string ArabicPrompt = "تفريغ صوتي باللغة العربية.";

    public IdrakSpeechClipTranscriber(IdrakAiContext ai)
        : base(ai)
    {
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
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            using ModelLease<ISpeechRecognizer> lease = await Ai.Host.LeaseSpeechAsync(model.Path, ct).ConfigureAwait(false);
            ISpeechRecognizer recognizer = lease.Model;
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
            Logger.LogWarning(ex, "Voice phrase transcription failed with {Model}.", model.Name);
            return AiResult<SpeechClipTranscript>.Fail($"Speech recognition failed: {ex.Message}");
        }
    }

    private VoiceReadiness Check(out DiscoveredIdrakModel? model)
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.LiveDictation);
        model = readiness.CanRun ? Ai.Readiness.ResolveModel(AiFeatureId.LiveDictation) : null;
        if (!readiness.CanRun || model is null)
        {
            return VoiceReadiness.Blocked(readiness.Message, readiness.Fix is { } fix ? $"{fix.Label}." : null);
        }

        return VoiceReadiness.Ready($"Speech is transcribed on this machine with {model.Name}.");
    }
}
