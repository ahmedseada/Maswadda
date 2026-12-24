using System.IO;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;

namespace Maswadda.App.Services;

/// <summary>Turns a sound file, decoded by Idrak (<see cref="IPcmAudioCodecPort.DecodeFile"/>), into waveform bar heights. Run it off the UI thread.</summary>
public static class AudioSpectrumBuilder
{
    public const int DefaultBarCount = 32;
    private const double MinBarHeight = 5.0;
    private const double MaxBarHeight = 34.0;

    /// <summary>
    /// <paramref name="barCount"/> bars of the file's loudness over time; none when the file is missing or Idrak cannot decode it.
    /// </summary>
    public static IReadOnlyList<double> BuildSpectrum(IPcmAudioCodecPort? codec, string? filePath, int barCount = DefaultBarCount)
    {
        if (codec is null || barCount <= 0 || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return [];
        }

        PcmAudio audio;
        try
        {
            audio = codec.DecodeFile(filePath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return [];
        }

        short[] samples = audio.Samples;
        if (samples.Length < barCount)
        {
            return [];
        }

        double[] bars = new double[barCount];
        for (int bar = 0; bar < barCount; bar++)
        {
            int start = (int)((long)samples.Length * bar / barCount);
            int end = (int)((long)samples.Length * (bar + 1) / barCount);
            double sumSquares = 0;
            for (int i = start; i < end; i++)
            {
                double value = samples[i] / 32768.0;
                sumSquares += value * value;
            }

            bars[bar] = Math.Sqrt(sumSquares / (end - start));
        }

        double loudest = bars.Max();
        double scale = loudest > 0.005 ? loudest : 1.0;
        return [.. bars.Select(b => MinBarHeight + (Math.Pow(Math.Min(b / scale, 1.0), 0.72) * (MaxBarHeight - MinBarHeight)))];
    }
}
