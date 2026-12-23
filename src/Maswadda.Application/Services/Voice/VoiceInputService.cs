using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// The app's single voice input pipeline (see <see cref="IVoiceInputService"/>): it checks that voice can run, opens the
/// microphone, adds G's live cleanup when "Clean microphone audio" is on, and hands the stream to a
/// <see cref="VoiceSession"/> that meters, detects pauses and transcribes. One session at a time.
/// </summary>
public sealed class VoiceInputService : IVoiceInputService
{
    private readonly IMicrophoneCapturePort _microphone;
    private readonly ISpeechClipTranscriptionPort _transcriber;
    private readonly ILiveAudioCleanupPort _cleanup;
    private readonly ISettingsService _settings;
    private readonly ILogger<VoiceInputService> _logger;
    private readonly Lock _gate = new();
    private VoiceSession? _active;

    public VoiceInputService(
        IMicrophoneCapturePort microphone,
        ISpeechClipTranscriptionPort transcriber,
        ILiveAudioCleanupPort cleanup,
        ISettingsService settings,
        ILogger<VoiceInputService> logger)
    {
        _microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IVoiceSession? ActiveSession
    {
        get
        {
            lock (_gate)
            {
                return _active is { IsEnded: false } ? _active : null;
            }
        }
    }

    /// <inheritdoc />
    public event Action<IVoiceSession>? SessionStarted;

    /// <inheritdoc />
    public VoiceReadiness CheckReadiness()
    {
        MicrophoneAvailability mic = _microphone.CheckAvailability();
        if (!mic.IsAvailable)
        {
            return VoiceReadiness.Blocked(
                mic.Reason ?? "No microphone was found.",
                "Connect a microphone and allow desktop apps to use it (Windows Settings → Privacy & security → Microphone).");
        }

        return _transcriber.CheckReadiness();
    }

    /// <inheritdoc />
    public AiResult<IVoiceSession> Start(VoiceSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            if (_active is { IsEnded: false } running)
            {
                return AiResult<IVoiceSession>.Fail(
                    $"Voice input is already listening ({VoiceText.Purpose(running.Options.Purpose)}). Stop it first.");
            }
        }

        VoiceReadiness readiness = CheckReadiness();
        if (!readiness.CanRun)
        {
            return new AiResult<IVoiceSession>(AiCapabilityStatus.NotConfigured, null, readiness.Describe());
        }

        AppSettings settings = _settings.Current;
        IMicrophoneStream stream;
        try
        {
            stream = _microphone.Open(MicrophoneCaptureOptions.Speech);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or IOException)
        {
            _logger.LogWarning(ex, "Could not open the microphone for voice input.");
            return new AiResult<IVoiceSession>(
                AiCapabilityStatus.NotConfigured,
                null,
                $"The microphone could not be opened: {ex.Message} Check that it is connected and not blocked in Windows privacy settings.");
        }

        IPcmBlockProcessor? cleaner = null;
        if (settings.LiveMicCleanup)
        {
            string? chain = string.IsNullOrWhiteSpace(settings.LiveMicCleanupChain) ? null : settings.LiveMicCleanupChain;
            AiResult<IPcmBlockProcessor> opened = _cleanup.Open(stream.SampleRate, stream.Channels, chain);
            if (opened.IsSuccess)
            {
                cleaner = opened.Value;
            }
            else
            {
                _logger.LogInformation("Voice input runs without live cleanup: {Reason}", opened.Message);
            }
        }

        VoiceLanguage language = options.Language ?? settings.VoiceLanguage;
        var session = new VoiceSession(options, language, stream, cleaner, _transcriber, VoiceSessionTuning.From(settings), _logger);
        lock (_gate)
        {
            _active = session;
        }

        session.Begin();
        _logger.LogInformation(
            "Voice input started ({Purpose}, {Language}, {Rate} Hz{Cleanup}).",
            options.Purpose,
            language,
            stream.SampleRate,
            cleaner is null ? string.Empty : $", cleanup {cleaner.Chain}");
        try
        {
            SessionStarted?.Invoke(session);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A voice SessionStarted handler failed.");
        }

        return AiResult<IVoiceSession>.Ok(session);
    }
}

/// <summary>Pause and preview timing for a voice session, read from the settings L2.14 already had.</summary>
public sealed record VoiceSessionTuning(double PauseSeconds, double PartialIntervalSeconds)
{
    public static VoiceSessionTuning Default { get; } = new(1.0, 1.0);

    public static VoiceSessionTuning From(AppSettings settings) =>
        new(Math.Clamp(settings.LiveDictationSilenceSeconds, 0.3, 5.0), Math.Clamp(settings.LiveDictationStepSeconds, 0.3, 5.0));
}

/// <summary>Plain words for voice states, shared by messages and the indicator.</summary>
public static class VoiceText
{
    public static string Purpose(VoiceSessionPurpose purpose) => purpose switch
    {
        VoiceSessionPurpose.Dictation => "dictation",
        VoiceSessionPurpose.Command => "voice command",
        VoiceSessionPurpose.Confirmation => "confirmation",
        VoiceSessionPurpose.LiveCards => "live dictation to cards",
        _ => "voice input"
    };

    public static string Language(VoiceLanguage language) => language switch
    {
        VoiceLanguage.Arabic => "العربية",
        VoiceLanguage.English => "English",
        _ => "Auto"
    };
}
