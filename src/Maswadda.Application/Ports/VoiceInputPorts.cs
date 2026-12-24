using System.Threading.Channels;
using Maswadda.Application.Models;
using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Ports;

// Voice input (M1): ONE pipeline for every spoken input in the app:
//   microphone (IMicrophoneCapturePort) → live cleanup (ILiveAudioCleanupPort, S-B2) → level meter (AudioLevelMeter)
//   → live transcription (ILiveTranscriptionPort: Idrak's LiveTranscriber with a local Whisper tiny/base model, which
//   finds the pauses, the partial text and the phrases).
// Dictation into text fields, voice commands, spoken confirmations and L2.14 live dictation → cards all run on it
// through IVoiceInputService. Speech stays on this machine: nothing is uploaded.

/// <summary>Whether a microphone can be opened, and why not.</summary>
public sealed record MicrophoneAvailability(bool IsAvailable, int DeviceCount, string? Reason = null)
{
    public static MicrophoneAvailability Unavailable(string reason) => new(false, 0, reason);
}

/// <summary>The format a microphone is opened with (16 kHz mono suits Whisper; the device may give another rate).</summary>
public sealed record MicrophoneCaptureOptions(int SampleRate = 16_000, int Channels = 1, int BlockMilliseconds = 50)
{
    public static MicrophoneCaptureOptions Speech { get; } = new();
}

/// <summary>An open microphone delivering little-endian 16-bit PCM blocks. Dispose it to close the device.</summary>
public interface IMicrophoneStream : IDisposable
{
    /// <summary>The rate the device actually delivers (it may differ from the requested one).</summary>
    int SampleRate { get; }

    int Channels { get; }

    /// <summary>Captured blocks; completes when the stream is disposed, or with an error when the device fails.</summary>
    ChannelReader<byte[]> Blocks { get; }
}

/// <summary>Opens the microphone for streaming capture (the voice input pipeline's source).</summary>
public interface IMicrophoneCapturePort
{
    MicrophoneAvailability CheckAvailability();

    /// <summary>The names of the connected microphones (the default entry not included); empty when none can be used.</summary>
    IReadOnlyList<string> GetMicrophoneNames();

    /// <summary>Opens the microphone chosen in Settings, or the default one (telling the user) when it is missing; throws <see cref="InvalidOperationException"/> with a plain reason when it cannot.</summary>
    IMicrophoneStream Open(MicrophoneCaptureOptions options);
}

/// <summary>Whether a voice feature can run on this machine and, when not, the reason and the fix.</summary>
/// <param name="CanRun">True when it can run now.</param>
/// <param name="Message">What is ready (for example the model and device) or what is missing.</param>
/// <param name="Fix">How to make it run (switch on a setting, download a model, connect a microphone), or null.</param>
public sealed record VoiceReadiness(bool CanRun, string Message, string? Fix = null)
{
    public static VoiceReadiness Ready(string message) => new(true, message);

    public static VoiceReadiness Blocked(string message, string? fix) => new(false, message, fix);

    /// <summary>The message and the fix as one line, for tooltips and toasts.</summary>
    public string Describe() => string.IsNullOrWhiteSpace(Fix) ? Message : $"{Message} {Fix}";
}

/// <summary>The phrase being spoken as heard so far, or a whole phrase when it ended.</summary>
/// <param name="Text">The phrase so far (settled words, then words that may still change), or its whole text once ended.</param>
/// <param name="Ended">True when the phrase ended with this update.</param>
/// <param name="StartSeconds">From the start of the sound to the start of the phrase.</param>
/// <param name="EndSeconds">From the start of the sound to the end of what was read.</param>
/// <param name="Language">The language heard ("ar", "en"), or null when unknown.</param>
public sealed record LiveTranscriptionUpdate(string Text, bool Ended, double StartSeconds, double EndSeconds, string? Language);

/// <summary>Live transcription cannot run or failed; the message is plain words for the user.</summary>
public sealed class LiveTranscriptionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Transcribes live sound with the local speech model. The implementation (Idrak) finds the phrases: it decides where one
/// starts and ends and which words are settled.
/// </summary>
public interface ILiveTranscriptionPort
{
    /// <summary>Whether transcription can run here (AI and voice switched on, a Whisper model installed).</summary>
    VoiceReadiness CheckReadiness();

    /// <summary>
    /// The updates for <paramref name="pcm16Blocks"/> (little-endian 16-bit PCM, whole frames). Ending the blocks finishes
    /// the last phrase; cancelling stops at once.
    /// </summary>
    /// <exception cref="LiveTranscriptionException">It cannot run, or the model failed.</exception>
    IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        VoiceLanguage language,
        CancellationToken ct = default);
}

/// <summary>What a voice session's text is for (shown in the listening indicator).</summary>
public enum VoiceSessionPurpose
{
    /// <summary>Text is inserted at the caret of the focused field.</summary>
    Dictation = 0,

    /// <summary>The words are matched to an action or planned as a board command.</summary>
    Command = 1,

    /// <summary>A short yes/no answer to a pending command.</summary>
    Confirmation = 2,

    /// <summary>L2.14: each phrase becomes a Text card on the board.</summary>
    LiveCards = 3
}

public enum VoiceSessionState
{
    Listening = 0,
    Finishing = 1,
    Completed = 2,
    Cancelled = 3,
    Failed = 4
}

/// <summary>How a voice session listens.</summary>
/// <param name="Purpose">What the text is for.</param>
/// <param name="Language">The language, or null for the user's setting.</param>
/// <param name="StopAfterFirstPhrase">Finish at the first pause (commands and confirmations in toggle mode).</param>
/// <param name="NoSpeechTimeout">Finish when nothing has been said for this long, or null to wait.</param>
/// <param name="MaxDuration">Finish after this long, or null for no limit.</param>
/// <param name="PartialTranscripts">Report the text of the phrase being spoken as a live preview.</param>
/// <param name="TargetName">What the text goes into, shown in the indicator ("Quick Open", "Card title").</param>
public sealed record VoiceSessionOptions(
    VoiceSessionPurpose Purpose,
    VoiceLanguage? Language = null,
    bool StopAfterFirstPhrase = false,
    TimeSpan? NoSpeechTimeout = null,
    TimeSpan? MaxDuration = null,
    bool PartialTranscripts = true,
    string? TargetName = null);

/// <summary>One transcribed phrase (speech between pauses).</summary>
public sealed record VoicePhrase(int Index, string Text, double StartSeconds, double EndSeconds, string? Language);

public enum VoiceUpdateKind
{
    State = 0,
    Level = 1,
    Partial = 2,
    Phrase = 3,
    Error = 4
}

/// <summary>A change in a voice session, raised on a background thread.</summary>
public sealed record VoiceSessionUpdate(
    VoiceUpdateKind Kind,
    VoiceSessionState State,
    AudioLevelReading? Level = null,
    string? Text = null,
    VoicePhrase? Phrase = null,
    string? Message = null);

/// <summary>How a session ended and everything it heard.</summary>
public sealed record VoiceSessionResult(VoiceSessionState State, string Text, IReadOnlyList<VoicePhrase> Phrases, string? Message = null)
{
    public bool HasText => State == VoiceSessionState.Completed && !string.IsNullOrWhiteSpace(Text);
}

/// <summary>A running voice session (one at a time: there is one microphone).</summary>
public interface IVoiceSession
{
    Guid Id { get; }

    VoiceSessionOptions Options { get; }

    /// <summary>The language asked for (Auto lets Whisper detect each phrase).</summary>
    VoiceLanguage Language { get; }

    /// <summary>The language Whisper reported for the latest phrase ("ar", "en"), or null.</summary>
    string? DetectedLanguage { get; }

    VoiceSessionState State { get; }

    AudioLevelReading Level { get; }

    /// <summary>The live preview of the phrase being spoken (empty between phrases).</summary>
    string PartialText { get; }

    IReadOnlyList<VoicePhrase> Phrases { get; }

    /// <summary>Raised on a background thread for every change; marshal to the UI before touching controls.</summary>
    event Action<VoiceSessionUpdate>? Updated;

    /// <summary>Completes once the session has ended and every phrase has been transcribed.</summary>
    Task<VoiceSessionResult> Completion { get; }

    /// <summary>Stops listening, transcribes what was heard, and returns the result.</summary>
    Task<VoiceSessionResult> StopAsync();

    /// <summary>Stops at once and discards what was heard.</summary>
    void Cancel();
}

/// <summary>The app's one voice input service: dictation, voice commands and live dictation all start sessions here.</summary>
public interface IVoiceInputService
{
    IVoiceSession? ActiveSession { get; }

    /// <summary>Raised (on the caller's thread) when a session starts, so the listening indicator can follow it.</summary>
    event Action<IVoiceSession>? SessionStarted;

    /// <summary>Whether voice input can run now: a microphone, AI and voice on, a Whisper model.</summary>
    VoiceReadiness CheckReadiness();

    /// <summary>
    /// Opens the microphone and starts listening. Fails with the plain reason and fix when voice input cannot run, or
    /// when another session is already listening.
    /// </summary>
    AiResult<IVoiceSession> Start(VoiceSessionOptions options);
}

/// <summary>
/// The live level of a voice-note recording (one per captured block, about ten a second), for the recorder meter.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: B2 (recorder strip on the second toolbar) subscribes to this on the UI bus to draw the meter, red when
/// <paramref name="IsClipping"/>; "Clean up the microphone while recording" (AppSettings.LiveMicCleanup) applies to voice
/// notes and voice input alike.
/// </remarks>
public sealed record RecordingLevelMessage(double RmsFraction, double PeakFraction, bool IsClipping);
