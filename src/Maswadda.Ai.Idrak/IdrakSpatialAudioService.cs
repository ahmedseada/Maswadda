using System.Text.Json.Nodes;
using Idrak.Abstraction.Serving;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak Level 2 audio workflows (L2.15–L2.19; L2.14 live dictation runs on the shared voice input pipeline,
/// IVoiceInputService, with <see cref="IdrakSpeechClipTranscriber"/>):
/// Silence-Based Long Recording Splitter (<see cref="AudioSplitters"/>),
/// Timestamped Bilingual Whisper Scrubber,
/// Automatic .srt / .vtt Subtitle Generator (<see cref="Subtitles"/>),
/// Arabic &amp; English Neural Text-to-Speech to a file (<see cref="ISpeechSynthesizer"/>; <see cref="IdrakReadAloud"/> speaks
/// aloud), and Word-Level Forced Audio-to-Script Highlighter (<see cref="SpeechAlignments"/>).
/// </summary>
public sealed class IdrakSpatialAudioService : IdrakAiServiceBase, ISpatialAudioWorkflowPort
{
    private readonly IVaultStorageService _vault;
    private readonly IdrakVoiceHost _voices;

    public IdrakSpatialAudioService(IdrakAiContext ai, IVaultStorageService vault, IdrakVoiceHost voices)
        : base(ai)
    {
        _voices = voices ?? throw new ArgumentNullException(nameof(voices));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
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
        using IOperationHandle op = Ai.Operations.Begin("Split Audio by Silence", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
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
            Logger.LogWarning(ex, "SplitAudioBySilenceAsync failed for {Path}.", audioFilePath);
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

        AppSettings settings = Settings;
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.TimestampedTranscript);
        DiscoveredIdrakModel? whisperModel = readiness.CanRun ? Ai.Readiness.ResolveModel(AiFeatureId.TimestampedTranscript) : null;
        if (whisperModel is null)
        {
            return NotReady<IReadOnlyList<TimestampedTranscriptSegment>>(readiness);
        }

        string fileName = Path.GetFileName(audioFilePath);
        using IOperationHandle op = Ai.Operations.Begin("Timestamped transcript", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Fail($"Unsupported audio format '{Path.GetExtension(audioFilePath)}'.");
            }

            op.Report(20, $"Decoding {fileName}");
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioFilePath), ct).ConfigureAwait(false);

            op.Report(40, $"Loading {whisperModel.Name}");
            using ModelLease<ISpeechRecognizer> lease = await Ai.Host.LeaseSpeechAsync(whisperModel.Path, ct).ConfigureAwait(false);
            ISpeechRecognizer recognizer = lease.Model;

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
            Logger.LogError(ex, "TranscribeWithTimestampsAsync failed for {Path}.", audioFilePath);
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

        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.TextToSpeech);
        // S-B7/L4.13: honour the language hint (mms-tts-ara for Arabic, mms-tts-eng for English).
        DiscoveredIdrakModel? vitsModel = readiness.CanRun
            ? IdrakVoiceModels.FindVitsModelFor(Ai.Locator.DiscoverInstalledModels(), languageHint)
              ?? Ai.Readiness.ResolveModel(AiFeatureId.TextToSpeech)
            : null;
        if (vitsModel is null)
        {
            return NotReady<SpeechSynthesisResult>(readiness);
        }

        using IOperationHandle op = Ai.Operations.Begin("Read aloud (TTS)", vitsModel.Name, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            op.Report(25, $"Loading {vitsModel.Name}");

            string spokenText = text.Trim();
            (byte[] bytes, long durationMs, int sampleRate) = await Task.Run(() =>
            {
                using ModelHost<ISpeechSynthesizer>.Lease lease = _voices.Acquire(vitsModel.Path);
                op.Report(55, "Synthesizing speech");
                (AudioData audio, _) = lease.Model.Speak(spokenText, new SpeechSynthesisOptions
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
            Logger.LogError(ex, "SynthesizeSpeechAsync failed.");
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

        using IOperationHandle op = Ai.Operations.Begin("Forced Audio-to-Script Alignment", Path.GetFileName(audioFilePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            if (!AudioCodecs.CanDecode(audioFilePath))
            {
                op.Fail("Unsupported audio format");
                return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail($"Unsupported audio format '{Path.GetExtension(audioFilePath)}'.");
            }

            // 1. Try Idrak's CTC alignment if a CTC speech model is installed.
            DiscoveredIdrakModel? ctcModelInfo = Settings.EnableAiFeatures
                ? Ai.Locator.FindCtcSpeechModel()
                : null;
            if (ctcModelInfo is not null)
            {
                IReadOnlyList<AlignedScriptWord>? ctcAligned = await Task.Run(
                    () => TryAlignWithCtcModel(ctcModelInfo.Path, audioFilePath, words, ct), ct).ConfigureAwait(false);
                if (ctcAligned is { Count: > 0 })
                {
                    op.Complete($"CTC aligned {ctcAligned.Count} word(s)");
                    return AiResult<IReadOnlyList<AlignedScriptWord>>.Ok(ctcAligned);
                }
            }

            // 2. Fall back to Whisper timed segments if Whisper model is installed.
            if (Ai.Readiness.Check(AiFeatureId.TimestampedTranscript).CanRun)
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
                AudioData decoded = AudioCodecs.Decode(audioFilePath);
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
            Logger.LogWarning(ex, "AlignAudioToScriptAsync failed for {Path}.", audioFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<AlignedScriptWord>>.Fail($"Audio-to-script alignment failed: {ex.Message}");
        }
    }

    private IReadOnlyList<AlignedScriptWord>? TryAlignWithCtcModel(string modelPath, string audioFilePath, string[] words, CancellationToken ct)
    {
        try
        {
            using ISpeechRecognizer recognizer = SpeechModels.Load(modelPath);
            if (recognizer is not ICtcSpeechModel ctc)
            {
                return null;
            }

            return AlignWordsWithCtc(ctc, audioFilePath, words, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogDebug(ex, "CTC alignment model fallback triggered.");
            return null;
        }
    }

    /// <summary>
    /// Idrak aligns the script (<see cref="SpeechAlignments.Align"/>) and gives each label's steps; this only groups the
    /// labels into words, which Idrak does not. Null when Idrak leaves the recording out or the labels do not divide into words.
    /// </summary>
    private static IReadOnlyList<AlignedScriptWord>? AlignWordsWithCtc(ICtcSpeechModel ctc, string audioFilePath, string[] words, CancellationToken ct)
    {
        SpeechAlignment? alignment;
        string transcript = Path.Combine(Path.GetTempPath(), $"maswadda-align-{Guid.NewGuid():N}.jsonl");
        try
        {
            // Idrak reads a recording and its text from a transcripts file.
            var row = new JsonObject { ["audio"] = Path.GetFullPath(audioFilePath), ["text"] = string.Join(' ', words) };
            File.WriteAllText(transcript, row.ToJsonString());
            alignment = SpeechAlignments.Align(ctc, new SpeechSource(SpeechSources.Transcripts, [transcript]), cancellationToken: ct).Alignments.SingleOrDefault();
        }
        finally
        {
            File.Delete(transcript);
        }

        // Each word's labels, and the separator labels the model puts between words (e.g. a space token).
        int[] wordLabels = [.. words.Select(w => ctc.Labels(w).Length)];
        int gaps = words.Length - 1;
        int extra = (alignment?.Labels.Length ?? 0) - wordLabels.Sum();
        if (alignment is null || extra < 0 || (gaps == 0 ? extra != 0 : extra % gaps != 0))
        {
            return null;
        }

        int separator = gaps == 0 ? 0 : extra / gaps;
        var aligned = new List<AlignedScriptWord>(words.Length);
        int cursor = 0;
        for (int w = 0; w < words.Length; w++)
        {
            int count = wordLabels[w];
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
                double startSec = alignment.Starts[first] * alignment.StepSeconds;
                double endSec = (alignment.Starts[last] + Math.Max(1, alignment.Durations[last])) * alignment.StepSeconds;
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
}
