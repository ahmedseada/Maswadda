using System.Threading.Channels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// One listening session of <see cref="VoiceInputService"/>. A capture loop meters each block
/// (<see cref="AudioLevelMeter"/>), cleans it (when a processor is given), finds phrases on the raw signal
/// (<see cref="VoiceActivitySegmenter"/>) and slices them out of the cleaned audio; a worker transcribes the phrases in
/// order, and while a phrase is being spoken it is transcribed about once a second for a live preview. Time is counted in
/// samples, so behaviour does not depend on how fast blocks arrive.
/// </summary>
public sealed class VoiceSession : IVoiceSession
{
    private const double MinPartialSeconds = 0.6;
    private const double LevelIntervalSeconds = 0.05;

    private readonly IMicrophoneStream _stream;
    private readonly ISpeechClipTranscriptionPort _transcriber;
    private readonly VoiceSessionTuning _tuning;
    private readonly ILogger _logger;
    private readonly VoiceActivitySegmenter _segmenter;
    private readonly SpeechAudioBuffer _audio = new();
    private readonly List<VoicePhraseSpan> _pendingSpans = [];
    private readonly List<VoicePhrase> _phrases = [];
    private readonly Lock _phrasesLock = new();
    private readonly Channel<VoicePhraseSpanAudio> _jobs = Channel.CreateUnbounded<VoicePhraseSpanAudio>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly SemaphoreSlim _modelGate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskCompletionSource<VoiceSessionResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IPcmBlockProcessor? _cleaner;
    private int _endedSpans;
    private const long Never = -(1L << 40); // "long ago" without overflow in subtraction

    private long _lastPartialAt = Never;
    private long _lastLevelAt = Never;
    private long _lastSpeechAt;
    private volatile VoiceSessionState _state = VoiceSessionState.Listening;
    private volatile string _partial = string.Empty;
    private volatile string? _detectedLanguage;
    private AudioLevelReading _level = new(AudioLevelMeter.FloorDbfs, AudioLevelMeter.FloorDbfs, 0);
    private string? _fatal;
    private int _phraseIndex;
    private bool _signalSeen;
    private double _loudestDbfs = AudioLevelMeter.FloorDbfs;

    public VoiceSession(
        VoiceSessionOptions options,
        VoiceLanguage language,
        IMicrophoneStream stream,
        IPcmBlockProcessor? cleaner,
        ISpeechClipTranscriptionPort transcriber,
        VoiceSessionTuning tuning,
        ILogger logger)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Language = language;
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _cleaner = cleaner;
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _tuning = tuning ?? VoiceSessionTuning.Default;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        SampleRate = Math.Max(8000, stream.SampleRate);
        _segmenter = new VoiceActivitySegmenter(new VoiceActivityOptions(SampleRate, PauseSeconds: _tuning.PauseSeconds));
    }

    public Guid Id { get; } = Guid.NewGuid();

    public VoiceSessionOptions Options { get; }

    public VoiceLanguage Language { get; }

    public string? DetectedLanguage => _detectedLanguage;

    public VoiceSessionState State => _state;

    public AudioLevelReading Level => Volatile.Read(ref _level);

    public string PartialText => _partial;

    public int SampleRate { get; }

    public bool IsEnded => _completion.Task.IsCompleted;

    public IReadOnlyList<VoicePhrase> Phrases
    {
        get
        {
            lock (_phrasesLock)
            {
                return [.. _phrases];
            }
        }
    }

    public event Action<VoiceSessionUpdate>? Updated;

    public Task<VoiceSessionResult> Completion => _completion.Task;

    /// <summary>Starts the capture loop and the transcription worker.</summary>
    public void Begin() => _ = Task.Run(RunAsync);

    public Task<VoiceSessionResult> StopAsync()
    {
        TryCancel(_stop);
        return _completion.Task;
    }

    public void Cancel()
    {
        TryCancel(_cancel);
        TryCancel(_stop);
    }

    private async Task RunAsync()
    {
        Task worker = Task.Run(TranscribeWorkerAsync);
        string? failure = null;
        try
        {
            await CaptureLoopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested || _cancel.IsCancellationRequested)
        {
            // Stopped or cancelled by the user.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Voice capture failed.");
            failure = $"The microphone stopped: {ex.Message}";
        }
        finally
        {
            SafeDispose(_stream);
        }

        if (!_cancel.IsCancellationRequested)
        {
            SetState(VoiceSessionState.Finishing);
            try
            {
                FinishCapture();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Voice capture could not finish its last phrase.");
            }
        }

        _jobs.Writer.TryComplete();
        try
        {
            await worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled mid-phrase.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Voice transcription worker failed.");
            failure ??= $"Transcription failed: {ex.Message}";
        }

        SafeDispose(_cleaner);
        _cleaner = null;
        Complete(failure);
    }

    private async Task CaptureLoopAsync()
    {
        using var loop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _cancel.Token);
        ChannelReader<byte[]> reader = _stream.Blocks;
        while (await reader.WaitToReadAsync(loop.Token).ConfigureAwait(false))
        {
            while (reader.TryRead(out byte[]? block))
            {
                if (ProcessBlock(block))
                {
                    return;
                }
            }
        }
    }

    /// <summary>Handles one microphone block; returns true when the session should stop listening.</summary>
    private bool ProcessBlock(byte[] block)
    {
        if (block.Length == 0)
        {
            return false;
        }

        AudioLevelReading level = AudioLevelMeter.Measure(block);
        Volatile.Write(ref _level, level);
        _loudestDbfs = Math.Max(_loudestDbfs, level.PeakDbfs);
        _signalSeen = _signalSeen || block.AsSpan().IndexOfAnyExcept((byte)0) >= 0;
        long position = _segmenter.Position;
        if (position - _lastLevelAt >= Samples(LevelIntervalSeconds))
        {
            _lastLevelAt = position;
            Raise(new VoiceSessionUpdate(VoiceUpdateKind.Level, _state, Level: level));
        }

        float[] raw = Pcm16.ToMonoFloats(block, _stream.Channels);
        AppendForTranscription(block, raw, position);

        foreach (VoicePhraseSpan span in _segmenter.Push(raw))
        {
            _pendingSpans.Add(span);
            Interlocked.Increment(ref _endedSpans);
        }

        DrainPendingSpans(final: false);
        long keep = _segmenter.KeepFrom;
        foreach (VoicePhraseSpan span in _pendingSpans)
        {
            keep = Math.Min(keep, span.Start);
        }

        _audio.TrimBefore(keep);

        long now = _segmenter.Position;
        if (_segmenter.IsInPhrase)
        {
            _lastSpeechAt = now;
            MaybeStartPartial(now);
        }

        if (_fatal is not null)
        {
            return true;
        }

        if (Options.StopAfterFirstPhrase && Volatile.Read(ref _endedSpans) > 0)
        {
            return true;
        }

        if (Options.MaxDuration is { } max && now >= Samples(max.TotalSeconds))
        {
            return true;
        }

        return Options.NoSpeechTimeout is { } quiet
            && !_segmenter.IsInPhrase
            && now - _lastSpeechAt >= Samples(quiet.TotalSeconds);
    }

    private void AppendForTranscription(byte[] block, float[] raw, long rawPosition)
    {
        if (_cleaner is not null)
        {
            try
            {
                byte[] cleaned = _cleaner.Process(block);
                _audio.Append(Pcm16.ToMonoFloats(cleaned, _stream.Channels));
                return;
            }
            catch (Exception ex)
            {
                // Keep listening on the raw signal rather than failing the session.
                _logger.LogWarning(ex, "Live cleanup failed; voice input continues without it.");
                SafeDispose(_cleaner);
                _cleaner = null;
            }
        }

        long gap = rawPosition - _audio.End;
        if (gap > 0)
        {
            _audio.Append(new float[gap]);
        }

        _audio.Append(raw);
    }

    private void FinishCapture()
    {
        if (_cleaner is not null)
        {
            try
            {
                _audio.Append(Pcm16.ToMonoFloats(_cleaner.Flush(), _stream.Channels));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Live cleanup flush failed.");
            }
        }

        if (_segmenter.Finish() is { } last)
        {
            _pendingSpans.Add(last);
            Interlocked.Increment(ref _endedSpans);
        }

        DrainPendingSpans(final: true);
    }

    private void DrainPendingSpans(bool final)
    {
        while (_pendingSpans.Count > 0)
        {
            VoicePhraseSpan span = _pendingSpans[0];
            if (!final && _audio.End < span.End)
            {
                return; // the cleaned audio lags the raw signal by the cleanup look-ahead
            }

            _pendingSpans.RemoveAt(0);
            float[] samples = _audio.Slice(span.Start, span.End);
            if (samples.Length > 0)
            {
                _jobs.Writer.TryWrite(new VoicePhraseSpanAudio(span, samples));
            }
        }
    }

    private void MaybeStartPartial(long now)
    {
        if (!Options.PartialTranscripts || _segmenter.CurrentPhraseStart is not { } start)
        {
            return;
        }

        if (now - _lastPartialAt < Samples(_tuning.PartialIntervalSeconds) || _audio.End - start < Samples(MinPartialSeconds))
        {
            return;
        }

        if (!_modelGate.Wait(0))
        {
            return; // a phrase is being transcribed; try again on a later block
        }

        _lastPartialAt = now;
        float[] samples = _audio.Slice(start, _audio.End);
        int endedAtStart = Volatile.Read(ref _endedSpans);
        _ = Task.Run(async () =>
        {
            try
            {
                AiResult<SpeechClipTranscript> result = await _transcriber
                    .TranscribeAsync(new SpeechClip(samples, SampleRate), Language, _cancel.Token)
                    .ConfigureAwait(false);
                string text = result.IsSuccess ? TranscriptCleanup.Clean(result.Value!.Text) : string.Empty;
                if (text.Length > 0 && Volatile.Read(ref _endedSpans) == endedAtStart && _state == VoiceSessionState.Listening)
                {
                    _partial = text;
                    Raise(new VoiceSessionUpdate(VoiceUpdateKind.Partial, _state, Text: text));
                }
            }
            catch (OperationCanceledException)
            {
                // Session cancelled.
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Partial voice transcription failed.");
            }
            finally
            {
                _modelGate.Release();
            }
        });
    }

    private async Task TranscribeWorkerAsync()
    {
        await foreach (VoicePhraseSpanAudio job in _jobs.Reader.ReadAllAsync(_cancel.Token).ConfigureAwait(false))
        {
            if (_fatal is not null)
            {
                continue;
            }

            await _modelGate.WaitAsync(_cancel.Token).ConfigureAwait(false);
            AiResult<SpeechClipTranscript> result;
            try
            {
                result = await _transcriber
                    .TranscribeAsync(new SpeechClip(job.Samples, SampleRate), Language, _cancel.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                _modelGate.Release();
            }

            _partial = string.Empty;
            if (result.IsSuccess)
            {
                string text = TranscriptCleanup.Clean(result.Value!.Text);
                if (text.Length == 0)
                {
                    Raise(new VoiceSessionUpdate(VoiceUpdateKind.Partial, _state, Text: string.Empty));
                    continue;
                }

                _detectedLanguage = result.Value.Language ?? _detectedLanguage;
                var phrase = new VoicePhrase(
                    Interlocked.Increment(ref _phraseIndex),
                    text,
                    (double)job.Span.Start / SampleRate,
                    (double)job.Span.End / SampleRate,
                    result.Value.Language);
                lock (_phrasesLock)
                {
                    _phrases.Add(phrase);
                }

                Raise(new VoiceSessionUpdate(VoiceUpdateKind.Phrase, _state, Text: text, Phrase: phrase));
            }
            else if (result.Status == AiCapabilityStatus.NotConfigured)
            {
                // It cannot run here (model missing, AI off): say why once and stop listening.
                _fatal = result.Message ?? "Speech recognition is not available.";
                Raise(new VoiceSessionUpdate(VoiceUpdateKind.Error, _state, Message: _fatal));
                TryCancel(_stop);
            }
            else
            {
                Raise(new VoiceSessionUpdate(VoiceUpdateKind.Error, _state, Message: result.Message ?? "A phrase could not be transcribed."));
            }
        }
    }

    private void Complete(string? failure)
    {
        IReadOnlyList<VoicePhrase> phrases = Phrases;
        string text = string.Join(" ", phrases.Select(p => p.Text));
        VoiceSessionState state;
        string? message = failure ?? _fatal;
        if (_cancel.IsCancellationRequested)
        {
            state = VoiceSessionState.Cancelled;
            message ??= "Cancelled.";
        }
        else if (message is not null && phrases.Count == 0)
        {
            state = VoiceSessionState.Failed;
        }
        else
        {
            state = VoiceSessionState.Completed;
            if (phrases.Count == 0)
            {
                message ??= _segmenter.HasHeardSpeech
                    ? "No words were recognized."
                    : _signalSeen || _segmenter.Position == 0
                        ? "No speech was heard."
                        : "The microphone sent only silence: it may be muted, or Windows may be blocking desktop apps from using it (Settings → Privacy & security → Microphone).";
            }
        }

        _partial = string.Empty;
        _logger.LogInformation(
            "Voice session ended: {State}, {Phrases} phrase(s), {Seconds:0.0} s heard, loudest {Peak:0} dBFS.",
            state,
            phrases.Count,
            (double)_segmenter.Position / SampleRate,
            _loudestDbfs);
        SetState(state);
        _completion.TrySetResult(new VoiceSessionResult(state, text, phrases, message));
    }

    private void SetState(VoiceSessionState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        Raise(new VoiceSessionUpdate(VoiceUpdateKind.State, state));
    }

    private void Raise(VoiceSessionUpdate update)
    {
        try
        {
            Updated?.Invoke(update);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A voice session update handler failed.");
        }
    }

    private long Samples(double seconds) => (long)Math.Round(seconds * SampleRate);

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already ended.
        }
    }

    private void SafeDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignored a dispose failure in voice input.");
        }
    }

    private sealed record VoicePhraseSpanAudio(VoicePhraseSpan Span, float[] Samples);
}
