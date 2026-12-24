using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.RnNoise;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Zero-dependency FLAC / MP3 / WAV transcoder and 16 kHz resampler (L1.10), and voice cleanup (L1.11): RNNoise when an
/// RNNoise model (.rnnn) is installed (in Idrak's cache rnnoise folder, a searched model folder, or a linked file), else the
/// built-in spectral denoiser; the result says which one ran.
/// </summary>
public sealed class IdrakAudioProcessingService : IdrakAiServiceBase, IAudioProcessingPort
{
    public IdrakAudioProcessingService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> TranscodeAsync(
        string inputAudioPath,
        string outputPath,
        AudioExportFormat format,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputAudioPath) || !File.Exists(inputAudioPath))
        {
            return AiResult<string>.Fail($"Audio file not found: '{inputAudioPath}'.");
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return AiResult<string>.Fail("Output path cannot be empty.");
        }

        string fileName = Path.GetFileName(inputAudioPath);
        using IOperationHandle op = Ai.Operations.Begin($"Transcode ({format})", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            if (!AudioCodecs.CanDecode(inputAudioPath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<string>.Fail($"Unsupported audio format '{Path.GetExtension(inputAudioPath)}'. Supported: {string.Join(", ", AudioCodecs.Extensions)}.");
            }

            op.Report(30, "Decoding audio");
            AudioData decoded = await Task.Run(() => AudioCodecs.Decode(inputAudioPath), ct).ConfigureAwait(false);

            op.Report(65, $"Encoding {format}");
            await Task.Run(() =>
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (format == AudioExportFormat.Wav16kMono)
                {
                    AudioData mono = EnsureMono(decoded);
                    AudioData resampled = mono.SampleRate == 16000 ? mono : Resampler.Resample(mono, 16000);
                    AudioEncoders.Get("wav").SaveToFile(outputPath, resampled, new AudioEncodeOptions { BitsPerSample = 16 });
                }
                else
                {
                    AudioEncoders.Get("mp3").SaveToFile(outputPath, decoded);
                }
            }, ct).ConfigureAwait(false);

            op.Complete($"Saved {Path.GetFileName(outputPath)}");
            return AiResult<string>.Ok(outputPath);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Transcode cancelled");
            return AiResult<string>.Fail("Audio transcode was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "TranscodeAsync failed for {AudioPath}.", inputAudioPath);
            op.Fail(IdrakErrors.Reason(ex), ex);
            return AiResult<string>.Fail($"Audio transcode failed: {IdrakErrors.Reason(ex)}");
        }
    }

    /// <inheritdoc />
    public Task<AiResult<string>> CleanVoiceAsync(string inputAudioPath, string outputPath, bool useRnNoiseIfAvailable = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputAudioPath) || !File.Exists(inputAudioPath))
        {
            return Task.FromResult(AiResult<string>.Fail($"Audio file not found: '{inputAudioPath}'."));
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return Task.FromResult(AiResult<string>.Fail("Output path cannot be empty."));
        }

        string fileName = Path.GetFileName(inputAudioPath);
        return RunAsync(AiFeatureId.CleanAudio, fileName, async run =>
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            if (!AudioCodecs.CanDecode(inputAudioPath))
            {
                return AiResult<string>.Fail($"'{fileName}' is not an audio format Maswadda can read ({string.Join(", ", AudioCodecs.Extensions)}).");
            }

            run.Report(25, "Decoding audio");
            AudioData decoded = await Task.Run(() => AudioCodecs.Decode(inputAudioPath), run.Token).ConfigureAwait(false);
            string? rnnoiseModel = useRnNoiseIfAvailable && RnNoisePlugin.IsRegistered ? run.Model?.Path : null;
            string method = rnnoiseModel is null ? "the spectral denoiser" : $"RNNoise ({Path.GetFileName(rnnoiseModel)})";
            run.Report(60, $"Cleaning with {method}");
            AudioData cleaned = await Task.Run(() => (rnnoiseModel is null ? SpectralPipeline() : RnNoisePipeline(rnnoiseModel)).Apply(decoded), run.Token).ConfigureAwait(false);

            run.Report(85, "Writing the cleaned WAV");
            await Task.Run(() =>
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                AudioEncoders.Get("wav").SaveToFile(outputPath, cleaned, new AudioEncodeOptions { BitsPerSample = 16 });
            }, run.Token).ConfigureAwait(false);

            string note = rnnoiseModel is null && useRnNoiseIfAvailable
                ? $"Cleaned with {method} (no RNNoise model installed; see {AiGuidance.SettingsPath})."
                : $"Cleaned with {method}.";
            return new AiResult<string>(AiCapabilityStatus.Ready, outputPath, note);
        }, ct);
    }

    /// <summary>High-pass, RNNoise with the given model file, loudness normalization.</summary>
    public static AudioPipeline RnNoisePipeline(string modelPath) =>
        AudioPipeline.Parse("highpass=80")
            .Then(new AudioPipeline([new AudioProcessorStep(RnNoisePlugin.ProcessorName, null, [new KeyValuePair<string, string>(RnNoisePlugin.ModelOption, modelPath)])]))
            .Then(AudioPipeline.Parse("normalize=-18"));

    /// <summary>High-pass, the built-in spectral gate, loudness normalization (no model needed).</summary>
    public static AudioPipeline SpectralPipeline() => AudioPipeline.Parse("highpass=80, denoise=1.5, normalize=-18");

    private static AudioData EnsureMono(AudioData audio) => IdrakAudio.ToMono(audio);
}

file static class AudioEncoderFileExtensions
{
    public static void SaveToFile(
        this IAudioEncoder encoder,
        string path,
        AudioData audio,
        AudioEncodeOptions? options = null)
    {
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Encode(audio, fs, options);
    }
}
