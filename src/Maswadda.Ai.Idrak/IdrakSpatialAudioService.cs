using System.Runtime.CompilerServices;
using Idrak.Abstraction;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.Vits;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak Level 2 audio workflows (L2.14–L2.19):
/// Live Microphone Streaming Dictation (<see cref="LiveTranscriber"/> + <see cref="WinmmCapture"/>),
/// Silence-Based Long Recording Splitter (<see cref="AudioSplitters"/>),
/// Timestamped Bilingual Whisper Scrubber,
/// Automatic .srt / .vtt Subtitle Generator (<see cref="Subtitles"/>),
/// Arabic &amp; English Neural Text-to-Speech (<see cref="VitsSynthesizer"/> + <see cref="UromanArabicRomanizer"/>),
/// and Word-Level Forced Audio-to-Script Highlighter (<see cref="CtcAlignment"/> / <see cref="SpeechAlignments"/>).
/// </summary>
public sealed class IdrakSpatialAudioService : ISpatialAudioWorkflowPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IVaultStorageService _vault;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakSpatialAudioService> _logger;

    public IdrakSpatialAudioService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IVaultStorageService vault,
        IOperationTracker operations,
        ILogger<IdrakSpatialAudioService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LiveDictationUpdate> StreamLiveDictationAsync(
        IAsyncEnumerable<LiveAudioChunk> audioChunks,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audioChunks);

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableVoiceTranscription)
        {
            yield break;
        }

        DiscoveredIdrakModel? whisperModel = _modelLocator.FindTinyWhisperModel();
        if (whisperModel is null)
        {
            yield break;
        }

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        ISpeechRecognizer recognizer = await _modelHost.GetOrLoadSpeechAsync(whisperModel.Path, ct).ConfigureAwait(false);
        await foreach (LiveDictationUpdate update in StreamWithRecognizerAsync(recognizer, audioChunks, settings, ct).ConfigureAwait(false))
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LiveDictationUpdate> StreamMicrophoneDictationAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableVoiceTranscription)
        {
            yield break;
        }

        DiscoveredIdrakModel? whisperModel = _modelLocator.FindTinyWhisperModel();
        if (whisperModel is null)
        {
            yield break;
        }

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        IAudioCapture capture = AudioCaptures.Find(AudioCaptures.Winmm) ?? AudioCaptures.ForThisMachine();
        if (!capture.IsAvailable(out string reason))
        {
            _logger.LogWarning("Live microphone capture unavailable: {Reason}", reason);
            yield break;
        }

        ISpeechRecognizer recognizer = await _modelHost.GetOrLoadSpeechAsync(whisperModel.Path, ct).ConfigureAwait(false);
        using IAudioInput mic = capture.Open(new AudioCaptureOptions
        {
            SampleRate = 16000,
            Channels = 1,
            BlockSeconds = 0.2
        });

        static async IAsyncEnumerable<LiveAudioChunk> WrapInput(
            IAudioInput input,
            [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (AudioData block in input.ReadAsync(token).ConfigureAwait(false))
            {
                yield return new LiveAudioChunk(block.Samples, block.SampleRate, block.Channels);
            }
        }

        await foreach (LiveDictationUpdate update in StreamWithRecognizerAsync(recognizer, WrapInput(mic, ct), settings, ct).ConfigureAwait(false))
        {
            yield return update;
        }
    }

    /// <summary>
    /// Runs <see cref="LiveTranscriber.TranscribeAsync"/> against any <see cref="ISpeechRecognizer"/> (used in production &amp; tests).
    /// </summary>
    public static async IAsyncEnumerable<LiveDictationUpdate> StreamWithRecognizerAsync(
        ISpeechRecognizer recognizer,
        IAsyncEnumerable<LiveAudioChunk> audioChunks,
        AppSettings settings,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(audioChunks);
        ArgumentNullException.ThrowIfNull(settings);

        bool preferArabic = settings.DefaultRtlText && recognizer.Languages.Contains("ar");
        var options = new LiveTranscriptionOptions
        {
            StepSeconds = Math.Clamp(settings.LiveDictationStepSeconds, 0.3, 5.0),
            SilenceSeconds = Math.Clamp(settings.LiveDictationSilenceSeconds, 0.3, 5.0),
            KeepUp = true,
            Transcription = new TranscriptionOptions
            {
                Language = preferArabic ? "ar" : null,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu
            }
        };

        static async IAsyncEnumerable<AudioData> ToAudioData(
            IAsyncEnumerable<LiveAudioChunk> chunks,
            [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (LiveAudioChunk chunk in chunks.WithCancellation(token).ConfigureAwait(false))
            {
                if (chunk.Samples is { Length: > 0 })
                {
                    yield return new AudioData(chunk.Samples, Math.Max(1, chunk.Channels), Math.Max(8000, chunk.SampleRate));
                }
            }
        }

        await foreach (LiveTranscript update in LiveTranscriber.TranscribeAsync(recognizer, ToAudioData(audioChunks, ct), options, ct).ConfigureAwait(false))
        {
            yield return new LiveDictationUpdate(
                update.Committed,
                update.Tentative,
                update.SegmentEnded,
                update.Segment,
                update.Start,
                update.End);
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(
        Guid boardId,
        string audioFilePath,
        double minSilenceSeconds = 0.6,
        double maxSegmentSeconds = 45.0,
        CancellationToken ct = default)
    {
        if (boardId == Guid.Empty)
        {
            return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail("BoardId cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail($"Audio file not found: '{audioFilePath}'.");
        }

        string fileName = Path.GetFileName(audioFilePath);
        using IOperationHandle op = _operations.Begin("Split Audio by Silence", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail($"Unsupported audio format '{Path.GetExtension(audioFilePath)}'.");
            }

            op.Report(25, "Decoding audio");
            AudioData decoded = await Task.Run(() => AudioCodecs.Decode(audioFilePath), ct).ConfigureAwait(false);

            op.Report(55, "Detecting silence boundaries");
            var splitOptions = new AudioSplitOptions
            {
                MinSilenceSeconds = Math.Clamp(minSilenceSeconds, 0.15, 5.0),
                MinSeconds = 0.25,
                MaxSeconds = Math.Clamp(maxSegmentSeconds, 2.0, 300.0),
                PadSeconds = 0.08
            };

            IReadOnlyList<AudioPiece> pieces = await Task.Run(() =>
            {
                IReadOnlyList<AudioPiece> found = AudioSplitters.Get(AudioSplitters.Silence).Split(decoded, splitOptions);
                if (found.Count <= 1 && decoded.Duration.TotalSeconds > splitOptions.MaxSeconds)
                {
                    found = AudioSplitters.Get(AudioSplitters.Seconds).Split(decoded, splitOptions);
                }

                return found;
            }, ct).ConfigureAwait(false);

            if (pieces.Count == 0)
            {
                op.Complete("No voiced segments detected");
                return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail("No voiced audio segments were found to split.");
            }

            op.Report(75, $"Saving {pieces.Count} segment(s) to vault");
            IAudioEncoder wavEncoder = AudioEncoders.Get("wav");
            var encodeOptions = new AudioEncodeOptions { BitsPerSample = 16 };
            var results = new List<SplitAudioSegmentResult>(pieces.Count);

            for (int i = 0; i < pieces.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                AudioPiece piece = pieces[i];
                AudioData slice = SliceAudio(decoded, piece);
                using var ms = new MemoryStream();
                wavEncoder.Encode(slice, ms, encodeOptions);
                byte[] wavBytes = ms.ToArray();

                string relPath = await _vault.SaveBytesAsync(boardId, ".wav", wavBytes, ct).ConfigureAwait(false);
                results.Add(new SplitAudioSegmentResult(
                    i + 1,
                    (double)piece.Start / decoded.SampleRate,
                    (double)piece.Length / decoded.SampleRate,
                    relPath,
                    wavBytes.LongLength));
            }

            op.Complete($"Split into {results.Count} clip(s)");
            return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Ok(results);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Audio split cancelled");
            return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail("Audio splitting was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SplitAudioBySilenceAsync failed for {Path}.", audioFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<SplitAudioSegmentResult>>.Fail($"Audio splitting failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(
        string audioFilePath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Fail($"Audio file not found: '{audioFilePath}'.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableVoiceTranscription)
        {
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? whisperModel = _modelLocator.FindTinyWhisperModel();
        if (whisperModel is null)
        {
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.NotConfigured("Idrak (no tiny local Whisper model, tiny or base, found)");
        }

        string fileName = Path.GetFileName(audioFilePath);
        using IOperationHandle op = _operations.Begin("Timestamped Whisper Scrubber", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Fail($"Unsupported audio format '{Path.GetExtension(audioFilePath)}'.");
            }

            op.Report(20, $"Decoding {fileName}");
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioFilePath), ct).ConfigureAwait(false);

            op.Report(40, $"Loading {whisperModel.Name}");
            ISpeechRecognizer recognizer = await _modelHost.GetOrLoadSpeechAsync(whisperModel.Path, ct).ConfigureAwait(false);

            bool preferArabic = settings.DefaultRtlText && recognizer.Languages.Contains("ar");
            var options = new TranscriptionOptions
            {
                Language = preferArabic ? "ar" : null,
                Task = "transcribe",
                Timestamps = true,
                TimestampRules = true,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu
            };

            var progress = new Progress<TranscriptionProgress>(p =>
            {
                double pct = p.Segments > 0 ? 45.0 + 50.0 * Math.Clamp((double)p.Segment / p.Segments, 0.0, 1.0) : 60.0;
                op.Report(pct, $"{p.Stage} ({p.Segment}/{Math.Max(1, p.Segments)})");
            });

            Transcription result = await Task.Run(() => recognizer.Transcribe(audio, options, progress, ct), ct).ConfigureAwait(false);
            var segments = new List<TimestampedTranscriptSegment>(result.Segments.Count);
            for (int i = 0; i < result.Segments.Count; i++)
            {
                TranscriptSegment seg = result.Segments[i];
                if (!string.IsNullOrWhiteSpace(seg.Text))
                {
                    segments.Add(new TimestampedTranscriptSegment(i + 1, seg.Start, Math.Max(seg.Start, seg.End), seg.Text.Trim()));
                }
            }

            if (segments.Count == 0 && !string.IsNullOrWhiteSpace(result.Text))
            {
                segments.Add(new TimestampedTranscriptSegment(1, 0, Math.Max(0.5, audio.Duration.TotalSeconds), result.Text.Trim()));
            }

            op.Complete($"Transcribed {segments.Count} timed segment(s)");
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Ok(segments);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Timestamp transcription cancelled");
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Fail("Timestamped transcription was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TranscribeWithTimestampsAsync failed for {Path}.", audioFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Fail($"Timestamped transcription failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(
        string mediaFilePath,
        IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null,
        bool vtt = false,
        CancellationToken ct = default)
    {
        IReadOnlyList<TimestampedTranscriptSegment>? segments = existingSegments;
        if (segments is null || segments.Count == 0)
        {
            AiResult<IReadOnlyList<TimestampedTranscriptSegment>> transcribed =
                await TranscribeWithTimestampsAsync(mediaFilePath, ct).ConfigureAwait(false);
            if (!transcribed.IsSuccess)
            {
                return new AiResult<SubtitleExportResult>(transcribed.Status, null, transcribed.Message);
            }

            segments = transcribed.Value!;
        }

        var idrakSegments = segments
            .Select(s => new TranscriptSegment(s.StartSeconds, Math.Max(s.StartSeconds, s.EndSeconds), s.Text, 0f, []))
            .ToArray();
        var stats = new TranscriptionStats(
            TimeSpan.FromSeconds(segments.Count > 0 ? segments[^1].EndSeconds : 0),
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0, idrakSegments.Length, 1);

        var transcription = new Transcription(
            string.Join(" ", segments.Select(s => s.Text)),
            null,
            idrakSegments,
            stats);

        string rendered = vtt ? Subtitles.Vtt(transcription) : Subtitles.Srt(transcription);
        return AiResult<SubtitleExportResult>.Ok(new SubtitleExportResult(
            vtt ? "WebVTT" : "SubRip",
            rendered,
            vtt ? ".vtt" : ".srt"));
    }

    /// <inheritdoc />
    public async Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(
        Guid boardId,
        string text,
        string? languageHint = null,
        float rate = 1.0f,
        CancellationToken ct = default)
    {
        if (boardId == Guid.Empty)
        {
            return AiResult<SpeechSynthesisResult>.Fail("BoardId cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<SpeechSynthesisResult>.Fail("Text to speak cannot be empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiResult<SpeechSynthesisResult>.NotConfigured("Idrak");
        }

        // S-B7/L4.13: honour the language hint (mms-tts-ara for Arabic, mms-tts-eng for English).
        DiscoveredIdrakModel? vitsModel = Voice.IdrakVoiceModels.FindVitsModel(_modelLocator, languageHint);
        if (vitsModel is null)
        {
            return AiResult<SpeechSynthesisResult>.NotConfigured("Idrak (no local VITS neural TTS model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Neural TTS (VITS)", vitsModel.Name, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            op.Report(25, $"Loading {vitsModel.Name}");

            string spokenText = text.Trim();
            (byte[] bytes, long durationMs, int sampleRate) = await Task.Run(() =>
            {
                using ISpeechSynthesizer synthesizer = SpeechSynthesisModels.Load(vitsModel.Path);
                if (synthesizer is VitsSynthesizer { Tokenizer.IsUroman: true } vits
                    && vits.Tokenizer.Romanizer is null
                    && TextRomanizers.Names.Contains(VitsPlugin.UromanArabic, StringComparer.Ordinal))
                {
                    // MMS-TTS Arabic checkpoints read uroman-romanised text (L2.18: UromanArabicRomanizer).
                    vits.Tokenizer.Romanizer = VitsPlugin.UromanArabic;
                }

                op.Report(55, "Synthesizing speech");
                (AudioData audio, _) = synthesizer.Speak(spokenText, new SpeechSynthesisOptions
                {
                    Rate = Math.Clamp(rate, 0.5f, 2.0f),
                    MaxCharacters = 320
                }, ct);

                using var ms = new MemoryStream();
                AudioEncoders.Get("wav").Encode(audio, ms, new AudioEncodeOptions { BitsPerSample = 16 });
                return (ms.ToArray(), (long)Math.Round(audio.Duration.TotalMilliseconds), audio.SampleRate);
            }, ct).ConfigureAwait(false);

            op.Report(85, "Saving voice card to vault");
            string relPath = await _vault.SaveBytesAsync(boardId, ".wav", bytes, ct).ConfigureAwait(false);
            op.Complete($"Synthesized {durationMs / 1000.0:F1}s");
            return AiResult<SpeechSynthesisResult>.Ok(new SpeechSynthesisResult(relPath, durationMs, bytes.LongLength, sampleRate));
        }
        catch (OperationCanceledException)
        {
            op.Fail("Speech synthesis cancelled");
            return AiResult<SpeechSynthesisResult>.Fail("Speech synthesis was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SynthesizeSpeechAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<SpeechSynthesisResult>.Fail($"Neural TTS failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(
        string audioFilePath,
        string scriptText,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath) || !File.Exists(audioFilePath))
        {
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail($"Audio file not found: '{audioFilePath}'.");
        }

        string[] words = (scriptText ?? string.Empty)
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail("Script text has no words to align.");
        }

        using IOperationHandle op = _operations.Begin("Forced Audio-to-Script Alignment", Path.GetFileName(audioFilePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail($"Unsupported audio format '{Path.GetExtension(audioFilePath)}'.");
            }

            AudioData decoded = await Task.Run(() => AudioCodecs.Decode(audioFilePath), ct).ConfigureAwait(false);

            // 1. Try real IdrakAudio CTC Viterbi alignment if a CTC speech model is installed.
            DiscoveredIdrakModel? ctcModelInfo = _settingsService.Current.EnableAiFeatures
                ? _modelLocator.FindCtcSpeechModel()
                : null;
            if (ctcModelInfo is not null)
            {
                IReadOnlyList<AlignedScriptWord>? ctcAligned = await Task.Run(
                    () => TryAlignWithCtcModel(ctcModelInfo.Path, decoded, words), ct).ConfigureAwait(false);
                if (ctcAligned is { Count: > 0 })
                {
                    op.Complete($"CTC aligned {ctcAligned.Count} word(s)");
                    return AiResult<IReadOnlyList<AlignedScriptWord>>.Ok(ctcAligned);
                }
            }

            // 2. Fall back to Whisper timed segments if Whisper model is installed.
            if (_settingsService.Current.EnableAiFeatures && _settingsService.Current.EnableVoiceTranscription && _modelLocator.FindTinyWhisperModel() is not null)
            {
                AiResult<IReadOnlyList<TimestampedTranscriptSegment>> whisperResult =
                    await TranscribeWithTimestampsAsync(audioFilePath, ct).ConfigureAwait(false);
                if (whisperResult.IsSuccess && whisperResult.Value!.Count > 0)
                {
                    var spans = whisperResult.Value.Select(s => (s.StartSeconds, s.EndSeconds)).ToList();
                    IReadOnlyList<AlignedScriptWord> timed = DistributeWordsAcrossSpans(words, spans, confidence: 0.85);
                    op.Complete($"Whisper aligned {timed.Count} word(s)");
                    return AiResult<IReadOnlyList<AlignedScriptWord>>.Ok(timed);
                }
            }

            // 3. Pure-.NET silence-island energy alignment (deterministic even without external weights).
            IReadOnlyList<AlignedScriptWord> heuristic = await Task.Run(() =>
            {
                IReadOnlyList<AudioPiece> pieces = AudioSplitters.Get(AudioSplitters.Silence).Split(
                    decoded,
                    new AudioSplitOptions { MinSilenceSeconds = 0.25, MinSeconds = 0.1, PadSeconds = 0.02 });

                var spans = pieces.Count > 0
                    ? pieces.Select(p => ((double)p.Start / decoded.SampleRate, (double)p.End / decoded.SampleRate)).ToList()
                    : [(0.0, Math.Max(0.5, decoded.Duration.TotalSeconds))];

                return DistributeWordsAcrossSpans(words, spans, confidence: 0.65);
            }, ct).ConfigureAwait(false);

            op.Complete($"Aligned {heuristic.Count} word(s)");
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Ok(heuristic);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Alignment cancelled");
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail("Audio-to-script alignment was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AlignAudioToScriptAsync failed for {Path}.", audioFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail($"Audio-to-script alignment failed: {ex.Message}");
        }
    }

    private IReadOnlyList<AlignedScriptWord>? TryAlignWithCtcModel(string modelPath, AudioData decoded, string[] words)
    {
        try
        {
            using ISpeechRecognizer recognizer = SpeechModels.Load(modelPath);
            if (recognizer is not ICtcSpeechModel ctc)
            {
                return null;
            }

            return AlignWordsWithCtc(ctc, decoded, words);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "CTC alignment model fallback triggered.");
            return null;
        }
    }

    /// <summary>
    /// Word-level forced alignment through a CTC head's Viterbi path (<see cref="CtcAlignment.Viterbi(ReadOnlySpan{float}, int, int, ReadOnlySpan{int}, int)"/>),
    /// following <see cref="SpeechAlignments.Align"/>: mono 16 kHz features, one forward pass, label starts scaled to seconds (L2.19).
    /// </summary>
    internal static IReadOnlyList<AlignedScriptWord>? AlignWordsWithCtc(ICtcSpeechModel ctc, AudioData decoded, string[] words)
    {
        IAudioFeatureExtractor extractor = ctc.Features;
        AudioData prepared = decoded;
        if (prepared.Channels > 1)
        {
            prepared = new AudioData(ExtractMono(prepared), 1, prepared.SampleRate);
        }

        prepared = Resampler.Resample(prepared, extractor.Options.SampleRate);
        if (prepared.Length < extractor.Options.WindowSize)
        {
            float[] padded = new float[extractor.Options.WindowSize];
            prepared.Channel(0).CopyTo(padded);
            prepared = new AudioData(padded, 1, prepared.SampleRate);
        }

        // Each word's labels, and the separator labels the model puts between words (e.g. a space token).
        int[][] wordLabels = [.. words.Select(ctc.Labels)];
        int[] joinedLabels = ctc.Labels(string.Join(" ", words));
        int wordLabelTotal = wordLabels.Sum(l => l.Length);
        int gaps = Math.Max(0, words.Length - 1);
        int extra = joinedLabels.Length - wordLabelTotal;
        int separator = gaps > 0 && extra > 0 && extra % gaps == 0 ? extra / gaps : 0;
        int[] labels = separator > 0 ? joinedLabels : [.. wordLabels.SelectMany(l => l)];
        if (labels.Length == 0)
        {
            return null;
        }

        float[] values;
        int frames;
        using (Tensor features = extractor.Extract(prepared, Device.Cpu))
        {
            frames = features.Shape[0];
            values = features.ToArray();
        }

        float[] logProbs;
        int steps;
        using (var scope = new TensorScope())
        using (Autograd.NoGrad())
        {
            Tensor output = ctc.Logits(Tensor.From(values, [1, frames, extractor.Options.Mels], ctc.Device), [frames]).LogSoftmax();
            steps = output.Shape[1];
            logProbs = output.ToArray();
        }

        int own = Math.Min(steps, ctc.StepsFor(frames));
        if (own < CtcAlignment.MinimumSteps(labels))
        {
            return null;
        }

        CtcPath path = CtcAlignment.Viterbi(logProbs.AsSpan(0, own * ctc.Classes), own, ctc.Classes, labels, ctc.Blank);
        double secondsPerFrame = extractor.Options.HopSize / (double)extractor.Options.SampleRate;
        double stepSeconds = frames * secondsPerFrame / own;

        var aligned = new List<AlignedScriptWord>(words.Length);
        int cursor = 0;
        for (int w = 0; w < words.Length; w++)
        {
            int count = wordLabels[w].Length;
            if (count == 0)
            {
                // A word the model has no labels for (e.g. punctuation only): pin it to the previous word's end.
                double at = aligned.Count > 0 ? aligned[^1].EndSeconds : 0;
                aligned.Add(new AlignedScriptWord(w, words[w], at, at + 0.05, 0.5));
            }
            else
            {
                int first = cursor;
                int last = cursor + count - 1;
                double startSec = path.Starts[first] * stepSeconds;
                double endSec = (path.Starts[last] + Math.Max(1, path.Lengths[last])) * stepSeconds;
                aligned.Add(new AlignedScriptWord(w, words[w], startSec, Math.Max(startSec + 0.05, endSec), 0.94));
                cursor += count;
            }

            if (w < words.Length - 1)
            {
                cursor += separator;
            }
        }

        return aligned;
    }

    private static IReadOnlyList<AlignedScriptWord> DistributeWordsAcrossSpans(
        string[] words,
        IReadOnlyList<(double Start, double End)> spans,
        double confidence)
    {
        double totalActive = spans.Sum(s => Math.Max(0.05, s.End - s.Start));
        int[] charCounts = words.Select(w => Math.Max(1, w.Length)).ToArray();
        double totalChars = charCounts.Sum();

        var results = new List<AlignedScriptWord>(words.Length);
        int spanIdx = 0;
        double spanCursor = spans[0].Start;

        for (int i = 0; i < words.Length; i++)
        {
            double wordDuration = totalActive * (charCounts[i] / totalChars);
            double start = spanCursor;
            double remaining = wordDuration;

            while (remaining > 1e-6 && spanIdx < spans.Count)
            {
                double avail = Math.Max(0.0, spans[spanIdx].End - spanCursor);
                if (avail >= remaining || spanIdx == spans.Count - 1)
                {
                    spanCursor = Math.Min(spans[spanIdx].End, spanCursor + remaining);
                    remaining = 0;
                }
                else
                {
                    remaining -= avail;
                    spanIdx++;
                    spanCursor = spans[spanIdx].Start;
                }
            }

            double end = Math.Max(start + 0.05, spanCursor);
            results.Add(new AlignedScriptWord(i, words[i], start, end, confidence));
        }

        return results;
    }

    private static AudioData SliceAudio(AudioData source, AudioPiece piece)
    {
        int start = Math.Clamp(piece.Start, 0, Math.Max(0, source.Length - 1));
        int length = Math.Clamp(piece.Length, 1, source.Length - start);
        float[] src = source.Samples;
        float[] dst = new float[source.Channels * length];
        for (int c = 0; c < source.Channels; c++)
        {
            Array.Copy(src, (c * source.Length) + start, dst, c * length, length);
        }

        return new AudioData(dst, source.Channels, source.SampleRate);
    }

    private static float[] ExtractMono(AudioData audio)
    {
        float[] mono = new float[audio.Length];
        audio.ToMono(mono);
        return mono;
    }
}
