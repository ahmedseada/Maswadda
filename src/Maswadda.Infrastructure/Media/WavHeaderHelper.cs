using System.Text;

namespace Maswadda.Infrastructure.Media;

/// <summary>Creates and finalizes 44-byte RIFF/WAVE PCM headers for recorded voice notes.</summary>
public static class WavHeaderHelper
{
    public const int SampleRate = 44_100;
    public const short Channels = 1;
    public const short BitsPerSample = 16;
    public const int HeaderSizeBytes = 44;

    public static int BlockAlign => Channels * (BitsPerSample / 8);
    public static int ByteRate => SampleRate * BlockAlign;

    /// <summary>Writes an initial 44-byte WAV header with zero data length at the start of <paramref name="stream"/>.</summary>
    public static void WriteHeaderPlaceholder(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = CreateHeader(0);
        stream.Seek(0, SeekOrigin.Begin);
        stream.Write(header, 0, header.Length);
    }

    /// <summary>Updates the RIFF and data chunk sizes after PCM capture completes.</summary>
    public static void UpdateHeaderDataSize(Stream stream, uint dataBytesWritten)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = CreateHeader(dataBytesWritten);
        stream.Seek(0, SeekOrigin.Begin);
        stream.Write(header, 0, header.Length);
        stream.Flush();
    }

    /// <summary>Builds a little-endian 44-byte PCM WAV header for the specified payload byte count.</summary>
    public static byte[] CreateHeader(uint dataBytesWritten) =>
        CreateHeader(dataBytesWritten, SampleRate, Channels, BitsPerSample);

    /// <summary>Builds a 44-byte PCM WAV header for any rate, channel count and sample size.</summary>
    public static byte[] CreateHeader(uint dataBytesWritten, int sampleRate, short channels, short bitsPerSample)
    {
        int blockAlign = channels * (bitsPerSample / 8);
        byte[] buffer = new byte[HeaderSizeBytes];
        using MemoryStream ms = new(buffer, writable: true);
        using BinaryWriter writer = new(ms, Encoding.ASCII, leaveOpen: true);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(checked(36u + dataBytesWritten));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16); // PCM subchunk size
        writer.Write((short)1); // AudioFormat = 1 (PCM)
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytesWritten);

        return buffer;
    }

    /// <summary>Computes PCM audio duration in milliseconds from captured byte count.</summary>
    public static long ComputeDurationMs(
        long pcmDataBytes,
        int sampleRate = SampleRate,
        short channels = Channels,
        short bitsPerSample = BitsPerSample)
    {
        if (pcmDataBytes <= 0)
        {
            return 0;
        }

        long bytesPerSecond = (long)sampleRate * channels * (bitsPerSample / 8);
        return bytesPerSecond <= 0 ? 0 : (long)Math.Round(pcmDataBytes * 1000.0 / bytesPerSecond);
    }
}
