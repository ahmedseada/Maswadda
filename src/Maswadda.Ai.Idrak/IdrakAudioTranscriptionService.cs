using Idrak.Audio.Abstractions;
using Maswadda.Application.Ai;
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
            bool preferArabic = Settings.DefaultRtlText && recognizer.Languages.Contains("ar");
            var options = new TranscriptionOptions
            {
                Language = preferArabic ? "ar" : null,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu,
                Prompt = preferArabic ? "تفريغ صوتي باللغة العربية." : null
            };
            var progress = new Progress<TranscriptionProgress>(p =>
                run.Report(p.Segments > 0 ? 35 + 60 * Math.Clamp((double)p.Segment / p.Segments, 0, 1) : 50, $"{p.Stage} ({p.Segment}/{Math.Max(1, p.Segments)})"));
            Transcription result = await Task.Run(() => recognizer.Transcribe(audio, options, progress, run.Token), run.Token).ConfigureAwait(false);
            string text = result.Text.Trim();
            return string.IsNullOrWhiteSpace(text)
                ? AiResult<string>.Fail($"{lease.Name} heard no speech in '{fileName}'.")
                : AiResult<string>.Ok(text);
        }, ct);
    }
}
