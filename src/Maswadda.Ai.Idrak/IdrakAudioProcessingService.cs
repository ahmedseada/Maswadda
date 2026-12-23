using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.RnNoise;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Zero-dependency FLAC / MP3 / WAV audio transcoder, 16kHz PCM resampler (L1.10),
/// and RNNoise / spectral-gating voice denoiser (L1.11) powered by <c>Idrak.Audio</c>.
/// </summary>
public sealed class IdrakAudioProcessingService : IAudioProcessingPort
{
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakAudioProcessingService> _logger;

    public IdrakAudioProcessingService(
        IOperationTracker operations,
        ILogger<IdrakAudioProcessingService> logger)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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
        using IOperationHandle op = _operations.Begin($"Transcode ({format})", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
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
            _logger.LogWarning(ex, "TranscodeAsync failed for {AudioPath}.", inputAudioPath);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Audio transcode failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> CleanVoiceAsync(
        string inputAudioPath,
        string outputPath,
        bool useRnNoiseIfAvailable = true,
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
        using IOperationHandle op = _operations.Begin("Clean Voice Audio", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            if (!AudioCodecs.CanDecode(inputAudioPath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<string>.Fail($"Unsupported audio format '{Path.GetExtension(inputAudioPath)}'.");
            }

            op.Report(25, "Decoding audio");
            AudioData decoded = await Task.Run(() => AudioCodecs.Decode(inputAudioPath), ct).ConfigureAwait(false);

            bool usedRnNoise = false;
            op.Report(60, "Denoising & normalizing");
            AudioData cleaned = await Task.Run(() =>
            {
                if (useRnNoiseIfAvailable && RnNoisePlugin.IsRegistered && TryHasRnNoiseModel())
                {
                    try
                    {
                        AudioPipeline rnPipeline = AudioPipeline.Parse("highpass=80, rnnoise, normalize=-18");
                        usedRnNoise = true;
                        return rnPipeline.Apply(decoded);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "RNNoise pipeline failed; falling back to built-in spectral cleaner.");
                    }
                }

                // Pure-.NET built-in spectral-gating cleaner fallback (no external .rnnn weights required).
                AudioPipeline fallbackPipeline = AudioPipeline.Parse("highpass=80, denoise=1.5, normalize=-18");
                return fallbackPipeline.Apply(decoded);
            }, ct).ConfigureAwait(false);

            op.Report(85, "Writing cleaned WAV");
            await Task.Run(() =>
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                AudioEncoders.Get("wav").SaveToFile(outputPath, cleaned, new AudioEncodeOptions { BitsPerSample = 16 });
            }, ct).ConfigureAwait(false);

            string method = usedRnNoise ? "RNNoise" : "Spectral Denoise";
            op.Complete($"{method} complete");
            return new AiResult<string>(AiCapabilityStatus.Ready, outputPath, $"Cleaned using {method}");
        }
        catch (OperationCanceledException)
        {
            op.Fail("Voice cleanup cancelled");
            return AiResult<string>.Fail("Audio cleanup was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CleanVoiceAsync failed for {AudioPath}.", inputAudioPath);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Voice cleanup failed: {ex.Message}");
        }
    }

    private static bool TryHasRnNoiseModel()
    {
        try
        {
            _ = RnNoisePlugin.LocateModel();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AudioData EnsureMono(AudioData audio)
    {
        if (audio.Channels == 1)
        {
            return audio;
        }

        float[] mono = new float[audio.Length];
        audio.ToMono(mono);
        return new AudioData(mono, 1, audio.SampleRate);
    }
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
