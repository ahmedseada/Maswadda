using System.Diagnostics;
using System.Text.RegularExpressions;
using Idrak.Abstraction.Generation;
using Idrak.Audio.Abstractions;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Application.Arena;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Arena;

/// <summary>
/// <see cref="IModelRunner"/> over Maswadda's Idrak model host: loads the SPECIFIC model asked for (by path) on the device
/// Settings choose for its workload, runs it, and measures load time, latency, tokens/s, peak memory and the device.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: bind to E1's adapter base. Replace the direct <see cref="IdrakModelHost"/> loads and
/// <see cref="IdrakTextAssistant.GenerateChatTextAsync(PretrainedModel, string, string, int, float, IDraftModel?, Action{GenerationStats}?, CancellationToken)"/>
/// with E1's lease-by-path (ModelLease), IdrakChat.GenerateAsync and its shared FIM helper, and add CRNN line OCR
/// (E1's CrnnLineOcr) to <see cref="ReadImageTextAsync"/> beside the vision-language models.
/// </remarks>
public sealed partial class IdrakModelRunner : IModelRunner
{
    private const int TextFitContextTokens = 2048;

    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakModelHost _host;
    private readonly IModelFitAdvisorPort _fit;
    private readonly ILogger<IdrakModelRunner> _logger;
    private readonly IHardwareTelemetryPort? _telemetry;

    public IdrakModelRunner(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakModelHost host,
        IModelFitAdvisorPort fit,
        ILogger<IdrakModelRunner> logger,
        IHardwareTelemetryPort? telemetry = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _fit = fit ?? throw new ArgumentNullException(nameof(fit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _telemetry = telemetry;
    }

    /// <summary>The model roles that can do <paramref name="task"/>.</summary>
    public static IReadOnlyList<IdrakModelRole> RolesFor(ArenaTaskKind task) => task switch
    {
        ArenaTaskKind.Chat or ArenaTaskKind.QuestionAnswer => [IdrakModelRole.Chat, IdrakModelRole.Coding, IdrakModelRole.FillInMiddle],
        ArenaTaskKind.FillInMiddle => [IdrakModelRole.FillInMiddle, IdrakModelRole.Coding, IdrakModelRole.Chat],
        ArenaTaskKind.Transcription => [IdrakModelRole.SpeechWhisper],
        ArenaTaskKind.Ocr => [IdrakModelRole.VisionOcr],
        _ => []
    };

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default)
    {
        if (!_settings.Current.EnableAiFeatures)
        {
            return AiResult<IReadOnlyList<ArenaModelInfo>>.NotConfigured("Idrak") with
            {
                Message = "Turn on AI features in Settings → AI & Models to compare local models."
            };
        }

        IReadOnlyList<IdrakModelRole> roles = RolesFor(task);
        List<DiscoveredIdrakModel> models = [.. _locator.DiscoverInstalledModels().Where(m => roles.Contains(m.Role))];
        if (models.Count == 0)
        {
            return AiResult<IReadOnlyList<ArenaModelInfo>>.Ok([]);
        }

        int context = task is ArenaTaskKind.Transcription or ArenaTaskKind.Ocr ? 1024 : TextFitContextTokens;
        AiResult<IReadOnlyList<ModelFitAssessment>> fits = await _fit.AssessInstalledAsync(context, ct).ConfigureAwait(false);
        Dictionary<string, ModelFitAssessment> byPath = fits.IsSuccess
            ? fits.Value!.GroupBy(f => Normalize(f.Path), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, ModelFitAssessment>(StringComparer.OrdinalIgnoreCase);

        var list = new List<ArenaModelInfo>(models.Count);
        foreach (DiscoveredIdrakModel model in models)
        {
            long weights = IdrakModelLocator.EstimateWeightBytes(model);
            if (byPath.TryGetValue(Normalize(model.Path), out ModelFitAssessment? fit))
            {
                list.Add(new ArenaModelInfo(model.Path, model.Name, model.Role.ToString(), model.IsGguf, fit.ParameterCount,
                    fit.WeightBytes > 0 ? fit.WeightBytes : weights, fit.EstimatedBytes, fit.BudgetBytes, fit.DeviceName,
                    fit.Verdict, fit.Reason, fit.Suggestion));
            }
            else
            {
                list.Add(new ArenaModelInfo(model.Path, model.Name, model.Role.ToString(), model.IsGguf, null, weights, 0, 0, "CPU",
                    ModelFitVerdict.Unknown, fits.Message ?? "Its size could not be read."));
            }
        }

        return AiResult<IReadOnlyList<ArenaModelInfo>>.Ok(list);
    }

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "generate", async (sampler, load) =>
        {
            PretrainedModel model = await _host.GetOrLoadPretrainedAsync(modelId, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            load.Stop();
            GenerationStats? stats = null;
            var clock = Stopwatch.StartNew();
            string text = await IdrakTextAssistant.GenerateChatTextAsync(
                model, systemPrompt, userPrompt, options.MaxTokens, options.Temperature, draft: null, s => stats = s, ct).ConfigureAwait(false);
            clock.Stop();
            _telemetry?.RecordGenerationMetrics(stats?.TokensPerSecond ?? 0, Path.GetFileName(modelId));
            return new ModelRunOutput(StripThinking(text), clock.Elapsed, load.Elapsed, stats?.TokensPerSecond, stats?.GeneratedTokens,
                sampler.PeakBytes, DescribeDevice(model.Device));
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) =>
        RunAsync(modelId, "fill in the middle", async (sampler, load) =>
        {
            PretrainedModel model = await _host.GetOrLoadPretrainedAsync(modelId, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            load.Stop();
            int ctx = Math.Min(4096, model.MaxPositions);
            var clock = Stopwatch.StartNew();
            string text;
            GenerationStats? stats = null;

            if (model.Tokenizer is IPretrainedTokenizer tokenizer && FillInMiddleFormats.Detect(tokenizer) is { } format)
            {
                IFillInMiddlePrompt prompt = FillInMiddleFormats.Create(format, new FillInMiddleContext(tokenizer, prefix, suffix));
                GenerationOptions generation = FillInMiddleFormats.Options(prompt, new GenerationOptions
                {
                    Temperature = options.Temperature,
                    TopK = options.Temperature <= 0f ? 1 : 20,
                    TopP = options.Temperature <= 0f ? 1f : 0.95f,
                    RepeatPenalty = 1.05f,
                    NumPredict = options.MaxTokens,
                    NumCtx = ctx
                });
                TextGenerator generator = model.CreateGenerator(contextLength: ctx);
                generator.KeepCache = false;
                try
                {
                    var (generated, _, genStats) = await generator.GenerateAsync(prompt.Text, generation, ct).ConfigureAwait(false);
                    text = generated;
                    stats = genStats;
                }
                finally
                {
                    generator.ReleaseCache();
                }
            }
            else
            {
                // A model without fill-in-the-middle tokens gets the same request as a chat prompt.
                text = StripFences(await IdrakTextAssistant.GenerateChatTextAsync(
                    model,
                    "You are a code completion engine. Output only the missing code with no markdown fences or explanation.",
                    $"Fill in the missing {language ?? "code"} between PREFIX and SUFFIX. Return only the inserted lines.\n\nPREFIX:\n{prefix}\n\nSUFFIX:\n{suffix}",
                    options.MaxTokens,
                    options.Temperature,
                    draft: null,
                    s => stats = s,
                    ct).ConfigureAwait(false));
            }

            clock.Stop();
            return new ModelRunOutput(StripThinking(text), clock.Elapsed, load.Elapsed, stats?.TokensPerSecond, stats?.GeneratedTokens,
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
                throw new NotSupportedException($"Unsupported audio format for '{Path.GetFileName(audioPath)}'. Supported: {string.Join(", ", AudioCodecs.Extensions)}.");
            }

            ISpeechRecognizer recognizer = await _host.GetOrLoadSpeechAsync(modelId, ct).ConfigureAwait(false);
            load.Stop();
            var clock = Stopwatch.StartNew();
            AudioData audio = await Task.Run(() => AudioCodecs.Decode(audioPath), ct).ConfigureAwait(false);

            // The same language rule for every model keeps the comparison fair.
            string? language = options.Language
                ?? (_settings.Current.DefaultRtlText && recognizer.Languages.Contains("ar") ? "ar" : null);
            var transcription = new TranscriptionOptions
            {
                Language = language,
                Task = "transcribe",
                Timestamps = false,
                Beams = 1,
                BFloat16 = recognizer.Device.IsGpu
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

            PretrainedModel model = await _host.GetOrLoadPretrainedAsync(modelId, IdrakWorkloadKind.Vision, isTinyOrFim: false, ct).ConfigureAwait(false);
            load.Stop();
            if (model.Vision is null)
            {
                throw new NotSupportedException($"'{Path.GetFileName(modelId.TrimEnd('\\', '/'))}' has no vision encoder, so it can't read images.");
            }

            var clock = Stopwatch.StartNew();
            ChatImage image = await Task.Run(() => ChatImage.FromFile(imagePath), ct).ConfigureAwait(false);
            const string prompt = "Extract all visible text faithfully (Arabic or English), preserving line breaks. Return only the text.";
            ImageReading reading = await Task.Run(() =>
            {
                using var reader = new ImageReader(model, new ImageReaderOptions
                {
                    ContextLength = Math.Min(4096, model.MaxPositions),
                    KeepCache = false
                });
                return reader.Read(new ImageReadRequest(image, prompt) { MaxTokens = Math.Max(options.MaxTokens, 256) }, cancellationToken: ct);
            }, ct).ConfigureAwait(false);
            clock.Stop();
            return new ModelRunOutput(reading.Text.Trim(), clock.Elapsed, load.Elapsed, reading.Stats?.TokensPerSecond, reading.Stats?.GeneratedTokens,
                sampler.PeakBytes, DescribeDevice(model.Device));
        }, ct);

    /// <inheritdoc />
    public async Task ReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            // WAVE2-MERGE: E1's host releases one lease; until then free every non-pinned model (they reload on demand).
            await _host.UnloadIdleModelsAsync(ct).ConfigureAwait(false);
            GC.Collect();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Releasing arena models failed.");
        }
    }

    private async Task<AiResult<ModelRunOutput>> RunAsync(
        string modelId,
        string action,
        Func<ProcessMemorySampler, Stopwatch, Task<ModelRunOutput>> body,
        CancellationToken ct)
    {
        if (!_settings.Current.EnableAiFeatures)
        {
            return AiResult<ModelRunOutput>.NotConfigured("Idrak") with
            {
                Message = "Turn on AI features in Settings → AI & Models to run local models."
            };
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
            _logger.LogWarning(ex, "Arena model {Model} failed to {Action}.", modelId, action);
            return AiResult<ModelRunOutput>.Fail($"{Path.GetFileName(modelId.TrimEnd('\\', '/'))} could not {action}: {ex.Message}");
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

    private static string StripThinking(string text) => ThinkBlock().Replace(text ?? string.Empty, string.Empty).Trim();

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

    [GeneratedRegex(@"<think>[\s\S]*?(</think>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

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
