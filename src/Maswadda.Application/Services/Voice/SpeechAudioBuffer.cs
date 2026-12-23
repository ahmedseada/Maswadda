namespace Maswadda.Application.Services.Voice;

/// <summary>
/// Mono samples addressed by their absolute position in the stream, so a phrase found by
/// <see cref="VoiceActivitySegmenter"/> on the raw input can be sliced out of the (cleaned) audio kept here. Older audio
/// is dropped with <see cref="TrimBefore"/>. Not thread-safe.
/// </summary>
public sealed class SpeechAudioBuffer
{
    private float[] _data = new float[16_000];
    private long _start;
    private int _count;

    /// <summary>The position of the first sample still held.</summary>
    public long Start => _start;

    /// <summary>The position after the last sample appended.</summary>
    public long End => _start + _count;

    public void Append(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        if (_count + samples.Length > _data.Length)
        {
            Array.Resize(ref _data, Math.Max(_data.Length * 2, _count + samples.Length));
        }

        samples.CopyTo(_data.AsSpan(_count));
        _count += samples.Length;
    }

    /// <summary>Drops the samples before <paramref name="position"/>.</summary>
    public void TrimBefore(long position)
    {
        long drop = Math.Clamp(position - _start, 0, _count);
        if (drop == 0)
        {
            return;
        }

        int keep = _count - (int)drop;
        Array.Copy(_data, (int)drop, _data, 0, keep);
        _count = keep;
        _start += drop;
    }

    /// <summary>A copy of [<paramref name="from"/>, <paramref name="to"/>), clipped to what is held.</summary>
    public float[] Slice(long from, long to)
    {
        long a = Math.Clamp(from, _start, End);
        long b = Math.Clamp(to, a, End);
        return _data.AsSpan((int)(a - _start), (int)(b - a)).ToArray();
    }
}

/// <summary>Conversions for little-endian 16-bit PCM.</summary>
public static class Pcm16
{
    /// <summary>Interleaved 16-bit PCM as mono floats in [-1, 1] (channels averaged).</summary>
    public static float[] ToMonoFloats(ReadOnlySpan<byte> pcm16, int channels = 1)
    {
        channels = Math.Max(1, channels);
        int frames = pcm16.Length / (2 * channels);
        float[] mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            int sum = 0;
            for (int c = 0; c < channels; c++)
            {
                int at = ((f * channels) + c) * 2;
                sum += (short)(pcm16[at] | (pcm16[at + 1] << 8));
            }

            mono[f] = sum / (32768f * channels);
        }

        return mono;
    }

    /// <summary>Mono floats as 16-bit PCM bytes.</summary>
    public static byte[] FromFloats(ReadOnlySpan<float> samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            int value = (int)Math.Round(Math.Clamp(samples[i], -1f, 1f) * 32767f);
            bytes[2 * i] = (byte)value;
            bytes[(2 * i) + 1] = (byte)(value >> 8);
        }

        return bytes;
    }
}
