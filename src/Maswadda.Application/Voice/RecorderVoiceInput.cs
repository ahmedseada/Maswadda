using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Voice;

/// <summary>
/// Interim <see cref="IVoiceInput"/>: records the microphone to a temporary WAV with the voice-note recorder, then
/// transcribes it with the local Whisper port and deletes the file.
/// </summary>
// WAVE2-MERGE: bind to M1's voice service. This class is a stop-gap until M1's shared voice input service is on main;
// register an adapter over M1's service as IVoiceInput instead and delete this class.
public sealed class RecorderVoiceInput : IVoiceInput
{
    private readonly IAudioRecorderPort _recorder;
    private readonly IAudioTranscriptionPort _transcription;
    private readonly IVoiceStudyReadinessPort? _readiness;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _currentPath;

    public RecorderVoiceInput(
        IAudioRecorderPort recorder,
        IAudioTranscriptionPort transcription,
        IVoiceStudyReadinessPort? readiness = null,
        ILogger<RecorderVoiceInput>? logger = null)
    {
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _transcription = transcription ?? throw new ArgumentNullException(nameof(transcription));
        _readiness = readiness;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public bool IsListening => _currentPath is not null;

    public VoiceInputAvailability CheckAvailability()
    {
        if (_recorder.IsRecording && _currentPath is null)
        {
            return new VoiceInputAvailability(false, "The microphone is busy recording a voice note. Stop that recording first, or type your answer.");
        }

        CapabilityReadiness? speech = _readiness?.Check(VoiceStudyCapability.SpeechRecognition);
        return speech is { CanRun: false }
            ? new VoiceInputAvailability(false, $"Voice answers can't run: {speech.Tooltip} You can type your answer instead.")
            : new VoiceInputAvailability(true, speech?.Message ?? "Click the microphone, say your answer, then click Stop.");
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_currentPath is not null)
            {
                return;
            }

            string folder = Path.Combine(Path.GetTempPath(), "Maswadda", "voice-answers");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"{Guid.NewGuid():N}.wav");
            await _recorder.StartRecordingAsync(path, ct).ConfigureAwait(false);
            _currentPath = path;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AiResult<string>> StopAndTranscribeAsync(CancellationToken ct = default)
    {
        string? path;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            path = _currentPath;
            _currentPath = null;
            if (path is null)
            {
                return AiResult<string>.Fail("Not listening.");
            }

            await _recorder.StopRecordingAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            AiResult<string> text = await _transcription.TranscribeAsync(path, ct).ConfigureAwait(false);
            return text.IsSuccess && string.IsNullOrWhiteSpace(text.Value)
                ? AiResult<string>.Fail("No speech was heard. Try again closer to the microphone, or type your answer.")
                : text;
        }
        finally
        {
            TryDelete(path);
        }
    }

    public async Task CancelAsync()
    {
        string? path;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            path = _currentPath;
            _currentPath = null;
            if (path is not null)
            {
                await _recorder.StopRecordingAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Stopping the answer recording failed.");
            path = null;
        }
        finally
        {
            _gate.Release();
        }

        if (path is not null)
        {
            TryDelete(path);
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the temporary answer recording {Path}.", path);
        }
    }
}
