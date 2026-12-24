using Maswadda.Application.Ports;

namespace Maswadda.Application.Voice;

/// <summary>
/// The flashcard quiz's <see cref="IVoiceInput"/> over the app's one voice input service (microphone → live cleanup →
/// Idrak's live transcription with a local Whisper model): a spoken answer is a voice session whose text comes back on Stop. The listening
/// indicator follows the session like any other.
/// </summary>
public sealed class VoiceServiceStudyInput : IVoiceInput
{
    private readonly IVoiceInputService _voice;
    private IVoiceSession? _session;

    public VoiceServiceStudyInput(IVoiceInputService voice)
    {
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
    }

    public bool IsListening => _session is { State: VoiceSessionState.Listening };

    public VoiceInputAvailability CheckAvailability()
    {
        VoiceReadiness readiness = _voice.CheckReadiness();
        return readiness.CanRun
            ? new VoiceInputAvailability(true, "Click the microphone, say your answer, then click Stop.")
            : new VoiceInputAvailability(false, $"Voice answers can't run: {readiness.Describe()} You can type your answer instead.");
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsListening)
        {
            return Task.CompletedTask;
        }

        AiResult<IVoiceSession> started = _voice.Start(new VoiceSessionOptions(
            VoiceSessionPurpose.Dictation,
            PartialTranscripts: false,
            TargetName: "Quiz answer"));
        if (!started.IsSuccess || started.Value is null)
        {
            throw new InvalidOperationException(started.Message ?? "Voice input could not start.");
        }

        _session = started.Value;
        return Task.CompletedTask;
    }

    public async Task<AiResult<string>> StopAndTranscribeAsync(CancellationToken ct = default)
    {
        IVoiceSession? session = Interlocked.Exchange(ref _session, null);
        if (session is null)
        {
            return AiResult<string>.Fail("Not listening.");
        }

        VoiceSessionResult result = await session.StopAsync().WaitAsync(ct).ConfigureAwait(false);
        return result.HasText
            ? AiResult<string>.Ok(result.Text.Trim())
            : AiResult<string>.Fail(result.Message ?? "No speech was heard. Try again closer to the microphone, or type your answer.");
    }

    public Task CancelAsync()
    {
        Interlocked.Exchange(ref _session, null)?.Cancel();
        return Task.CompletedTask;
    }
}
