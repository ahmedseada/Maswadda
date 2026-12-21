using Idrak.Audio.Abstractions;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak audio transcription service using <c>Idrak.Audio</c> WAV/FLAC/MP3 decoding
/// and <c>Idrak.Audio.Plugins</c> Whisper recognition, tuned for Arabic when RTL is enabled.
/// </summary>
public sealed class IdrakAudioTranscriptionService : IAudioTranscriptionPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakAudioTranscriptionService> _logger;

    public IdrakAudioTranscriptionService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakAudioTranscriptionService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            return AiResult<string>.Fail($"Audio file not found: '{audioFilePath}'.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableVoiceTranscription)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? whisperModel = _modelLocator.FindWhisperModel();
        if (whisperModel is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local Whisper model found)");
        }

        string fileName = Path.GetFileName(audioFilePath);
        using IOperationHandle op = _operations.Begin("Idrak Whisper Transcription", fileName, 5);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<string>.Fail($"Unsupported audio format for '{fileName}'. Supported: {string.Join(", ", AudioCodecs.Extensions)}.");
            }

            op.Report(15, $"Decoding {fileName}");
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioFilePath), ct).ConfigureAwait(false);

            op.Report(30, $"Loading {whisperModel.Name}");
            ISpeechRecognizer recognizer = await _modelHost.GetOrLoadSpeechAsync(whisperModel.Path, ct).ConfigureAwait(false);

            bool preferArabic = settings.DefaultRtlText && recognizer.Languages.Contains("ar");
            var options = new TranscriptionOptions
            {
                Language = preferArabic ? "ar" : null,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu,
                Prompt = preferArabic ? "تفريغ صوتي باللغة العربية." : null
            };

            var progress = new Progress<TranscriptionProgress>(p =>
            {
                double pct = p.Segments > 0
                    ? 35.0 + 60.0 * Math.Clamp((double)p.Segment / p.Segments, 0.0, 1.0)
                    : 50.0;
                op.Report(pct, $"{p.Stage} ({p.Segment}/{Math.Max(1, p.Segments)})");
            });

            Transcription result = await Task.Run(
                () => recognizer.Transcribe(audio, options, progress, ct),
                ct).ConfigureAwait(false);

            string text = result.Text.Trim();
            op.Complete($"Transcribed ({result.Language ?? "auto"})");
            return string.IsNullOrWhiteSpace(text)
                ? AiResult<string>.Fail("Whisper transcription produced no speech text.")
                : AiResult<string>.Ok(text);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Transcription cancelled");
            return AiResult<string>.Fail("Audio transcription was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak TranscribeAsync failed for {AudioPath}.", audioFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Audio transcription failed: {ex.Message}");
        }
    }
}
