using Idrak.Audio;
using Idrak.Audio.Abstractions;

namespace Maswadda.Ai.Idrak;

/// <summary>Audio file plumbing every audio adapter shares: decode with a readable error, save by extension, mix to mono.</summary>
public static class IdrakAudio
{
    /// <summary>Decodes a WAV, FLAC, MP3 or MP2 file.</summary>
    public static AudioData Decode(string path)
    {
        IdrakOperations.RequireFile(path, "Audio file");
        if (!AudioCodecs.CanDecode(path))
        {
            throw new NotSupportedException(
                $"Unsupported audio format '{Path.GetExtension(path)}'. Supported: {string.Join(", ", AudioCodecs.Library.SelectMany(c => c.Extensions))}.");
        }

        return AudioCodecs.Decode(path);
    }

    /// <summary>Writes <paramref name="audio"/> to <paramref name="path"/>: MP3 for .mp3, else 16-bit WAV.</summary>
    public static void Save(string path, AudioData audio)
    {
        IdrakOperations.EnsureFolder(path);
        bool mp3 = string.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);
        IAudioEncoder encoder = AudioEncoders.For(mp3 ? ".mp3" : ".wav");
        byte[] bytes = encoder.Encode(audio, mp3 ? null : new AudioEncodeOptions { BitsPerSample = 16 });
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>One channel (the channels averaged).</summary>
    public static AudioData ToMono(AudioData audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        if (audio.Channels == 1)
        {
            return audio;
        }

        float[] mono = new float[audio.Length];
        audio.ToMono(mono);
        return new AudioData(mono, 1, audio.SampleRate);
    }
}
