using Maswadda.Application.Study;

namespace Maswadda.Application.Ports;

// Ports of the voice experiences (agent M2): the narrated board tour (S-B7) and the oral flashcard quiz (L4.13).
// TTS, transcription and chat go through the existing ports (ISpatialAudioWorkflowPort.SynthesizeSpeechAsync,
// IAudioTranscriptionPort, IAiTextAssistant); these add what had no port yet.

/// <summary>Sentence vectors from the local multilingual embedding model.</summary>
/// <param name="Vectors">One vector per input text, in order.</param>
/// <param name="ModelName">The model that made them.</param>
public sealed record TextEmbeddings(IReadOnlyList<float[]> Vectors, string ModelName);

/// <summary>
/// Embeds short texts with the local multilingual sentence encoder (paraphrase-multilingual-MiniLM-L12-v2), e.g. to
/// compare a spoken answer with the expected one. NotConfigured when no embedding model can run here.
/// </summary>
// WAVE2-MERGE: E1 (AI core) and K1 (embedding canvas) need the same capability; keep ONE embed port on main and point
// this one at it (E1's IdrakHybridSearchService already wraps the encoder in a LeasingEmbedder).
public interface ITextEmbeddingPort
{
    Task<AiResult<TextEmbeddings>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
}

/// <summary>Whether voice input can listen now, and why not.</summary>
public sealed record VoiceInputAvailability(bool CanListen, string Message);

/// <summary>
/// Minimal voice input the quiz answers with: start listening, then stop and get the words. The quiz always offers
/// typing as well.
/// </summary>
// WAVE2-MERGE: bind to M1's voice service (mic → live cleanup → VAD → transcription port, push-to-talk, listening
// indicator). Replace the RecorderVoiceInput registration with an adapter over M1's shared service; the quiz only
// depends on this interface.
public interface IVoiceInput
{
    bool IsListening { get; }

    VoiceInputAvailability CheckAvailability();

    /// <summary>Starts capturing from the default microphone.</summary>
    Task StartAsync(CancellationToken ct = default);

    /// <summary>Stops capturing and returns the transcribed words.</summary>
    Task<AiResult<string>> StopAndTranscribeAsync(CancellationToken ct = default);

    /// <summary>Stops capturing and discards the audio.</summary>
    Task CancelAsync();
}

/// <summary>The AI pieces the voice experiences use.</summary>
public enum VoiceStudyCapability
{
    /// <summary>Arabic voice (facebook/mms-tts-ara).</summary>
    ReadAloudArabic = 0,

    /// <summary>English voice (facebook/mms-tts-eng).</summary>
    ReadAloudEnglish = 1,

    /// <summary>Speech recognition for spoken answers (whisper tiny/base).</summary>
    SpeechRecognition = 2,

    /// <summary>Meaning similarity of answers (multilingual MiniLM).</summary>
    AnswerMeaning = 3,

    /// <summary>Questions for cards without Q/A structure, and one-line summaries of long cards (tiny chat model).</summary>
    QuestionWriter = 4,

    /// <summary>The optional AI judge of answers (chat model; offered at the Standard tier).</summary>
    AnswerJudge = 5
}

/// <summary>"Can run / can't run on this machine" for one capability, with the fix.</summary>
/// <param name="Capability">What was checked.</param>
/// <param name="CanRun">Whether it can run here now.</param>
/// <param name="Label">Short name for chips ("Arabic voice").</param>
/// <param name="Message">One sentence: what runs it (model, size, memory needed vs available) or why it can't.</param>
/// <param name="Fix">What to do when it can't run (download, switch tier, use the fallback), or null.</param>
public sealed record CapabilityReadiness(
    VoiceStudyCapability Capability,
    bool CanRun,
    string Label,
    string Message,
    string? Fix = null)
{
    /// <summary>The message and the fix as one tooltip.</summary>
    public string Tooltip => Fix is null ? Message : $"{Message} {Fix}";
}

/// <summary>Checks which voice-experience capabilities can run on this machine.</summary>
// WAVE2-MERGE: E1's AiReadiness.Check(AiFeatureId.…) is the shared "can run" check; once it is on main, implement this
// port over it (TextToSpeech, SpeechRecognition, Embedding, Chat at Tiny / Standard tier).
public interface IVoiceStudyReadinessPort
{
    CapabilityReadiness Check(VoiceStudyCapability capability);

    IReadOnlyList<CapabilityReadiness> CheckAll() =>
        Enum.GetValues<VoiceStudyCapability>().Select(Check).ToList();
}

/// <summary>Persists flashcards and their spaced-repetition state across pads.</summary>
public interface IFlashcardStore
{
    Task<IReadOnlyList<StudyFlashcard>> GetByBoardAsync(Guid boardId, CancellationToken ct = default);

    Task<IReadOnlyList<StudyFlashcard>> GetByItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default);

    /// <summary>Cards due at or before <paramref name="dueBefore"/> (new cards included) across every pad, oldest first.</summary>
    Task<IReadOnlyList<StudyFlashcard>> GetDueAsync(DateTimeOffset dueBefore, int limit = 200, CancellationToken ct = default);

    /// <summary>Inserts new cards and updates the question/answer of existing keys; review state is kept.</summary>
    Task UpsertAsync(IReadOnlyList<Flashcard> cards, CancellationToken ct = default);

    Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);

    Task SaveStateAsync(string key, FlashcardReviewState state, CancellationToken ct = default);

    /// <summary>Every card's review state, for one pad or (null) all pads.</summary>
    Task<IReadOnlyList<FlashcardReviewState>> GetStatesAsync(Guid? boardId, CancellationToken ct = default);
}
