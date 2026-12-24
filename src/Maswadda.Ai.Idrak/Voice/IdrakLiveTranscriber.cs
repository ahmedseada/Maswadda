using System.Runtime.CompilerServices;
using Idrak.Abstraction;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// Voice input's live transcription through Idrak's <see cref="LiveTranscriber"/>, with the user's
/// update interval and pause (<see cref="Options"/>): Idrak finds the pauses, decides when to read the sound again, which words are
/// settled, and what text the next phrase is prompted with. This leases the tier's Whisper model for the whole session,
/// hands the microphone's blocks over as <see cref="AudioData"/> and maps the updates and the errors. Speech never leaves
/// the machine.
/// </summary>
/// <remarks>
/// Uses the live-dictation readiness gate (tier, RAM/VRAM fit, missing model with its download size), QUIETLY: no
/// operation entry, because the listening indicator already shows the session.
/// </remarks>
public sealed class IdrakLiveTranscriber : IdrakAiServiceBase, ILiveTranscriptionPort
{
    private const string ArabicPrompt = "تفريغ صوتي باللغة العربية.";

    public IdrakLiveTranscriber(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public VoiceReadiness CheckReadiness() => Check(out _);

    /// <inheritdoc />
    public async IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        VoiceLanguage language,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pcm16Blocks);
        VoiceReadiness readiness = Check(out DiscoveredIdrakModel? model);
        if (!readiness.CanRun || model is null)
        {
            throw new LiveTranscriptionException(readiness.Describe());
        }

        await using IAsyncEnumerator<LiveTranscriptionUpdate> updates =
            LeaseAndTranscribeAsync(model, Settings, pcm16Blocks, sampleRate, channels, language, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            bool more;
            try
            {
                more = await updates.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not LiveTranscriptionException)
            {
                Logger.LogWarning(ex, "Live transcription failed with {Model}.", model.Name);
                throw new LiveTranscriptionException($"Speech recognition failed: {ex.Message}", ex);
            }

            if (!more)
            {
                yield break;
            }

            yield return updates.Current;
        }
    }

    /// <summary>Maps Idrak's live transcription of the blocks by <paramref name="recognizer"/> (which stays the caller's).</summary>
    public static async IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(
        ISpeechRecognizer recognizer,
        string modelName,
        AppSettings settings,
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        VoiceLanguage language,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(pcm16Blocks);
        string? code = language switch
        {
            VoiceLanguage.Arabic => "ar",
            VoiceLanguage.English => "en",
            _ => null
        };

        if (code is not null && !recognizer.Languages.Contains(code))
        {
            throw new LiveTranscriptionException(
                $"The installed speech model ({modelName}) cannot transcribe {(code == "ar" ? "Arabic" : "English")}. Choose Auto, or install the multilingual whisper-tiny or whisper-base.");
        }

        var listener = new LanguageListener(recognizer);
        string settled = string.Empty;
        double start = 0;
        await foreach (LiveTranscript update in LiveTranscriber
            .TranscribeAsync(listener, AsAudio(pcm16Blocks, sampleRate, channels, ct), Options(settings, code, recognizer.Device.IsGpu), ct)
            .ConfigureAwait(false))
        {
            if (update.Start != start)
            {
                // A new segment; Idrak sends no update for one that ended without text.
                start = update.Start;
                settled = string.Empty;
            }

            settled = Join(settled, update.Committed);
            yield return new LiveTranscriptionUpdate(
                update.Segment ?? Join(settled, update.Tentative),
                update.SegmentEnded,
                update.Start,
                update.End,
                listener.Language ?? code);
        }
    }

    /// <summary>The user's update interval and pause, and how Maswadda transcribes; the rest is Idrak's default.</summary>
    public static LiveTranscriptionOptions Options(AppSettings settings, string? languageCode, bool onGpu)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new LiveTranscriptionOptions
        {
            StepSeconds = Math.Clamp(settings.LiveDictationStepSeconds, 0.3, 5.0),
            SilenceSeconds = Math.Clamp(settings.LiveDictationSilenceSeconds, 0.3, 5.0),
            MinSpeechSeconds = 0.2, // a spoken "No" has about 0.26 s of loud sound, under Idrak's default of 0.3
            Transcription = new TranscriptionOptions
            {
                Language = languageCode,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = onGpu,
                Prompt = languageCode == "ar" ? ArabicPrompt : null
            }
        };
    }

    private async IAsyncEnumerable<LiveTranscriptionUpdate> LeaseAndTranscribeAsync(
        DiscoveredIdrakModel model,
        AppSettings settings,
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        VoiceLanguage language,
        [EnumeratorCancellation] CancellationToken ct)
    {
        IdrakPluginBootstrapper.EnsureRegistered(Logger);
        using ModelLease<ISpeechRecognizer> lease = await Ai.Host.LeaseSpeechAsync(model.Path, ct).ConfigureAwait(false);
        await foreach (LiveTranscriptionUpdate update in TranscribeAsync(lease.Model, model.Name, settings, pcm16Blocks, sampleRate, channels, language, ct).ConfigureAwait(false))
        {
            yield return update;
        }
    }

    private static async IAsyncEnumerable<AudioData> AsAudio(
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (byte[] block in pcm16Blocks.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return new AudioData(block, channels, sampleRate);
        }
    }

    private static string Join(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : $"{first} {second}";

    private VoiceReadiness Check(out DiscoveredIdrakModel? model)
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.LiveDictation);
        model = readiness.CanRun ? Ai.Readiness.ResolveModel(AiFeatureId.LiveDictation) : null;
        if (!readiness.CanRun || model is null)
        {
            return VoiceReadiness.Blocked(readiness.Message, readiness.Fix is { } fix ? $"{fix.Label}." : null);
        }

        return VoiceReadiness.Ready($"Speech is transcribed on this machine with {model.Name}.");
    }

    /// <summary>
    /// The leased recognizer, remembering the language it last reported: <see cref="LiveTranscript"/> does not carry it.
    /// </summary>
    private sealed class LanguageListener(ISpeechRecognizer inner) : ISpeechRecognizer
    {
        public string? Language { get; private set; }

        public Device Device => inner.Device;

        public IReadOnlySet<string> Languages => inner.Languages;

        public Transcription Transcribe(AudioData audio, TranscriptionOptions? options = null, IProgress<TranscriptionProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Transcription result = inner.Transcribe(audio, options, progress, cancellationToken);
            Language = result.Language;
            return result;
        }

        public IAsyncEnumerable<TranscriptSegment> TranscribeStream(IAsyncEnumerable<AudioData> chunks, TranscriptionOptions? options = null, CancellationToken cancellationToken = default) =>
            inner.TranscribeStream(chunks, options, cancellationToken);

        public void Dispose()
        {
            // The lease owns the model.
        }
    }
}
