using Idrak.Imaging;
using Idrak.Abstraction;
using Idrak.Abstraction.Data;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Spectrogram view (S-B3): the recording's log-mel features (<see cref="LogMelFeatures"/>) drawn as a heat map PNG,
/// time left to right, low frequencies at the bottom.
/// </summary>
public sealed class IdrakSpectrogramService : ISpectrogramPort
{
    /// <summary>Recordings above this many samples (all channels) are refused rather than decoded whole (about 38 min of 44.1 kHz stereo).</summary>
    public const long MaxSamples = 200_000_000;

    private const int WindowSize = 512;

    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakSpectrogramService> _logger;

    public IdrakSpectrogramService(IOperationTracker operations, ILogger<IdrakSpectrogramService> logger)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<AiResult<SpectrogramImage>> RenderAsync(string audioPath, SpectrogramRequest? request = null, CancellationToken ct = default)
    {
        SpectrogramRequest options = request ?? SpectrogramRequest.Default;
        return IdrakExtrasOperation.RunAsync(_operations, _logger, "Spectrogram", Path.GetFileName(audioPath), (op, token) =>
        {
            IdrakExtrasOperation.RequireFile(audioPath, "Audio file");
            if (AudioCodecs.ReadInfo(audioPath) is { } info && info.Samples * Math.Max(1, info.Channels) > MaxSamples)
            {
                throw new NotSupportedException("The recording is too long for a spectrogram; trim or split it first.");
            }

            AudioData audio = IdrakAudioFiles.ToMono(IdrakAudioFiles.Decode(audioPath));
            token.ThrowIfCancellationRequested();
            op.Report(30, "Computing spectra");
            return Render(audio, options, token);
        }, ct);
    }

    /// <summary>Renders <paramref name="audio"/> (mono) to a spectrogram image.</summary>
    internal static SpectrogramImage Render(AudioData audio, SpectrogramRequest request, CancellationToken token)
    {
        int bands = Math.Clamp(request.Bands, 16, 256);
        int maxColumns = Math.Clamp(request.MaxColumns, 64, 8192);
        double range = Math.Clamp(request.DynamicRangeDb, 20, 140);

        int rate = request.MaxFrequency <= 8000 ? 16000 : request.MaxFrequency <= 11025 ? 22050 : 44100;
        rate = Math.Min(rate, audio.SampleRate);
        float topFrequency = (float)Math.Min(request.MaxFrequency, rate / 2.0);
        AudioData resampled = IdrakAudioFiles.Resample(audio, rate);

        int hop = Math.Max(WindowSize / 4, (int)Math.Ceiling(resampled.Length / (double)maxColumns));
        var features = new LogMelFeatures(new AudioFeatureOptions
        {
            SampleRate = rate,
            WindowSize = WindowSize,
            HopSize = hop,
            Mels = bands,
            MaxFrequency = topFrequency,
            PadSeconds = null,
            DynamicRange = (float)(range / 10), // in log10 units
            Normalize = null,
        });
        if (features.FramesFor(resampled.Length) == 0)
        {
            throw new NotSupportedException("The recording is too short for a spectrogram.");
        }

        using Tensor mel = features.Extract(resampled, Device.Cpu); // [frames, bands]
        token.ThrowIfCancellationRequested();
        float[] levels = mel.ToArray();
        float loudest = levels.Max();

        int width = levels.Length / bands;
        int height = bands;
        float[] pixels = new float[3 * width * height];
        int plane = width * height;
        for (int f = 0; f < width; f++)
        {
            for (int m = 0; m < bands; m++)
            {
                double level = Math.Clamp(1 + ((levels[(f * bands) + m] - loudest) * 10 / range), 0, 1);
                (float r, float g, float b) = HeatPalette(level);
                int y = height - 1 - m;
                int at = (y * width) + f;
                pixels[at] = r;
                pixels[plane + at] = g;
                pixels[(2 * plane) + at] = b;
            }
        }

        byte[] png = ImageFileFormats.EncoderNamed("png").Encode(new ImageData(pixels, 3, height, width));
        return new SpectrogramImage(png, width, height, audio.Duration, 0, topFrequency);
    }

    /// <summary>A perceptual dark-to-bright heat palette (close to matplotlib's "inferno"), 0 to 1 in, RGB 0 to 1 out.</summary>
    internal static (float R, float G, float B) HeatPalette(double level)
    {
        ReadOnlySpan<(double At, float R, float G, float B)> stops =
        [
            (0.00, 0.000f, 0.000f, 0.016f),
            (0.25, 0.341f, 0.063f, 0.431f),
            (0.50, 0.737f, 0.216f, 0.329f),
            (0.75, 0.976f, 0.557f, 0.035f),
            (1.00, 0.988f, 1.000f, 0.643f),
        ];

        double t = Math.Clamp(level, 0, 1);
        for (int i = 1; i < stops.Length; i++)
        {
            if (t <= stops[i].At)
            {
                (double at0, float r0, float g0, float b0) = stops[i - 1];
                (double at1, float r1, float g1, float b1) = stops[i];
                float k = (float)((t - at0) / (at1 - at0));
                return (r0 + ((r1 - r0) * k), g0 + ((g1 - g0) * k), b0 + ((b1 - b0) * k));
            }
        }

        return (stops[^1].R, stops[^1].G, stops[^1].B);
    }
}
