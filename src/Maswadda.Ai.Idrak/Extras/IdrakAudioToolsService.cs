using Idrak.Audio.Abstractions;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Model-free audio tools on <c>Idrak.Audio</c>: mastering presets with a loudness readout (S-B1), live microphone
/// cleanup for the recorder (S-B2) and the clip trimmer (S-B4). The original file is never changed.
/// </summary>
public sealed class IdrakAudioToolsService : IAudioEnhancePort, ILiveAudioCleanupPort, IAudioClipEditorPort
{
    private const string LiveChainWithRnNoise = "highpass=80, dehum=50, rnnoise, agc, limit=-1";
    private const string LiveChainSpectral = "highpass=80, dehum=50, denoise-live, agc, limit=-1";

    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakAudioToolsService> _logger;

    public IdrakAudioToolsService(IOperationTracker operations, ILogger<IdrakAudioToolsService> logger)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---- S-B1: presets and loudness ---------------------------------------------------------------------------

    /// <inheritdoc />
    public IReadOnlyList<AudioEnhancePresetInfo> Presets => AudioEnhancePresets.All;

    /// <inheritdoc />
    public AiResult<string> ValidateChain(string chain) =>
        string.IsNullOrWhiteSpace(chain)
            ? AiResult<string>.Fail("The chain is empty.")
            : IdrakExtrasOperation.Run(_logger, "Audio chain check", () => AudioPipeline.Parse(chain, IdrakFamilies.AudioProcessors).ToString());

    /// <inheritdoc />
    public Task<AiResult<AudioLoudnessReading>> MeasureAsync(string audioPath, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Measure loudness", Path.GetFileName(audioPath), (op, token) =>
        {
            AudioData audio = IdrakAudioFiles.Decode(audioPath);
            token.ThrowIfCancellationRequested();
            return Read(audio);
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<AudioEnhanceResult>> EnhanceAsync(
        string inputPath,
        string outputPath,
        AudioEnhancePreset preset,
        string? customChain = null,
        CancellationToken ct = default)
    {
        string label = AudioEnhancePresets.Find(preset)?.Label ?? "Custom chain";
        return IdrakExtrasOperation.RunAsync(_operations, _logger, $"Enhance audio ({label})", Path.GetFileName(inputPath), (op, token) =>
        {
            string chain = AudioEnhancePresets.ResolveChain(preset, customChain, IdrakAudioFiles.HasRnNoise());
            AudioPipeline pipeline = AudioPipeline.Parse(chain, IdrakFamilies.AudioProcessors);

            op.Report(10, "Decoding");
            AudioData audio = IdrakAudioFiles.Decode(inputPath);
            AudioLoudnessReading before = Read(audio);
            token.ThrowIfCancellationRequested();

            op.Report(35, "Processing");
            AudioData processed = pipeline.Apply(audio);
            token.ThrowIfCancellationRequested();

            op.Report(80, "Saving");
            IdrakAudioFiles.Save(outputPath, processed);
            AudioLoudnessReading after = Read(processed);
            return new AudioEnhanceResult(outputPath, pipeline.ToString(), before, after);
        }, ct);
    }

    private static AudioLoudnessReading Read(AudioData audio) =>
        new(IdrakAudioFiles.IntegratedLufs(audio), IdrakAudioFiles.SamplePeakDbfs(audio), audio.Duration);

    // ---- S-B2: live cleanup -----------------------------------------------------------------------------------

    /// <inheritdoc />
    public string DefaultChain => IdrakAudioFiles.HasRnNoise() ? LiveChainWithRnNoise : LiveChainSpectral;

    /// <inheritdoc />
    public AiResult<IPcmBlockProcessor> Open(int sampleRate, int channels, string? chain = null)
    {
        if (sampleRate <= 0 || channels <= 0)
        {
            return AiResult<IPcmBlockProcessor>.Fail("Sample rate and channels must be positive.");
        }

        return IdrakExtrasOperation.Run<IPcmBlockProcessor>(_logger, "Live audio cleanup", () =>
        {
            AudioPipeline pipeline = AudioPipeline.Parse(string.IsNullOrWhiteSpace(chain) ? DefaultChain : chain, IdrakFamilies.AudioProcessors);
            pipeline.ThrowIfNotLive();
            return new PcmBlockProcessor(pipeline, sampleRate, channels);
        });
    }

    /// <summary>Runs one Idrak live stage over 16-bit PCM blocks.</summary>
    private sealed class PcmBlockProcessor : IPcmBlockProcessor
    {
        private readonly IAudioStage _stage;

        public PcmBlockProcessor(AudioPipeline pipeline, int sampleRate, int channels)
        {
            _stage = pipeline.Open(sampleRate, channels);
            SampleRate = sampleRate;
            Channels = channels;
            Chain = pipeline.ToString();
        }

        public int SampleRate { get; }

        public int Channels { get; }

        public string Chain { get; }

        public byte[] Process(ReadOnlySpan<byte> pcm16)
        {
            int frames = pcm16.Length / (2 * Channels);
            if (frames == 0)
            {
                return [];
            }

            var block = new AudioData(pcm16[..(frames * 2 * Channels)].ToArray(), Channels, SampleRate);
            return ToPcm16(_stage.Process(block));
        }

        public byte[] Flush() => ToPcm16(_stage.Flush());

        public void Dispose() => _stage.Dispose();
    }

    /// <summary>Planar float samples to interleaved little-endian 16-bit PCM.</summary>
    internal static byte[] ToPcm16(AudioData audio)
    {
        int frames = audio.Length;
        int channels = audio.Channels;
        byte[] bytes = new byte[frames * channels * 2];
        for (int c = 0; c < channels; c++)
        {
            ReadOnlySpan<float> channel = audio.Channel(c);
            for (int i = 0; i < frames; i++)
            {
                int value = (int)Math.Round(Math.Clamp(channel[i], -1f, 1f) * 32767f);
                int at = ((i * channels) + c) * 2;
                bytes[at] = (byte)value;
                bytes[at + 1] = (byte)(value >> 8);
            }
        }

        return bytes;
    }

    // ---- S-B4: clip trimmer -----------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<AiResult<AudioClipResult>> TrimSilenceAsync(
        string inputPath,
        string outputPath,
        double silenceDecibels = 40,
        double padSeconds = 0.15,
        CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Trim silence", Path.GetFileName(inputPath), (op, token) =>
        {
            double silence = Math.Clamp(silenceDecibels, 10, 90);
            double pad = Math.Clamp(padSeconds, 0, 5);
            AudioData audio = IdrakAudioFiles.Decode(inputPath);
            token.ThrowIfCancellationRequested();
            string chain = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"trim={pad:0.###} silence={silence:0.#}");
            AudioData trimmed = AudioPipeline.Parse(chain).Apply(audio);
            IdrakAudioFiles.Save(outputPath, trimmed);
            return new AudioClipResult(outputPath, audio.Duration, trimmed.Duration);
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<AudioClipResult>> CutRangeAsync(
        string inputPath,
        string outputPath,
        TimeSpan start,
        TimeSpan end,
        CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Cut audio range", Path.GetFileName(inputPath), (op, token) =>
        {
            AudioData audio = IdrakAudioFiles.Decode(inputPath);
            int from = IdrakAudioFiles.SampleAt(audio, start);
            int to = IdrakAudioFiles.SampleAt(audio, end);
            if (to <= from)
            {
                throw new ArgumentException($"The range {start:mm\\:ss\\.f}–{end:mm\\:ss\\.f} is empty or outside the {audio.Duration:mm\\:ss} recording.");
            }

            AudioData clip = audio.Slice(from, to - from);
            IdrakAudioFiles.Save(outputPath, clip);
            return new AudioClipResult(outputPath, audio.Duration, clip.Duration);
        }, ct);
}
