using System.Threading.Channels;
using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>The live transcription adapter over Idrak's real LiveTranscriber, with a scripted recognizer in Whisper's place.</summary>
[Trait("Category", "Voice")]
public sealed class IdrakLiveTranscriberTests
{
    private const int Rate = 16_000;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task GivesPhrasesInOrder_WithTimesAndDetectedLanguage_AndCarriesThePrompt()
    {
        var recognizer = new ScriptedRecognizer((audio, _) => audio.Samples.Max() > 0.4f ? ("مرحبا بكم", "ar") : ("hello there", "en"));
        Channel<byte[]> sound = Sound((0.5, 0), (1.0, 0.3), (1.0, 0), (1.0, 0.6), (1.0, 0));
        sound.Writer.Complete();

        List<LiveTranscriptionUpdate> phrases = [.. (await ReadAllAsync(recognizer, sound, VoiceLanguage.Auto)).Where(u => u.Ended)];

        Assert.Equal(["hello there", "مرحبا بكم"], phrases.Select(p => p.Text));
        Assert.Equal(["en", "ar"], phrases.Select(p => p.Language));
        Assert.InRange(phrases[0].StartSeconds, 0.1, 0.5);
        Assert.InRange(phrases[1].StartSeconds, 2.1, 2.5);
        Assert.True(phrases[0].EndSeconds <= phrases[1].StartSeconds);
        Assert.Null(recognizer.Requests[0].Prompt);
        Assert.Equal("hello there", recognizer.Requests[^1].Prompt); // Idrak's prompt carried between segments
        Assert.False(recognizer.Disposed);                           // the lease owns the model
    }

    [Fact]
    public async Task PartialText_IsTheSettledWordsAndTheChangingOnes()
    {
        string[] heard = ["one too", "one two tree", "one two three four"];
        int call = 0;
        var recognizer = new ScriptedRecognizer((_, _) => (heard[Math.Min(call++, heard.Length - 1)], "en"));
        Channel<byte[]> sound = Sound((1.1, 0.3));
        await using IAsyncEnumerator<LiveTranscriptionUpdate> updates = Read(recognizer, sound, VoiceLanguage.English).GetAsyncEnumerator();

        // Each second of speech is read once the update before it was taken, as a live microphone would deliver it.
        for (int i = 0; i < heard.Length; i++)
        {
            Assert.True(await updates.MoveNextAsync().AsTask().WaitAsync(Limit));
            Assert.Equal(heard[i], updates.Current.Text);
            Assert.False(updates.Current.Ended);
            if (i < heard.Length - 1)
            {
                Write(sound, (1.1, 0.3));
            }
        }

        // Ending the sound keeps the last words.
        Write(sound, (0.2, 0.3));
        sound.Writer.Complete();
        Assert.True(await updates.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.True(updates.Current.Ended);
        Assert.Equal("one two three four", updates.Current.Text);
        Assert.False(await updates.MoveNextAsync().AsTask().WaitAsync(Limit));
    }

    [Fact]
    public async Task Cancel_StopsAtOnce_WithoutTheLastPhrase()
    {
        var recognizer = new ScriptedRecognizer((_, _) => ("hello", "en"));
        Channel<byte[]> sound = Sound((0.8, 0.3)); // under a step: not read yet, and the microphone stays open
        using var cancel = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveTranscriptionUpdate> updates = Read(recognizer, sound, VoiceLanguage.Auto, cancel.Token).GetAsyncEnumerator();
        Task<bool> next = updates.MoveNextAsync().AsTask();

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Limit));
        Assert.Empty(recognizer.Requests);
    }

    [Fact]
    public async Task UsesTheChosenLanguage_AndItsArabicPrompt_AndSaysWhenTheModelLacksIt()
    {
        var recognizer = new ScriptedRecognizer((_, _) => ("نعم", null));
        Channel<byte[]> sound = Sound((0.6, 0.3));
        sound.Writer.Complete();

        LiveTranscriptionUpdate phrase = Assert.Single(await ReadAllAsync(recognizer, sound, VoiceLanguage.Arabic));

        TranscriptionOptions request = Assert.Single(recognizer.Requests);
        Assert.Equal("ar", request.Language);
        Assert.Contains("العربية", request.Prompt);
        Assert.Equal("ar", phrase.Language);

        var english = new ScriptedRecognizer((_, _) => ("yes", "en")) { Languages = new HashSet<string> { "en" } };
        LiveTranscriptionException refused = await Assert.ThrowsAsync<LiveTranscriptionException>(() => ReadAllAsync(english, sound, VoiceLanguage.Arabic));
        Assert.Contains("cannot transcribe Arabic", refused.Message);
    }

    private static IAsyncEnumerable<LiveTranscriptionUpdate> Read(ISpeechRecognizer recognizer, Channel<byte[]> sound, VoiceLanguage language, CancellationToken ct = default) =>
        IdrakLiveTranscriber.TranscribeAsync(recognizer, "test", sound.Reader.ReadAllAsync(CancellationToken.None), Rate, 1, language, ct);

    private static async Task<List<LiveTranscriptionUpdate>> ReadAllAsync(ISpeechRecognizer recognizer, Channel<byte[]> sound, VoiceLanguage language)
    {
        using var limit = new CancellationTokenSource(Limit);
        var updates = new List<LiveTranscriptionUpdate>();
        await foreach (LiveTranscriptionUpdate update in Read(recognizer, sound, language, limit.Token))
        {
            updates.Add(update);
        }

        return updates;
    }

    private static Channel<byte[]> Sound(params (double Seconds, double Amplitude)[] parts)
    {
        var sound = Channel.CreateUnbounded<byte[]>();
        Write(sound, parts);
        return sound;
    }

    private static void Write(Channel<byte[]> sound, params (double Seconds, double Amplitude)[] parts)
    {
        foreach ((double seconds, double amplitude) in parts)
        {
            float[] samples = [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * 220 * i / Rate)))];
            foreach (float[] block in samples.Chunk(Rate / 20))
            {
                sound.Writer.TryWrite(Pcm16.FromFloats(block));
            }
        }
    }
}
