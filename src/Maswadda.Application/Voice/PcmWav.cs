using System.Buffers.Binary;
using System.Text;

namespace Maswadda.Application.Voice;

/// <summary>Mono 16-bit PCM audio in memory.</summary>
public sealed record PcmAudio(short[] Samples, int SampleRate)
{
    public TimeSpan Duration => SampleRate <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Samples.Length / (double)SampleRate);
}

/// <summary>A named point in a WAV file (a RIFF <c>cue </c> point with a <c>labl</c> label): one tour chapter.</summary>
public sealed record WavCuePoint(int SampleOffset, string Label);

/// <summary>
/// Minimal RIFF/WAVE reader and writer for the narrated tour: reads PCM 8/16/24/32-bit, float 32 and
/// WAVE_FORMAT_EXTENSIBLE files (mixed down to mono), writes mono 16-bit PCM with optional chapter cue points
/// (<c>cue </c> + <c>LIST/adtl/labl</c>, read by audio editors and many players).
/// </summary>
public static class PcmWav
{
    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    /// <summary>Reads a WAV file's samples as mono 16-bit PCM.</summary>
    /// <exception cref="InvalidDataException">Not a RIFF/WAVE file, or an encoding other than PCM or float.</exception>
    public static PcmAudio Read(byte[] wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        ReadOnlySpan<byte> data = wav;
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Not a RIFF/WAVE file.");
        }

        ushort format = 0;
        int channels = 0;
        int sampleRate = 0;
        int bits = 0;
        ReadOnlySpan<byte> pcm = default;
        bool haveFormat = false;
        bool haveData = false;

        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            ReadOnlySpan<byte> id = data.Slice(pos, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4)), (uint)(data.Length - pos - 8));
            ReadOnlySpan<byte> body = data.Slice(pos + 8, size);
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == FormatExtensible && size >= 26)
                {
                    format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);
                }

                haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                pcm = body;
                haveData = true;
            }

            pos += 8 + size + (size & 1);
        }

        if (!haveFormat || !haveData || channels <= 0 || sampleRate <= 0)
        {
            throw new InvalidDataException("The WAV file has no format or data chunk.");
        }

        if (format != FormatPcm && format != FormatFloat)
        {
            throw new InvalidDataException($"Unsupported WAV encoding {format} (PCM or float expected).");
        }

        int bytesPerSample = bits / 8;
        if (bytesPerSample is < 1 or > 4 || (format == FormatFloat && bytesPerSample != 4))
        {
            throw new InvalidDataException($"Unsupported WAV sample size {bits} bits.");
        }

        int frameBytes = bytesPerSample * channels;
        int frames = pcm.Length / frameBytes;
        var samples = new short[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            for (int c = 0; c < channels; c++)
            {
                sum += ReadSample(pcm.Slice((f * frameBytes) + (c * bytesPerSample), bytesPerSample), format, bits);
            }

            samples[f] = ToShort(sum / channels);
        }

        return new PcmAudio(samples, sampleRate);
    }

    /// <summary>Writes mono 16-bit PCM, with chapter cue points when given.</summary>
    public static byte[] Write(PcmAudio audio, IReadOnlyList<WavCuePoint>? cues = null)
    {
        ArgumentNullException.ThrowIfNull(audio);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        int dataBytes = audio.Samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(0); // patched below
        writer.Write("WAVE"u8);

        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write(FormatPcm);
        writer.Write((ushort)1);
        writer.Write(audio.SampleRate);
        writer.Write(audio.SampleRate * 2);
        writer.Write((ushort)2);
        writer.Write((ushort)16);

        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (short s in audio.Samples)
        {
            writer.Write(s);
        }

        if (cues is { Count: > 0 })
        {
            WriteCues(writer, cues);
        }

        writer.Flush();
        byte[] bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    /// <summary>Reads the cue points and their labels from a WAV file written by <see cref="Write"/>.</summary>
    public static IReadOnlyList<WavCuePoint> ReadCues(byte[] wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        ReadOnlySpan<byte> data = wav;
        var offsets = new Dictionary<uint, int>();
        var labels = new Dictionary<uint, string>();
        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            ReadOnlySpan<byte> id = data.Slice(pos, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4)), (uint)(data.Length - pos - 8));
            ReadOnlySpan<byte> body = data.Slice(pos + 8, size);
            if (id.SequenceEqual("cue "u8) && size >= 4)
            {
                int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
                for (int i = 0; i < count && 4 + ((i + 1) * 24) <= size; i++)
                {
                    ReadOnlySpan<byte> point = body.Slice(4 + (i * 24), 24);
                    offsets[BinaryPrimitives.ReadUInt32LittleEndian(point)] = (int)BinaryPrimitives.ReadUInt32LittleEndian(point[20..]);
                }
            }
            else if (id.SequenceEqual("LIST"u8) && size >= 4 && body[..4].SequenceEqual("adtl"u8))
            {
                int p = 4;
                while (p + 8 <= body.Length)
                {
                    int subSize = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(p + 4, 4)), (uint)(body.Length - p - 8));
                    if (body.Slice(p, 4).SequenceEqual("labl"u8) && subSize >= 4)
                    {
                        uint cueId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(p + 8, 4));
                        labels[cueId] = Encoding.UTF8.GetString(body.Slice(p + 12, subSize - 4)).TrimEnd('\0');
                    }

                    p += 8 + subSize + (subSize & 1);
                }
            }

            pos += 8 + size + (size & 1);
        }

        return offsets.OrderBy(kv => kv.Value)
            .Select(kv => new WavCuePoint(kv.Value, labels.GetValueOrDefault(kv.Key, string.Empty)))
            .ToList();
    }

    /// <summary>Linear-interpolation resampling to <paramref name="targetRate"/> (speech quality; the tour's voices share 16 kHz).</summary>
    public static PcmAudio Resample(PcmAudio audio, int targetRate)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetRate);
        if (audio.SampleRate == targetRate || audio.Samples.Length == 0)
        {
            return audio with { SampleRate = targetRate };
        }

        double ratio = audio.SampleRate / (double)targetRate;
        int length = (int)Math.Max(1, Math.Round(audio.Samples.Length / ratio));
        var output = new short[length];
        for (int i = 0; i < length; i++)
        {
            double src = i * ratio;
            int i0 = Math.Min((int)src, audio.Samples.Length - 1);
            int i1 = Math.Min(i0 + 1, audio.Samples.Length - 1);
            double t = src - i0;
            output[i] = ToShort((audio.Samples[i0] * (1 - t)) + (audio.Samples[i1] * t));
        }

        return new PcmAudio(output, targetRate);
    }

    private static void WriteCues(BinaryWriter writer, IReadOnlyList<WavCuePoint> cues)
    {
        writer.Write("cue "u8);
        writer.Write(4 + (cues.Count * 24));
        writer.Write(cues.Count);
        for (int i = 0; i < cues.Count; i++)
        {
            writer.Write((uint)(i + 1));          // cue point id
            writer.Write((uint)cues[i].SampleOffset); // play order position
            writer.Write("data"u8);
            writer.Write(0);                       // chunk start
            writer.Write(0);                       // block start
            writer.Write((uint)cues[i].SampleOffset);
        }

        var labels = new List<(uint Id, byte[] Text)>(cues.Count);
        for (int i = 0; i < cues.Count; i++)
        {
            byte[] text = Encoding.UTF8.GetBytes((cues[i].Label ?? string.Empty) + "\0");
            labels.Add(((uint)(i + 1), text));
        }

        int listSize = 4 + labels.Sum(l => 8 + 4 + l.Text.Length + ((4 + l.Text.Length) & 1));
        writer.Write("LIST"u8);
        writer.Write(listSize);
        writer.Write("adtl"u8);
        foreach ((uint id, byte[] text) in labels)
        {
            writer.Write("labl"u8);
            writer.Write(4 + text.Length);
            writer.Write(id);
            writer.Write(text);
            if (((4 + text.Length) & 1) == 1)
            {
                writer.Write((byte)0);
            }
        }
    }

    private static double ReadSample(ReadOnlySpan<byte> bytes, ushort format, int bits)
    {
        if (format == FormatFloat)
        {
            return BinaryPrimitives.ReadSingleLittleEndian(bytes) * 32767.0;
        }

        return bits switch
        {
            8 => (bytes[0] - 128) * 256.0,
            16 => BinaryPrimitives.ReadInt16LittleEndian(bytes),
            24 => ((bytes[2] << 24) | (bytes[1] << 16) | (bytes[0] << 8)) >> 16,
            _ => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 65536.0
        };
    }

    private static short ToShort(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
}
