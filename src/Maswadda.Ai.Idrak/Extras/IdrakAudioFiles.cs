using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.RnNoise;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Audio file plumbing shared by the S-B1…S-B4 services: decode with a readable error, save by extension, mix to mono,
/// peak and loudness readings, and whether the RNNoise model is installed.
/// </summary>
internal static class IdrakAudioFiles
{
    /// <summary>Decodes a WAV, FLAC, MP3 or MP2 file.</summary>
    public static AudioData Decode(string path)
    {
        IdrakExtrasOperation.RequireFile(path, "Audio file");
        if (!AudioCodecs.CanDecode(path))
        {
            throw new NotSupportedException(
                $"Unsupported audio format '{Path.GetExtension(path)}'. Supported: {string.Join(", ", AudioCodecs.Extensions)}.");
        }

        return AudioCodecs.Decode(path);
    }

    /// <summary>Writes <paramref name="audio"/> to <paramref name="path"/>: MP3 for .mp3, else 16-bit WAV.</summary>
    public static void Save(string path, AudioData audio)
    {
        IdrakExtrasOperation.EnsureFolder(path);
        bool mp3 = string.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);
        IAudioEncoder encoder = AudioEncoders.Get(mp3 ? "mp3" : "wav");
        byte[] bytes = encoder.Encode(audio, mp3 ? null : new AudioEncodeOptions { BitsPerSample = 16 });
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>One channel (the channels averaged).</summary>
    public static AudioData ToMono(AudioData audio)
    {
        if (audio.Channels == 1)
        {
            return audio;
        }

        float[] mono = new float[audio.Length];
        audio.ToMono(mono);
        return new AudioData(mono, 1, audio.SampleRate);
    }

    /// <summary>The largest sample magnitude, 0 to 1 (and above for over-full-scale float audio).</summary>
    public static float SamplePeak(AudioData audio)
    {
        float peak = 0;
        foreach (float sample in audio.Samples)
        {
            float magnitude = Math.Abs(sample);
            if (magnitude > peak)
            {
                peak = magnitude;
            }
        }

        return peak;
    }

    /// <summary>The sample peak in dBFS (−120 for silence).</summary>
    public static double SamplePeakDbfs(AudioData audio)
    {
        float peak = SamplePeak(audio);
        return peak <= 0 ? -120 : 20 * Math.Log10(peak);
    }

    /// <summary>
    /// The ITU-R BS.1770-4 integrated loudness, LUFS, or null for silence. Idrak's meter is internal, so this reads it
    /// through Idrak's public "loudness" processor: with no peak ceiling it applies exactly one gain, target − L.
    /// </summary>
    public static double? IntegratedLufs(AudioData audio)
    {
        const double target = -23;
        float before = SamplePeak(audio);
        if (before <= 0 || audio.Length == 0)
        {
            return null;
        }

        AudioData leveled = AudioPipeline.Parse("loudness=-23 meter=none").Apply(audio);
        float after = SamplePeak(leveled);
        if (after <= 0)
        {
            return null;
        }

        double gainDb = 20 * Math.Log10(after / before);
        if (Math.Abs(gainDb) < 1e-6 && 20 * Math.Log10(before) < -50)
        {
            return null; // every block fell under the −70 LUFS gate, so the processor left it unchanged
        }

        return target - gainDb;
    }

    /// <summary>Whether the RNNoise plug-in is registered and its model file is installed.</summary>
    public static bool HasRnNoise()
    {
        if (!RnNoisePlugin.IsRegistered)
        {
            return false;
        }

        try
        {
            return File.Exists(RnNoisePlugin.LocateModel());
        }
        catch (Exception)
        {
            // LocateModel throws when no model file is installed.
            return false;
        }
    }

    /// <summary>The recording's length.</summary>
    public static TimeSpan Duration(AudioData audio) => audio.Duration;

    /// <summary>A sample index for <paramref name="time"/>, clamped to the recording.</summary>
    public static int SampleAt(AudioData audio, TimeSpan time) =>
        (int)Math.Clamp(Math.Round(time.TotalSeconds * audio.SampleRate), 0, audio.Length);

    /// <summary>The audio resampled to <paramref name="rate"/> (itself when already there).</summary>
    public static AudioData Resample(AudioData audio, int rate) =>
        audio.SampleRate == rate ? audio : Resampler.Resample(audio, rate);
}
