using Idrak.Audio.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Voice-note transcription with the tier's Whisper model (tiny or base at the Tiny tier; int8 KV cache), Arabic-prompted
/// when right-to-left text is the default.
/// </summary>
public sealed class IdrakAudioTranscriptionService : IdrakAiServiceBase, IAudioTranscriptionPort
{
    public IdrakAudioTranscriptionService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            return Task.FromResult(AiResult<string>.Fail($"Audio file not found: '{audioFilePath}'."));
        }

        string fileName = Path.GetFileName(audioFilePath);
        return RunAsync(AiFeatureId.Transcribe, fileName, async run =>
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                return AiResult<string>.Fail($"'{fileName}' is not an audio format Maswadda can read ({string.Join(", ", AudioCodecs.Extensions)}).");
            }

            run.Report(10, $"Decoding {fileName}");
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioFilePath), run.Token).ConfigureAwait(false);
            using ModelLease<ISpeechRecognizer> lease = await run.LeaseSpeechAsync().ConfigureAwait(false);
            ISpeechRecognizer recognizer = lease.Model;
            TranscriptionOptions options = FileOptions(recognizer, Settings, timestamps: false);
            var progress = new Progress<TranscriptionProgress>(p =>
                run.Report(p.Segments > 0 ? 35 + 60 * Math.Clamp((double)p.Segment / p.Segments, 0, 1) : 50, $"{p.Stage} ({p.Segment}/{Math.Max(1, p.Segments)})"));
            Transcription result = await Task.Run(() => recognizer.Transcribe(audio, options, progress, run.Token), run.Token).ConfigureAwait(false);
            string text = result.Text.Trim();
            return string.IsNullOrWhiteSpace(text)
                ? AiResult<string>.Fail($"{lease.Name} heard no speech in '{fileName}'.")
                : AiResult<string>.Ok(text);
        }, ct);
    }

    /// <summary>How a file is transcribed, as plain text and with timestamps.</summary>
    /// <remarks>
    /// Idrak leaves its no-speech check off. 0.6 is the value of Idrak's CLI; <see cref="TranscriptionOptions.LogProbThreshold"/>
    /// is 0 (Idrak: -1) so the check alone decides: Whisper tiny and base are sure of what they invent in silence, and of
    /// the Arabic hint they repeat there. The CLI's temperature fallback is left off: it cannot be combined with that
    /// threshold, and on noisy Arabic it gave more wrong words.
    /// </remarks>
    public static TranscriptionOptions FileOptions(ISpeechRecognizer recognizer, AppSettings settings, bool timestamps)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(settings);
        bool preferArabic = settings.DefaultRtlText && recognizer.Languages.Contains("ar");
        return new TranscriptionOptions
        {
            Language = preferArabic ? "ar" : null,
            Task = "transcribe",
            Timestamps = timestamps,
            Beams = 1,
            BFloat16 = recognizer.Device.IsGpu,
            Prompt = preferArabic && !timestamps ? "تفريغ صوتي باللغة العربية." : null,
            NoSpeechThreshold = 0.6f,
            LogProbThreshold = 0f
        };
    }
}
