using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Media;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// The default <see cref="ISpeechClipTranscriptionPort"/>: writes each phrase to a temporary 16-bit WAV under the app's
/// data folder and transcribes it through the existing file-based <see cref="IAudioTranscriptionPort"/>, then deletes the
/// file. It cannot pass the language (the port follows the right-to-left setting). Maswadda.Ai.Idrak replaces it with an
/// in-memory, language-aware Whisper transcriber.
/// </summary>
public sealed class TranscriptionPortClipTranscriber : ISpeechClipTranscriptionPort
{
    private readonly IAudioTranscriptionPort _transcription;
    private readonly ISettingsService _settings;
    private readonly MaswaddaStorageOptions _storage;
    private readonly ILogger<TranscriptionPortClipTranscriber> _logger;

    public TranscriptionPortClipTranscriber(
        IAudioTranscriptionPort transcription,
        ISettingsService settings,
        MaswaddaStorageOptions storage,
        ILogger<TranscriptionPortClipTranscriber> logger)
    {
        _transcription = transcription ?? throw new ArgumentNullException(nameof(transcription));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public VoiceReadiness CheckReadiness()
    {
        AppSettings settings = _settings.Current;
        if (!settings.EnableAiFeatures)
        {
            return VoiceReadiness.Blocked("Voice input needs the local AI features, which are off.", "Turn on AI in Settings → AI & Models.");
        }

        return settings.EnableVoiceTranscription
            ? VoiceReadiness.Ready("Speech is transcribed by the installed transcription service, on this machine.")
            : VoiceReadiness.Blocked("Voice transcription is switched off.", "Turn on Voice Transcription in Settings → AI & Models.");
    }

    /// <inheritdoc />
    public async Task<AiResult<SpeechClipTranscript>> TranscribeAsync(SpeechClip clip, VoiceLanguage language, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.Samples.Length == 0)
        {
            return AiResult<SpeechClipTranscript>.Fail("The clip is empty.");
        }

        string folder = Path.Combine(_storage.DataDirectory, "Temp", "Voice");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"phrase-{Guid.NewGuid():N}.wav");
        try
        {
            byte[] pcm = Pcm16.FromFloats(clip.Samples);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.WriteAsync(WavHeaderHelper.CreateHeader((uint)pcm.Length, clip.SampleRate, 1, 16), ct).ConfigureAwait(false);
                await file.WriteAsync(pcm, ct).ConfigureAwait(false);
            }

            AiResult<string> text = await _transcription.TranscribeAsync(path, ct).ConfigureAwait(false);
            return text.IsSuccess
                ? AiResult<SpeechClipTranscript>.Ok(new SpeechClipTranscript(text.Value!, null))
                : new AiResult<SpeechClipTranscript>(text.Status, null, text.Message);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Could not delete temporary voice clip {Path}.", path);
            }
        }
    }
}
