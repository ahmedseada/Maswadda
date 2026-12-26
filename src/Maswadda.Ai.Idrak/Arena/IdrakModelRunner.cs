using Idrak.Imaging;
using System.Diagnostics;
using Idrak.Abstraction.Data;
using Idrak.Abstraction.Generation;
using Idrak.Audio.Abstractions;
using Idrak.Models;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ai;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Arena;

/// <summary>
/// <see cref="IModelRunner"/> on the shared Idrak adapter base: leases the SPECIFIC model asked for (by path) from
/// <see cref="IdrakModelHost"/> on the device Settings choose for its slot, runs it through the same helpers as the app's
/// features (<see cref="IdrakChat"/>, <see cref="IdrakFim"/>, Whisper, <see cref="CrnnLineOcr"/>), releases the lease
/// after each call, and measures load time, latency, tokens/s, peak memory and the device.
/// </summary>
public sealed class IdrakModelRunner : IdrakAiServiceBase, IModelRunner
{
    private readonly IModelFitAdvisorPort _fit;

    public IdrakModelRunner(IdrakAiContext ai, IModelFitAdvisorPort fit)
        : base(ai)
    {
        _fit = fit ?? throw new ArgumentNullException(nameof(fit));
    }

    /// <summary>The model roles that can do <paramref name="task"/> (the roles of the task's slot).</summary>
    public static IReadOnlyList<IdrakModelRole> RolesFor(ArenaTaskKind task) => task switch
    {
        ArenaTaskKind.Chat or ArenaTaskKind.QuestionAnswer => [IdrakModelRole.Chat],
        ArenaTaskKind.FillInMiddle => [IdrakModelRole.Coding],
        ArenaTaskKind.Transcription => [IdrakModelRole.SpeechWhisper],
        ArenaTaskKind.Ocr => [IdrakModelRole.LineOcrCrnn],
        _ => []
    };

    private static AiResult<IReadOnlyList<ArenaModelInfo>> AiOff => AiResult<IReadOnlyList<ArenaModelInfo>>.NotConfigured(AiGuidance.AiOff("The model arena"));

    private List<DiscoveredIdrakModel> Installed(ArenaTaskKind task)
    {
        IReadOnlyList<IdrakModelRole> roles = RolesFor(task);
        return [.. Ai.Locator.DiscoverInstalledModels().Where(m => m.IsUsable && roles.Contains(m.Role))];
    }

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListInstalledAsync(ArenaTaskKind task, CancellationToken ct = default) =>
        Task.FromResult(!Settings.EnableAiFeatures ? AiOff : AiResult<IReadOnlyList<ArenaModelInfo>>.Ok(
            [.. Installed(task).Select(m => new ArenaModelInfo(m.Path, m.Name, m.Role.ToString(), m.IsGguf, m.Parameters, 0, 0, string.Empty, MachineFitVerdict.Unknown, m.Name))]));

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default)
    {
        if (!Settings.EnableAiFeatures)
        {
            return AiOff;
        }

        List<DiscoveredIdrakModel> models = Installed(task);
        if (models.Count == 0)
        {
            return AiResult<IReadOnlyList<ArenaModelInfo>>.Ok([]);
        }

        AiResult<IReadOnlyList<ModelFitAssessment>> fits = await _fit.AssessInstalledAsync(IdrakModelHost.ContextLength, ct).ConfigureAwait(false);
        Dictionary<string, ModelFitAssessment> byPath = fits.IsSuccess
            ? fits.Value!.GroupBy(f => Normalize(f.Path), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, ModelFitAssessment>(StringComparer.OrdinalIgnoreCase);

        var list = new List<ArenaModelInfo>(models.Count);
        foreach (DiscoveredIdrakModel model in models)
        {
            long weights = IdrakModelLocator.EstimateWeightBytes(model);
            if (byPath.TryGetValue(Normalize(model.Path), out ModelFitAssessment? fit))
            {
                list.Add(new ArenaModelInfo(model.Path, model.Name, model.Role.ToString(), model.IsGguf, fit.ParameterCount ?? model.Parameters,
                    fit.WeightBytes > 0 ? fit.WeightBytes : weights, fit.EstimatedBytes, fit.DeviceName,
                    fit.Verdict, fit.Reason));
            }
            else
            {
                list.Add(new ArenaModelInfo(model.Path, model.Name, model.Role.ToString(), model.IsGguf, model.Parameters, weights, 0, "CPU",
                    MachineFitVerdict.Unknown, fits.Message ?? "Its size could not be read."));
            }
        }

        return AiResult<IReadOnlyList<ArenaModelInfo>>.Ok(list);
    }

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "generate", async (sampler, load) =>
        {
            using ModelLease<PretrainedModel> lease = await Ai.Host.LeaseTextAsync(modelId, null, ct, AiModelSlot.Chat).ConfigureAwait(false);
            load.Stop();
            PretrainedModel model = lease.Model;
            var clock = Stopwatch.StartNew();
            (string text, GenerationStats? stats, _) = await IdrakChat.GenerateAsync(
                model, systemPrompt, userPrompt, options.MaxTokens, options.Temperature, IdrakModelHost.ContextLength, ct).ConfigureAwait(false);
            clock.Stop();
            Ai.Telemetry?.RecordGenerationMetrics(stats?.TokensPerSecond ?? 0, lease.Name);
            return new ModelRunOutput(text, clock.Elapsed, load.Elapsed, stats?.TokensPerSecond, stats?.GeneratedTokens,
                sampler.PeakBytes, DescribeDevice(model.Device));
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "fill in the middle", async (sampler, load) =>
        {
            using ModelLease<PretrainedModel> lease = await Ai.Host.LeaseTextAsync(modelId, null, ct, AiModelSlot.Coder).ConfigureAwait(false);
            load.Stop();
            PretrainedModel model = lease.Model;
            int ctx = Math.Min(IdrakModelHost.ContextLength, model.MaxPositions);
            var clock = Stopwatch.StartNew();
            string text;
            GenerationStats? stats;
            if (IdrakFim.Prompt(model, prefix, suffix) is { } prompt)
            {
                (string raw, GenerationStats fimStats) = await IdrakFim.GenerateOnceAsync(
                    model, prompt.Text, IdrakFim.Options(prompt, options.Temperature, options.MaxTokens, ctx), ct).ConfigureAwait(false);
                text = ModelOutputCleaner.CleanFim(raw);
                stats = fimStats;
            }
            else
            {
                // A model without fill-in-the-middle tokens gets the same request as a chat prompt.
                (string reply, stats, _) = await IdrakChat.GenerateAsync(
                    model,
                    "You are a code completion engine. Output only the missing code with no markdown fences or explanation.",
                    $"Fill in the missing {language ?? "code"} between PREFIX and SUFFIX. Return only the inserted lines.\n\nPREFIX:\n{prefix}\n\nSUFFIX:\n{suffix}",
                    options.MaxTokens,
                    options.Temperature,
                    ctx,
                    ct).ConfigureAwait(false);
                text = StripFences(reply);
            }

            clock.Stop();
            return new ModelRunOutput(text, clock.Elapsed, load.Elapsed, stats?.TokensPerSecond, stats?.GeneratedTokens,
                sampler.PeakBytes, DescribeDevice(model.Device));
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "transcribe", async (sampler, load) =>
        {
            if (!File.Exists(audioPath))
            {
                throw new FileNotFoundException($"Audio file not found: '{audioPath}'.", audioPath);
            }

            if (!AudioCodecs.CanDecode(audioPath))
            {
                throw new NotSupportedException($"Unsupported audio format for '{Path.GetFileName(audioPath)}'. Supported: {string.Join(", ", AudioCodecs.Library.SelectMany(c => c.Extensions))}.");
            }

            using ModelLease<ISpeechRecognizer> lease = await Ai.Host.LeaseSpeechAsync(modelId, ct).ConfigureAwait(false);
            load.Stop();
            ISpeechRecognizer recognizer = lease.Model;
            var clock = Stopwatch.StartNew();
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioPath), ct).ConfigureAwait(false);

            // The same language rule for every model keeps the comparison fair.
            string? language = options.Language
                ?? (Settings.DefaultRtlText && recognizer.Languages.Contains("ar") ? "ar" : null);
            var transcription = new TranscriptionOptions
            {
                Language = language,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
            };

            Transcription result = await Task.Run(() => recognizer.Transcribe(audio, transcription, null, ct), ct).ConfigureAwait(false);
            clock.Stop();
            long? peak = sampler.PeakBytes;
            if (recognizer.Device.IsGpu && result.Stats.PeakDeviceBytes > 0)
            {
                peak = result.Stats.PeakDeviceBytes;
            }

            return new ModelRunOutput(result.Text.Trim(), clock.Elapsed, load.Elapsed, null, null, peak, DescribeDevice(recognizer.Device));
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "read the image", async (sampler, load) =>
        {
            if (!File.Exists(imagePath))
            {
                throw new FileNotFoundException($"Image file not found: '{imagePath}'.", imagePath);
            }

            if (!ImageFileFormats.CanDecode(imagePath))
            {
                throw new NotSupportedException($"'{Path.GetFileName(imagePath)}' is not an image format Maswadda can read ({string.Join(", ", ImageFileFormats.Extensions())}).");
            }

            // Line OCR as the app's OCR runs it: segment the page into lines, then read each line with the CRNN model.
            using ModelLease<CrnnRecognizer> lease = await Ai.Host.LeaseCrnnAsync(modelId, ct).ConfigureAwait(false);
            load.Stop();
            var clock = Stopwatch.StartNew();
            ImageData page = await Task.Run(() => ImageFileFormats.Decode(imagePath), ct).ConfigureAwait(false);
            PageLines lines = await Task.Run(() => CrnnLineOcr.Segment(page), ct).ConfigureAwait(false);
            IReadOnlyList<DetectedOcrLine> read = await Task.Run(() => CrnnLineOcr.Read(lease.Model, lines), ct).ConfigureAwait(false);
            clock.Stop();
            return new ModelRunOutput(OcrLineAssembler.FullText(read).Trim(), clock.Elapsed, load.Elapsed, null, null,
                sampler.PeakBytes, DescribeDevice(lease.Model.Device));
        }, ct);

    /// <inheritdoc />
    public async Task ReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            // Each call's lease is released when it ends; this frees the models no lease holds, so the next model in a
            // sequential run has the memory.
            await Ai.Host.UnloadIdleModelsAsync(ct).ConfigureAwait(false);
            IdrakModelHost.ReleaseMemory();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogDebug(ex, "Releasing arena models failed.");
        }
    }

    private async Task<AiResult<ModelRunOutput>> RunAsync(
        string modelId,
        string action,
        Func<ProcessMemorySampler, Stopwatch, Task<ModelRunOutput>> body,
        CancellationToken ct)
    {
        if (!Settings.EnableAiFeatures)
        {
            return AiResult<ModelRunOutput>.NotConfigured(AiGuidance.AiOff("The model arena"));
        }

        if (string.IsNullOrWhiteSpace(modelId) || (!Directory.Exists(modelId) && !File.Exists(modelId)))
        {
            return AiResult<ModelRunOutput>.Fail($"The model '{modelId}' is not installed any more.");
        }

        try
        {
            using var sampler = ProcessMemorySampler.Start();
            var load = Stopwatch.StartNew();
            ModelRunOutput output = await body(sampler, load).ConfigureAwait(false);
            return AiResult<ModelRunOutput>.Ok(output with { PeakMemoryBytes = output.PeakMemoryBytes ?? sampler.PeakBytes });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Arena model {Model} failed to {Action}.", modelId, action);
            return AiResult<ModelRunOutput>.Fail($"{Path.GetFileName(modelId.TrimEnd('\\', '/'))} could not {action}: {IdrakErrors.Reason(ex)}");
        }
    }

    private static string DescribeDevice(object? device)
    {
        string text = device?.ToString() ?? "cpu";
        return string.Equals(text, "cpu", StringComparison.OrdinalIgnoreCase) ? "CPU" : text.ToUpperInvariant();
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }


    private static string StripFences(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        int firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return trimmed;
        }

        string inner = trimmed[(firstNewLine + 1)..];
        int lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? inner[..lastFence].Trim() : inner.Trim();
    }

    /// <summary>Samples the process's working set every 50 ms and keeps the highest value (the call's peak memory).</summary>
    internal sealed class ProcessMemorySampler : IDisposable
    {
        private readonly Process _process = Process.GetCurrentProcess();
        private readonly Timer _timer;
        private long _peak;
        private int _disposed;

        private ProcessMemorySampler()
        {
            Sample();
            _timer = new Timer(_ => Sample(), null, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50));
        }

        public static ProcessMemorySampler Start() => new();

        public long? PeakBytes
        {
            get
            {
                Sample();
                long peak = Interlocked.Read(ref _peak);
                return peak > 0 ? peak : null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            _timer.Dispose();
            _process.Dispose();
        }

        private void Sample()
        {
            if (Volatile.Read(ref _disposed) == 1)
            {
                return;
            }

            try
            {
                lock (_process)
                {
                    _process.Refresh();
                    long now = _process.WorkingSet64;
                    long seen;
                    while (now > (seen = Interlocked.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, now, seen) != seen)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                Debug.WriteLine(ex.Message);
            }
        }
    }
}
