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
/// The narrated tour's chapter marks in a WAV file: RIFF <c>cue </c> points with <c>LIST/adtl/labl</c> labels (read by
/// audio editors and many players). The sound itself is read and written by Idrak's codecs (<see cref="Ports.IPcmAudioCodecPort"/>);
/// Idrak writes no cue or label chunks, so these are added here, after its <c>data</c> chunk.
/// </summary>
public static class WavCues
{
    /// <summary><paramref name="wav"/> (a RIFF/WAVE file) with <paramref name="cues"/> appended as chapter cue points.</summary>
    public static byte[] Append(byte[] wav, IReadOnlyList<WavCuePoint> cues)
    {
        ArgumentNullException.ThrowIfNull(wav);
        ArgumentNullException.ThrowIfNull(cues);
        if (cues.Count == 0)
        {
            return wav;
        }

        using var ms = new MemoryStream();
        ms.Write(wav);
        using (var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            WriteCues(writer, cues);
        }

        byte[] bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    /// <summary>Reads the cue points and their labels from a WAV file (as <see cref="Append"/> writes them).</summary>
    public static IReadOnlyList<WavCuePoint> Read(byte[] wav)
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
}
