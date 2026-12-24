using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services.Voice;

/// <summary>
/// One listening session of <see cref="VoiceInputService"/>. A capture loop meters each microphone block
/// (<see cref="AudioLevelMeter"/>), cleans it (when a processor is given) and passes it to
/// <see cref="ILiveTranscriptionPort"/>, which finds the phrases; its updates become the live preview and the phrases. Time
/// is counted in the microphone's samples.
/// </summary>
public sealed class VoiceSession : IVoiceSession
{
    private const double LevelIntervalSeconds = 0.05;
    private const long Never = -(1L << 40); // "long ago" without overflow in subtraction

    private readonly IMicrophoneStream _stream;
    private readonly ILiveTranscriptionPort _transcriber;
    private readonly ILogger _logger;
    private readonly List<VoicePhrase> _phrases = [];
    private readonly Lock _phrasesLock = new();
    private readonly Channel<byte[]> _sound = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskCompletionSource<VoiceSessionResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IPcmBlockProcessor? _cleaner;
    private long _position;       // samples captured
    private long _lastSpeechAt = long.MaxValue; // the position at the last reported speech; MaxValue until the transcriber reads
    private long _lastLevelAt = Never;
    private volatile VoiceSessionState _state = VoiceSessionState.Listening;
    private volatile string _partial = string.Empty;
    private volatile string? _detectedLanguage;
    private AudioLevelReading _level = new(AudioLevelMeter.FloorDbfs, AudioLevelMeter.FloorDbfs, 0);
    private volatile string? _fatal;
    private volatile bool _speechHeard;
    private bool _signalSeen;
    private double _loudestDbfs = AudioLevelMeter.FloorDbfs;

    public VoiceSession(
        VoiceSessionOptions options,
        VoiceLanguage language,
        IMicrophoneStream stream,
        IPcmBlockProcessor? cleaner,
        ILiveTranscriptionPort transcriber,
        ILogger logger)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Language = language;
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _cleaner = cleaner;
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        SampleRate = Math.Max(8000, stream.SampleRate);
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

    /// <summary>Starts the capture loop and the transcription.</summary>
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
        Task transcription = Task.Run(TranscribeAsync);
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
            FlushCleaner();
        }

        _sound.Writer.TryComplete(); // the transcriber finishes the last phrase
        try
        {
            await transcription.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled mid-phrase.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live voice transcription failed.");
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
        long position = _position;
        if (position - _lastLevelAt >= Samples(LevelIntervalSeconds))
        {
            _lastLevelAt = position;
            Raise(new VoiceSessionUpdate(VoiceUpdateKind.Level, _state, Level: level));
        }

        PassOn(block);
        long now = position + (block.Length / (2 * Math.Max(1, _stream.Channels)));
        Volatile.Write(ref _position, now);
        if (_fatal is not null)
        {
            return true;
        }

        if (Options.MaxDuration is { } max && now >= Samples(max.TotalSeconds))
        {
            return true;
        }

        return Options.NoSpeechTimeout is { } quiet
            && now - Volatile.Read(ref _lastSpeechAt) >= Samples(quiet.TotalSeconds);
    }

    /// <summary>Hands a block to the transcriber, cleaned when live cleanup is on.</summary>
    private void PassOn(byte[] block)
    {
        byte[] sound = block;
        if (_cleaner is not null)
        {
            try
            {
                sound = _cleaner.Process(block);
            }
            catch (Exception ex)
            {
                // Keep listening on the raw signal rather than failing the session.
                _logger.LogWarning(ex, "Live cleanup failed; voice input continues without it.");
                SafeDispose(_cleaner);
                _cleaner = null;
            }
        }

        if (sound.Length > 0)
        {
            _sound.Writer.TryWrite(sound);
        }
    }

    private void FlushCleaner()
    {
        try
        {
            if (_cleaner?.Flush() is { Length: > 0 } rest)
            {
                _sound.Writer.TryWrite(rest);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Live cleanup flush failed.");
        }
    }

    private async IAsyncEnumerable<byte[]> SoundAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        // The silence before "nothing was said" counts from here: the model may have been loading until now.
        Volatile.Write(ref _lastSpeechAt, Volatile.Read(ref _position));
        await foreach (byte[] block in _sound.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return block;
        }
    }

    private async Task TranscribeAsync()
    {
        try
        {
            await foreach (LiveTranscriptionUpdate update in _transcriber
                .TranscribeAsync(SoundAsync(), SampleRate, Math.Max(1, _stream.Channels), Language, _cancel.Token)
                .ConfigureAwait(false))
            {
                _speechHeard = true;
                Volatile.Write(ref _lastSpeechAt, Volatile.Read(ref _position));
                string text = TranscriptCleanup.Clean(update.Text);
                if (!update.Ended)
                {
                    ShowPartial(text);
                    continue;
                }

                AddPhrase(update, text);
                if (Options.StopAfterFirstPhrase)
                {
                    return; // what follows the first pause is not part of the command
                }
            }
        }
        catch (LiveTranscriptionException ex)
        {
            // It cannot go on (model missing, AI off, the model failed): say why once and stop listening.
            _fatal = ex.Message;
            Raise(new VoiceSessionUpdate(VoiceUpdateKind.Error, _state, Message: ex.Message));
        }
        finally
        {
            TryCancel(_stop); // nothing reads the microphone any more
        }
    }

    private void ShowPartial(string text)
    {
        if (Options.PartialTranscripts && text.Length > 0 && _state == VoiceSessionState.Listening)
        {
            _partial = text;
            Raise(new VoiceSessionUpdate(VoiceUpdateKind.Partial, _state, Text: text));
        }
    }

    private void AddPhrase(LiveTranscriptionUpdate update, string text)
    {
        _partial = string.Empty;
        if (text.Length == 0)
        {
            Raise(new VoiceSessionUpdate(VoiceUpdateKind.Partial, _state, Text: string.Empty));
            return;
        }

        _detectedLanguage = update.Language ?? _detectedLanguage;
        VoicePhrase phrase;
        lock (_phrasesLock)
        {
            phrase = new VoicePhrase(_phrases.Count + 1, text, update.StartSeconds, update.EndSeconds, update.Language);
            _phrases.Add(phrase);
        }

        Raise(new VoiceSessionUpdate(VoiceUpdateKind.Phrase, _state, Text: text, Phrase: phrase));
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
                message ??= _speechHeard
                    ? "No words were recognized."
                    : _signalSeen || _position == 0
                        ? "No speech was heard."
                        : "The microphone sent only silence: it may be muted, or Windows may be blocking desktop apps from using it (Settings → Privacy & security → Microphone).";
            }
        }

        _partial = string.Empty;
        _logger.LogInformation(
            "Voice session ended: {State}, {Phrases} phrase(s), {Seconds:0.0} s heard, loudest {Peak:0} dBFS.",
            state,
            phrases.Count,
            (double)_position / SampleRate,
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
}
