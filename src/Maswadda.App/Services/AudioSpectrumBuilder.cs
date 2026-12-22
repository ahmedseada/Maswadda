using System.Buffers.Binary;
using System.IO;

namespace Maswadda.App.Services;

/// <summary>Computes normalized waveform spectrum bar heights from audio files off the UI thread.</summary>
public static class AudioSpectrumBuilder
{
    public const int DefaultBarCount = 32;
    private const double MinBarHeight = 5.0;
    private const double MaxBarHeight = 34.0;

    /// <summary>Extracts <paramref name="barCount"/> normalized amplitude bars for the given audio file.</summary>
    public static IReadOnlyList<double> BuildSpectrum(string? filePath, int barCount = DefaultBarCount)
    {
        if (barCount <= 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return CreateFallbackSpectrum(filePath ?? "missing", barCount);
        }

        try
        {
            if (string.Equals(Path.GetExtension(filePath), ".wav", StringComparison.OrdinalIgnoreCase) &&
                TryReadWavPeaks(filePath, barCount, out double[] wavBars))
            {
                return wavBars;
            }

            return CreateSeededFileSpectrum(filePath, barCount);
        }
        catch
        {
            return CreateFallbackSpectrum(filePath, barCount);
        }
    }

    private static bool TryReadWavPeaks(string wavPath, int barCount, out double[] result)
    {
        result = new double[barCount];

        using FileStream fs = new(wavPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length < 44)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[12];
        if (fs.Read(header) != 12 ||
            header[0] != (byte)'R' || header[1] != (byte)'I' || header[2] != (byte)'F' || header[3] != (byte)'F' ||
            header[8] != (byte)'W' || header[9] != (byte)'A' || header[10] != (byte)'V' || header[11] != (byte)'E')
        {
            return false;
        }

        ushort audioFormat = 1;
        ushort bitsPerSample = 16;
        long dataOffset = -1;
        long dataLength = 0;

        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[16];
        while (fs.Position + 8 <= fs.Length)
        {
            if (fs.Read(chunkHeader) != 8)
            {
                break;
            }

            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..]);
            if (chunkHeader[0] == (byte)'f' && chunkHeader[1] == (byte)'m' && chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)' ')
            {
                if (chunkSize >= 16 && fs.Position + 16 <= fs.Length)
                {
                    if (fs.Read(fmt) == 16)
                    {
                        audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[..2]);
                        bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);
                    }

                    long remaining = chunkSize - 16;
                    if (remaining > 0)
                    {
                        fs.Position += remaining;
                    }
                }
                else
                {
                    fs.Position += chunkSize;
                }
            }
            else if (chunkHeader[0] == (byte)'d' && chunkHeader[1] == (byte)'a' && chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)'a')
            {
                dataOffset = fs.Position;
                dataLength = Math.Min(chunkSize, fs.Length - fs.Position);
                break;
            }
            else
            {
                fs.Position += chunkSize + (chunkSize & 1);
            }
        }

        if (dataOffset < 0 || dataLength <= 0 || bitsPerSample is not (8 or 16 or 24 or 32))
        {
            return false;
        }

        int bytesPerSample = bitsPerSample / 8;
        long totalSamples = dataLength / bytesPerSample;
        if (totalSamples < barCount)
        {
            return false;
        }

        double[] peaks = new double[barCount];
        byte[] buffer = new byte[8192];
        fs.Position = dataOffset;

        long samplesPerBar = Math.Max(1, totalSamples / barCount);
        int sampleStride = Math.Max(1, (int)(samplesPerBar / 64)); // Sub-sample large files for instant scanning.

        for (int bar = 0; bar < barCount; bar++)
        {
            long barStartSample = bar * samplesPerBar;
            long barEndSample = bar == barCount - 1 ? totalSamples : (bar + 1) * samplesPerBar;
            double sumSquares = 0;
            int count = 0;

            for (long s = barStartSample; s < barEndSample; s += sampleStride)
            {
                long bytePos = dataOffset + (s * bytesPerSample);
                if (bytePos + bytesPerSample > dataOffset + dataLength)
                {
                    break;
                }

                fs.Position = bytePos;
                int read = fs.Read(buffer, 0, bytesPerSample);
                if (read < bytesPerSample)
                {
                    break;
                }

                double normalized = DecodeNormalizedSample(buffer, audioFormat, bitsPerSample);
                sumSquares += normalized * normalized;
                count++;
            }

            peaks[bar] = count > 0 ? Math.Sqrt(sumSquares / count) : 0.0;
        }

        double maxPeak = peaks.Max();
        double scale = maxPeak > 0.005 ? maxPeak : 1.0;

        for (int i = 0; i < barCount; i++)
        {
            double ratio = Math.Clamp(peaks[i] / scale, 0.0, 1.0);
            result[i] = MinBarHeight + (Math.Pow(ratio, 0.72) * (MaxBarHeight - MinBarHeight));
        }

        return true;
    }

    private static double DecodeNormalizedSample(byte[] buf, ushort audioFormat, ushort bitsPerSample)
    {
        return (audioFormat, bitsPerSample) switch
        {
            (1, 8) => (buf[0] - 128) / 128.0,
            (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(buf) / 32768.0,
            (1, 24) => ((sbyte)buf[2] << 16 | buf[1] << 8 | buf[0]) / 8388608.0,
            (1, 32) => BinaryPrimitives.ReadInt32LittleEndian(buf) / 2147483648.0,
            (3, 32) => Math.Clamp(BitConverter.ToSingle(buf, 0), -1f, 1f),
            _ => 0.0
        };
    }

    private static double[] CreateSeededFileSpectrum(string filePath, int barCount)
    {
        double[] bars = new double[barCount];
        byte[] sample = new byte[Math.Min(4096, (int)Math.Min(new FileInfo(filePath).Length, 4096))];
        if (sample.Length > 0)
        {
            using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int read = fs.Read(sample, 0, sample.Length);
            if (read > 0)
            {
                int step = Math.Max(1, read / barCount);
                for (int i = 0; i < barCount; i++)
                {
                    byte b = sample[(i * step) % read];
                    double ratio = Math.Abs(b - 128) / 128.0;
                    bars[i] = MinBarHeight + (ratio * (MaxBarHeight - MinBarHeight));
                }

                return bars;
            }
        }

        return CreateFallbackSpectrum(filePath, barCount);
    }

    private static double[] CreateFallbackSpectrum(string seed, int barCount)
    {
        int hash = StringComparer.Ordinal.GetHashCode(seed);
        double[] bars = new double[barCount];
        for (int i = 0; i < barCount; i++)
        {
            double wave = 0.5 + (0.5 * Math.Sin((i * 0.65) + (hash % 17)));
            bars[i] = MinBarHeight + (wave * 0.7 * (MaxBarHeight - MinBarHeight));
        }

        return bars;
    }
}
