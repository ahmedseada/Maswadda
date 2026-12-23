using System.Diagnostics;
using System.Text;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="IStagedCodeModel"/> on Idrak: lists installed text models with a tier (Tiny default; Standard and Large
/// opt-in), a can-run verdict and an honest quality note, and streams one chat turn per user click.
/// </summary>
// WAVE2-MERGE: E1 (ai-core) moves tiers, the can-run check and model leasing into the shared Idrak adapter base; build on
// it here (and drop the local TierOf / FitOf rules) when it lands.
public sealed class IdrakStagedCodeModel : IStagedCodeModel
{
    /// <summary>Above this a model is Large (about a 4B model in bfloat16).</summary>
    public const long StandardTierMaxBytes = 8L * 1024 * 1024 * 1024;

    private const int ContextTokens = 8192;

    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakModelHost _host;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakStagedCodeModel> _logger;
    private readonly IModelFitAdvisorPort? _fitAdvisor;

    public IdrakStagedCodeModel(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakModelHost host,
        IOperationTracker operations,
        ILogger<IdrakStagedCodeModel> logger,
        IModelFitAdvisorPort? fitAdvisor = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _fitAdvisor = fitAdvisor;
    }

    public async Task<CoderModelCatalog> ListModelsAsync(CancellationToken ct = default)
    {
        AppSettings settings = _settings.Current;
        if (!settings.EnableAiFeatures)
        {
            return new CoderModelCatalog([],
                "AI features are off. Turn on AI in Settings to let a local model draft the plan and the files. You can still write them yourself and ask Claude Code to review.");
        }

        List<DiscoveredIdrakModel> installed = await Task.Run(() => _locator.DiscoverInstalledModels()
            .Where(m => m.Role is IdrakModelRole.Coding or IdrakModelRole.Chat or IdrakModelRole.FillInMiddle)
            .ToList(), ct).ConfigureAwait(false);
        if (installed.Count == 0)
        {
            return new CoderModelCatalog([],
                $"No local text model is installed in {_locator.GetModelsRootDirectory()}. Install Qwen2.5-Coder-0.5B-Instruct (about 1 GB, Tiny tier, runs on any PC) from the AI models settings. You can still write the plan and files yourself and ask Claude Code to review.");
        }

        var options = new List<CoderModelOption>();
        foreach (DiscoveredIdrakModel model in installed)
        {
            ct.ThrowIfCancellationRequested();
            long bytes = IdrakModelLocator.EstimateWeightBytes(model);
            CoderModelTier tier = TierOf(bytes);
            bool isCoder = model.Role == IdrakModelRole.Coding || model.Name.Contains("coder", StringComparison.OrdinalIgnoreCase);
            (bool canRun, string fitNote) = await FitOfAsync(model, bytes, ct).ConfigureAwait(false);
            options.Add(new CoderModelOption(model.Path, model.Name, tier, bytes, isCoder, canRun, fitNote, QualityNote(tier, isCoder), IsDefault: false));
        }

        List<CoderModelOption> ordered = options
            .OrderByDescending(o => o.CanRun)
            .ThenBy(o => o.Tier)
            .ThenByDescending(o => o.IsCoder)
            .ThenByDescending(o => o.WeightBytes)
            .ToList();

        // Default (rule 5): the best Tiny model this machine can run, a coder when there is one. Larger tiers are opt-in.
        CoderModelOption? best = ordered.FirstOrDefault(o => o.CanRun && o.Tier == CoderModelTier.Tiny);
        if (best is not null)
        {
            ordered[ordered.IndexOf(best)] = best with { IsDefault = true };
        }

        string? note = best is null
            ? "No Tiny model is installed. Larger models are opt-in: pick one below if this PC can run it, or install Qwen2.5-Coder-0.5B-Instruct (about 1 GB)."
            : null;
        return new CoderModelCatalog(ordered, note);
    }

    public async Task<AiResult<string>> GenerateAsync(
        string modelId,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        IProgress<string>? partialReply = null,
        CancellationToken ct = default)
    {
        if (!_settings.Current.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak (AI features are off in Settings)");
        }

        DiscoveredIdrakModel? info = _locator.DiscoverInstalledModels()
            .FirstOrDefault(m => string.Equals(m.Path, modelId, StringComparison.OrdinalIgnoreCase));
        if (info is null)
        {
            return AiResult<string>.Fail("The chosen model is no longer installed. Refresh the model list.");
        }

        bool tiny = TierOf(IdrakModelLocator.EstimateWeightBytes(info)) == CoderModelTier.Tiny;
        using IOperationHandle op = _operations.Begin("Staged writer", $"Loading {info.Name}", 5);
        try
        {
            PretrainedModel model = await _host.GetOrLoadPretrainedAsync(info.Path, IdrakWorkloadKind.Text, isTinyOrFim: tiny, ct).ConfigureAwait(false);
            op.Report(20, $"Writing with {info.Name}");
            string reply = await StreamReplyAsync(model, systemPrompt, userPrompt, maxTokens, partialReply, op, ct).ConfigureAwait(false);
            op.Complete($"{info.Name} finished");
            return string.IsNullOrWhiteSpace(reply)
                ? AiResult<string>.Fail($"{info.Name} returned an empty reply.")
                : AiResult<string>.Ok(reply);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Staged writer generation failed with {Model}.", info.Name);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"{info.Name} failed: {ex.Message}");
        }
    }

    private static async Task<string> StreamReplyAsync(
        PretrainedModel model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        IProgress<string>? partialReply,
        IOperationHandle op,
        CancellationToken ct)
    {
        int contextLength = Math.Min(ContextTokens, model.MaxPositions);
        TextGenerator generator = model.CreateGenerator(contextLength: contextLength);
        generator.KeepCache = false;
        var options = new GenerationOptions
        {
            Temperature = 0.2f,
            TopK = 20,
            TopP = 0.95f,
            RepeatPenalty = 1.05f,
            NumPredict = maxTokens,
            NumCtx = contextLength
        };

        var reply = new StringBuilder();
        var throttle = Stopwatch.StartNew();
        int pieces = 0;
        void Report(string piece)
        {
            reply.Append(piece);
            pieces++;
            if (throttle.ElapsedMilliseconds >= 150)
            {
                throttle.Restart();
                partialReply?.Report(reply.ToString());
                op.Report(Math.Min(95, 20 + 75.0 * pieces / Math.Max(1, maxTokens)), $"{pieces} tokens written");
            }
        }

        try
        {
            if (model.ChatTemplate is not null)
            {
                var chat = new ChatGenerator(generator, model.ChatTemplate);
                var request = new ChatRequest([new ChatMessage("system", systemPrompt), new ChatMessage("user", userPrompt)], Think: false, Options: options);
                await foreach (ChatChunk chunk in chat.StreamAsync(request, ct).ConfigureAwait(false))
                {
                    if (chunk.Delta.Content.Length > 0)
                    {
                        Report(chunk.Delta.Content);
                    }
                }
            }
            else
            {
                string rawPrompt = $"{systemPrompt}\n\n{userPrompt}\n\nResponse:\n";
                await foreach (GenerationChunk chunk in generator.StreamAsync(rawPrompt, options, ct).ConfigureAwait(false))
                {
                    if (chunk.Text.Length > 0)
                    {
                        Report(chunk.Text);
                    }
                }
            }
        }
        finally
        {
            generator.ReleaseCache();
        }

        partialReply?.Report(reply.ToString());
        return reply.ToString();
    }

    /// <summary>Tiny ≤ the tiny-model limit (about 1B parameters), Standard ≤ 8 GB of weights, Large above.</summary>
    public static CoderModelTier TierOf(long weightBytes) =>
        weightBytes <= IdrakModelLocator.TinyModelMaxBytes ? CoderModelTier.Tiny
        : weightBytes <= StandardTierMaxBytes ? CoderModelTier.Standard
        : CoderModelTier.Large;

    public static string QualityNote(CoderModelTier tier, bool isCoder) => tier switch
    {
        CoderModelTier.Tiny => isCoder
            ? "Tiny coder: fine for small, single-file edits, often incomplete or wrong on bigger changes. Review every diff and let Claude Code audit before applying."
            : "Tiny general model: weak at code. Expect rough drafts; review every diff and let Claude Code audit before applying.",
        CoderModelTier.Standard => "Standard tier (opt-in): better plans and code, but slower and needs more memory. Still review every diff.",
        _ => "Large tier (opt-in): the best local quality, needs a strong machine and is slow on CPU. Still review every diff."
    };

    private async Task<(bool CanRun, string Note)> FitOfAsync(DiscoveredIdrakModel model, long bytes, CancellationToken ct)
    {
        if (_fitAdvisor is not null)
        {
            try
            {
                AiResult<ModelFitAssessment> assessment = await _fitAdvisor.AssessAsync(model.Path, ContextTokens, ct).ConfigureAwait(false);
                if (assessment.IsSuccess && assessment.Value is { } fit && fit.Verdict != ModelFitVerdict.Unknown)
                {
                    bool canRun = fit.Verdict != ModelFitVerdict.TooBig;
                    string note = (canRun ? "Can run here: " : "Can't run here: ") + fit.Reason
                        + (fit.Suggestion is { Length: > 0 } suggestion ? " " + suggestion : string.Empty);
                    return (canRun, note);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Model fit check failed for {Model}; using the memory estimate.", model.Name);
            }
        }

        long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        long needed = (long)(bytes * 1.3) + 512L * 1024 * 1024;
        bool fits = available <= 0 || needed < available * 0.8;
        string memory = $"needs about {Gb(needed)}, this PC has {Gb(available)}";
        return fits
            ? (true, $"Can run here: {memory}.")
            : (false, $"Can't run here: {memory}. Pick a smaller model (Tiny tier).");
    }

    private static string Gb(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
}
