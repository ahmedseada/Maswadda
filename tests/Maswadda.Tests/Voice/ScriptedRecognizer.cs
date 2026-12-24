using Idrak.Abstraction;
using Idrak.Audio.Abstractions;

namespace Maswadda.Tests.Voice;

/// <summary>A speech recognizer that answers from a script: the sound and the options in, the text and its language out.</summary>
internal sealed class ScriptedRecognizer(Func<AudioData, TranscriptionOptions, (string Text, string? Language)> answer) : ISpeechRecognizer
{
    public List<TranscriptionOptions> Requests { get; } = [];

    public bool Disposed { get; private set; }

    public Device Device => Device.Cpu;

    public IReadOnlySet<string> Languages { get; init; } = new HashSet<string> { "ar", "en" };

    public Transcription Transcribe(AudioData audio, TranscriptionOptions? options = null, IProgress<TranscriptionProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(options!);
        (string text, string? language) = answer(audio, options!);
        return new Transcription(text, language, [], new TranscriptionStats(audio.Duration, default, default, default, default, 0, 1, 1));
    }

    public IAsyncEnumerable<TranscriptSegment> TranscribeStream(IAsyncEnumerable<AudioData> chunks, TranscriptionOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public void Dispose() => Disposed = true;
}

/// <summary>16-bit PCM for scripted microphones.</summary>
internal static class Pcm16
{
    /// <summary>Mono floats as little-endian 16-bit PCM bytes.</summary>
    public static byte[] FromFloats(ReadOnlySpan<float> samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * 32767f));
        }

        return bytes;
    }
}
