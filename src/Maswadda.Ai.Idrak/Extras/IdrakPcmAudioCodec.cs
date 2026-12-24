using System.Runtime.InteropServices;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Mono 16-bit PCM over Idrak's audio codecs (the narrated tour's export, the waveform bars): <see cref="AudioCodecs.Decode(ReadOnlySpan{byte})"/>
/// (WAV, FLAC, MP3), the "wav" <see cref="AudioEncoders">encoder</see> and <see cref="Resampler"/>. Only the types are
/// translated here: 16-bit samples to and from Idrak's <see cref="AudioData"/>.
/// </summary>
public sealed class IdrakPcmAudioCodec : IPcmAudioCodecPort
{
    /// <inheritdoc />
    public PcmAudio Decode(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);
        AudioData audio;
        try
        {
            audio = IdrakAudio.ToMono(AudioCodecs.Decode(file));
        }
        catch (NotSupportedException e)
        {
            throw new InvalidDataException(e.Message, e);                 // a variant Idrak's codec does not read
        }

        return ToPcm(audio);
    }

    /// <inheritdoc />
    public PcmAudio DecodeFile(string path)
    {
        try
        {
            if (AudioCodecs.CanDecode(path) && AudioCodecs.ReadInfo(path) is { } info && info.Samples * Math.Max(1, info.Channels) > IdrakSpectrogramService.MaxSamples)
            {
                throw new InvalidDataException("The recording is too long to decode whole.");
            }

            return ToPcm(IdrakAudio.ToMono(IdrakAudio.Decode(path)));
        }
        catch (NotSupportedException e)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    /// <inheritdoc />
    public byte[] EncodeWav(PcmAudio audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return AudioEncoders.For(".wav").Encode(ToAudioData(audio), new AudioEncodeOptions { BitsPerSample = 16 });
    }

    /// <inheritdoc />
    public PcmAudio Resample(PcmAudio audio, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return audio.SampleRate == sampleRate ? audio : ToPcm(Resampler.Resample(ToAudioData(audio), sampleRate));
    }

    // 16-bit samples as Idrak's 16-bit sound (its bytes, in this machine's byte order).
    private static AudioData ToAudioData(PcmAudio audio) =>
        new(MemoryMarshal.AsBytes(audio.Samples.AsSpan()).ToArray(), 1, audio.SampleRate, bigEndian: !BitConverter.IsLittleEndian);

    // Idrak's mono sound as 16-bit samples: its own 16-bit bytes when it still holds them, else its floats as 16-bit PCM.
    private static PcmAudio ToPcm(AudioData mono)
    {
        byte[] pcm = mono.TryGetSamples16(out ReadOnlyMemory<byte> held, out bool bigEndian) && bigEndian == !BitConverter.IsLittleEndian
            ? held.ToArray()
            : IdrakAudioToolsService.ToPcm16(mono);
        return new PcmAudio(MemoryMarshal.Cast<byte, short>(pcm).ToArray(), mono.SampleRate);
    }
}
