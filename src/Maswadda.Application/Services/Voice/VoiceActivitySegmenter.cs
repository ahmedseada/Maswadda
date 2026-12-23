using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Services.Voice;

/// <summary>Tuning of <see cref="VoiceActivitySegmenter"/>.</summary>
/// <param name="SampleRate">Samples per second of the mono input.</param>
/// <param name="FrameSeconds">Analysis frame length.</param>
/// <param name="PauseSeconds">Silence that ends a phrase.</param>
/// <param name="MinSpeechSeconds">Voiced time a phrase needs; shorter bursts (a click, a cough) are dropped.</param>
/// <param name="PreRollSeconds">Audio kept before the detected onset, so the first consonant is not clipped.</param>
/// <param name="TailSeconds">Audio kept after the last voiced frame.</param>
/// <param name="MaxPhraseSeconds">A phrase is cut at this length (Whisper reads 30 s at most).</param>
/// <param name="ThresholdDb">How far above the running noise floor a frame must be to count as speech.</param>
/// <param name="MinSpeechDbfs">Frames quieter than this are never speech, however quiet the room.</param>
public sealed record VoiceActivityOptions(
    int SampleRate,
    double FrameSeconds = 0.02,
    double PauseSeconds = 0.8,
    double MinSpeechSeconds = 0.2,
    double PreRollSeconds = 0.25,
    double TailSeconds = 0.15,
    double MaxPhraseSeconds = 25,
    double ThresholdDb = 9,
    double MinSpeechDbfs = -48);

/// <summary>A detected phrase as absolute sample positions of the input stream: [<see cref="Start"/>, <see cref="End"/>).</summary>
public readonly record struct VoicePhraseSpan(long Start, long End)
{
    public long Length => End - Start;
}

/// <summary>
/// Energy-based pause detection for live speech: splits a mono sample stream into phrases at pauses, with an adaptive
/// noise floor (it follows a quiet room down fast and a noisy one up slowly), a pre-roll before the onset and a short
/// tail after the last voiced frame. It keeps no audio, only positions, so the caller can slice the phrase out of the
/// cleaned stream (whose sample positions match the raw one). Not thread-safe.
/// </summary>
public sealed class VoiceActivitySegmenter
{
    private const double InitialFloorDbfs = -60;
    private const double MaxInitialFloorDbfs = -38;
    private const double MaxFloorDbfs = -20;

    private readonly VoiceActivityOptions _options;
    private readonly int _frameSamples;
    private readonly float[] _frame;
    private int _frameFill;
    private long _position;
    private double _noiseFloorDb = InitialFloorDbfs;
    private int _framesSeen;

    private bool _inPhrase;
    private long _phraseStart;
    private long _lastVoicedEnd;
    private long _voicedSamples;

    public VoiceActivitySegmenter(VoiceActivityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.SampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The sample rate must be positive.");
        }

        _options = options;
        _frameSamples = Math.Max(16, (int)Math.Round(options.SampleRate * options.FrameSeconds));
        _frame = new float[_frameSamples];
    }

    /// <summary>Samples pushed so far.</summary>
    public long Position => _position;

    /// <summary>True while a phrase is being spoken (speech heard and its pause not over yet).</summary>
    public bool IsInPhrase => _inPhrase;

    /// <summary>Where the phrase being spoken starts, or null between phrases.</summary>
    public long? CurrentPhraseStart => _inPhrase ? _phraseStart : null;

    /// <summary>True once any phrase has started.</summary>
    public bool HasHeardSpeech { get; private set; }

    /// <summary>The running noise floor estimate, dBFS.</summary>
    public double NoiseFloorDbfs => _noiseFloorDb;

    /// <summary>The earliest sample still needed (the phrase start, or the pre-roll window): older audio can be dropped.</summary>
    public long KeepFrom => _inPhrase ? _phraseStart : Math.Max(0, _position - Seconds(_options.PreRollSeconds) - _frameSamples);

    /// <summary>Feeds samples and returns the phrases that ended in them.</summary>
    public IReadOnlyList<VoicePhraseSpan> Push(ReadOnlySpan<float> samples)
    {
        List<VoicePhraseSpan>? ended = null;
        int offset = 0;
        while (offset < samples.Length)
        {
            int take = Math.Min(_frameSamples - _frameFill, samples.Length - offset);
            samples.Slice(offset, take).CopyTo(_frame.AsSpan(_frameFill));
            _frameFill += take;
            offset += take;
            if (_frameFill == _frameSamples)
            {
                if (AnalyzeFrame() is { } span)
                {
                    (ended ??= []).Add(span);
                }

                _frameFill = 0;
            }
        }

        return ended ?? (IReadOnlyList<VoicePhraseSpan>)[];
    }

    /// <summary>Ends the stream: returns the phrase still being spoken (when long enough), or null.</summary>
    public VoicePhraseSpan? Finish()
    {
        if (_frameFill > 0)
        {
            // The partial last frame still counts: analyze it as a short frame.
            long frameStart = _position;
            double db = FrameDbfs(_frame.AsSpan(0, _frameFill));
            _position += _frameFill;
            _frameFill = 0;
            if (IsSpeech(db))
            {
                StartOrExtend(frameStart, _position);
            }
        }

        if (!_inPhrase)
        {
            return null;
        }

        _inPhrase = false;
        // A short word at the very end of push-to-talk ("yes") is kept even when under the minimum.
        return _voicedSamples >= Seconds(_options.MinSpeechSeconds) / 2
            ? new VoicePhraseSpan(_phraseStart, Math.Min(_position, _lastVoicedEnd + Seconds(_options.TailSeconds)))
            : null;
    }

    private VoicePhraseSpan? AnalyzeFrame()
    {
        long frameStart = _position;
        _position += _frameSamples;
        double db = FrameDbfs(_frame);
        bool speech = IsSpeech(db);
        if (!_inPhrase)
        {
            UpdateNoiseFloor(db, speech);
        }

        _framesSeen++;
        if (speech)
        {
            StartOrExtend(frameStart, _position);
            if (_position - _phraseStart >= Seconds(_options.MaxPhraseSeconds))
            {
                // Too long for one Whisper window: cut here and carry on with a new phrase.
                VoicePhraseSpan cut = new(_phraseStart, _position);
                _inPhrase = true;
                _phraseStart = _position;
                _lastVoicedEnd = _position;
                _voicedSamples = 0;
                return cut;
            }

            return null;
        }

        if (_inPhrase && _position - _lastVoicedEnd >= Seconds(_options.PauseSeconds))
        {
            _inPhrase = false;
            if (_voicedSamples < Seconds(_options.MinSpeechSeconds))
            {
                return null;
            }

            return new VoicePhraseSpan(_phraseStart, Math.Min(_position, _lastVoicedEnd + Seconds(_options.TailSeconds)));
        }

        return null;
    }

    private void StartOrExtend(long frameStart, long frameEnd)
    {
        if (!_inPhrase)
        {
            _inPhrase = true;
            HasHeardSpeech = true;
            _phraseStart = Math.Max(0, frameStart - Seconds(_options.PreRollSeconds));
            _voicedSamples = 0;
        }

        _lastVoicedEnd = frameEnd;
        _voicedSamples += frameEnd - frameStart;
    }

    private bool IsSpeech(double db) =>
        db >= _options.MinSpeechDbfs && db >= _noiseFloorDb + _options.ThresholdDb && _framesSeen >= 2;

    private void UpdateNoiseFloor(double db, bool speech)
    {
        if (_framesSeen < 5)
        {
            // Learn the room from the first frames; capped so speaking at once (push-to-talk) still reads as speech.
            _noiseFloorDb = _framesSeen == 0 ? Math.Min(db, MaxInitialFloorDbfs) : Math.Min(_noiseFloorDb, db);
            return;
        }

        double rate = db < _noiseFloorDb ? 0.25 : speech ? 0.0 : 0.02;
        _noiseFloorDb = Math.Clamp(_noiseFloorDb + ((db - _noiseFloorDb) * rate), AudioLevelMeter.FloorDbfs - 30, MaxFloorDbfs);
    }

    private static double FrameDbfs(ReadOnlySpan<float> frame)
    {
        if (frame.IsEmpty)
        {
            return AudioLevelMeter.FloorDbfs;
        }

        double sum = 0;
        foreach (float s in frame)
        {
            sum += (double)s * s;
        }

        double rms = Math.Sqrt(sum / frame.Length);
        return rms <= 0 ? AudioLevelMeter.FloorDbfs - 30 : 20 * Math.Log10(rms);
    }

    private long Seconds(double seconds) => (long)Math.Round(seconds * _options.SampleRate);
}
