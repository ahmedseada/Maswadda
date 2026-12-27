using Idrak.Abstraction.Generation;
using Idrak.Audio.Abstractions;
using Idrak.Abstraction.Retrieval;
using Idrak.Models;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ai;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>The services every Idrak adapter needs, injected as one.</summary>
public sealed class IdrakAiContext(
    ISettingsService settings,
    IdrakModelLocator locator,
    IdrakModelHost host,
    IdrakFeatureReadinessService readiness,
    IOperationTracker operations,
    ILoggerFactory loggerFactory,
    IHardwareTelemetryPort? telemetry = null,
    IAiPromptComposer? prompts = null)
{
    public ISettingsService Settings { get; } = settings ?? throw new ArgumentNullException(nameof(settings));
    public IdrakModelLocator Locator { get; } = locator ?? throw new ArgumentNullException(nameof(locator));
    public IdrakModelHost Host { get; } = host ?? throw new ArgumentNullException(nameof(host));
    public IdrakFeatureReadinessService Readiness { get; } = readiness ?? throw new ArgumentNullException(nameof(readiness));
    public IOperationTracker Operations { get; } = operations ?? throw new ArgumentNullException(nameof(operations));
    public ILoggerFactory LoggerFactory { get; } = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    public IHardwareTelemetryPort? Telemetry { get; } = telemetry;

    /// <summary>The one prompt assembler (pad persona + task + context, K2's L3.26); no persona when none is registered.</summary>
    public IAiPromptComposer Prompts { get; } = prompts ?? AiPromptComposer.WithoutPersona;
}

/// <summary>
/// The shared base of every Idrak AI adapter. <see cref="RunAsync{T}"/> checks the feature's readiness first (AI on, its
/// switch on, its model installed; see
/// <see cref="AiReadinessEvaluator"/>) and, when it cannot run, returns the plain reason and fix instead of failing. When it
/// can, it resolves the model from Settings, tracks progress, honours cancellation, and turns exceptions into accurate
/// messages.
/// </summary>
public abstract class IdrakAiServiceBase
{
    // Idrak leaves its loop stop off (0); on here, a phrase written this many times in a row ends the reply.
    private const int RepeatStop = 4;

    protected IdrakAiServiceBase(IdrakAiContext ai)
    {
        Ai = ai ?? throw new ArgumentNullException(nameof(ai));
        Logger = ai.LoggerFactory.CreateLogger(GetType());
    }

    protected IdrakAiContext Ai { get; }

    protected ILogger Logger { get; }

    protected AppSettings Settings => Ai.Settings.Current;

    /// <summary>The NotConfigured result for a readiness that cannot run (its message, and the model whose download fixes it).</summary>
    protected static AiResult<T> NotReady<T>(AiFeatureReadiness readiness)
    {
        ArgumentNullException.ThrowIfNull(readiness);
        return AiResult<T>.NotConfigured(readiness.Message) with
        {
            MissingModelKey = readiness.Fix?.Kind == AiFixKind.DownloadModel ? readiness.Fix.ModelKey : null
        };
    }

    /// <summary>
    /// Runs <paramref name="body"/> for <paramref name="feature"/> after the readiness gate, with progress tracking under
    /// the feature's name, cancellation and error mapping. The run's <see cref="AiRun.Model"/> is the model from Settings
    /// (null when the feature needs none or runs with its fallback). With <paramref name="hasOwnModel"/> the user chose an
    /// installed model for this run, so the model from Settings may be missing; AI must still be on.
    /// </summary>
    protected async Task<AiResult<T>> RunAsync<T>(AiFeatureId feature, string? detail, Func<AiRun, Task<AiResult<T>>> body, CancellationToken ct, bool hasOwnModel = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        AiFeatureReadiness readiness = Ai.Readiness.Check(feature);
        bool onlyTheModel = readiness.State is AiReadinessState.ModelMissing;
        if (!readiness.CanRun && !(hasOwnModel && onlyTheModel))
        {
            return NotReady<T>(readiness);
        }

        AiFeatureDescriptor descriptor = AiFeatureCatalog.Get(feature);
        DiscoveredIdrakModel? model = readiness.State == AiReadinessState.Ready ? Ai.Readiness.ResolveModel(feature) : null;
        using IOperationHandle op = Ai.Operations.Begin(descriptor.DisplayName, detail ?? model?.Name, 5);
        var run = new AiRun(this, descriptor, op, model, readiness, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            AiResult<T> result = await body(run).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                op.Complete(result.Message ?? "Done");
            }
            else
            {
                op.Fail(result.Message ?? $"{descriptor.DisplayName} did not finish.");
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            op.Fail(AiGuidance.Cancelled(descriptor.DisplayName));
            return AiResult<T>.Fail(AiGuidance.Cancelled(descriptor.DisplayName));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Feature} failed.", descriptor.DisplayName);
            string message = IdrakErrors.Failed(descriptor.DisplayName, ex);
            op.Fail(message, ex);
            return AiResult<T>.Fail(message);
        }
    }

    /// <summary>
    /// Generates chat text through the single prompt path: the task's system prompt is wrapped with the pad persona by
    /// <see cref="IAiPromptComposer"/> (unless <paramref name="personaKind"/> is null: the prompt is already composed, or the
    /// task must not be steered), and the reply's script is checked (L1.04). A task that fixes its output language
    /// (<paramref name="expectedScript"/>: translation, formal Arabic) keeps it; otherwise the persona's language becomes the
    /// expected script. When an unexpected script slips in it regenerates once with a stronger instruction, then strips
    /// what is left; a reply Idrak stopped as a loop (<see cref="GenerationOptions.RepeatStop"/>) is regenerated greedily.
    /// <paramref name="preview"/> gets each attempt's text as it is written, and an empty text when an attempt is dropped.
    /// </summary>
    protected internal async Task<string> GenerateGuardedAsync(
        PretrainedModel model,
        string modelName,
        string system,
        string user,
        string? referenceText,
        string? expectedScript,
        int maxTokens,
        float temperature,
        CancellationToken ct,
        AiPromptKind? personaKind = AiPromptKind.Prose,
        IProgress<string>? preview = null)
    {
        if (personaKind is { } kind)
        {
            AiComposedPrompt composed = Ai.Prompts.ComposeSystem(system, expectedScript is null ? kind : AiPromptKind.LanguageFixed);
            system = composed.SystemPrompt;
            expectedScript ??= composed.ExpectedScript;
        }

        (string reply, string? doneReason) = await GenerateReplyAsync(model, modelName, system, user, maxTokens, temperature, ct, preview: preview).ConfigureAwait(false);
        if (doneReason == "repetition")
        {
            // Idrak stopped a loop and keeps the repeated text: once more, greedy, with a stronger repeat penalty.
            Logger.LogInformation("Repeating reply from {Model} stopped; regenerating greedily.", modelName);
            preview?.Report(string.Empty);
            (reply, _) = await GenerateReplyAsync(model, modelName, system, user, maxTokens, 0f, ct, repeatPenalty: 1.2f, preview: preview).ConfigureAwait(false);
        }

        ScriptDriftReport drift = ScriptDriftGuard.CheckDrift(reply, referenceText, expectedScript);
        if (!drift.HasUnexpectedDrift)
        {
            return reply;
        }

        Logger.LogInformation("Script drift ({Warning}); regenerating once.", drift.WarningMessage);
        preview?.Report(string.Empty);
        string target = expectedScript ?? (ScriptDriftGuard.IsPrimarilyArabic(referenceText) ? "Arabic" : "English");
        string nudged = await GenerateAsync(
            model,
            modelName,
            $"{system} IMPORTANT: Write prose strictly in {target} script only; avoid {drift.UnexpectedScript} characters.",
            user,
            maxTokens,
            Math.Min(temperature, 0.2f),
            ct,
            preview).ConfigureAwait(false);
        ScriptDriftReport second = ScriptDriftGuard.CheckDrift(nudged, referenceText, expectedScript);
        return second.HasUnexpectedDrift ? ScriptDriftGuard.StripUnexpectedScriptRuns(nudged, second) : nudged;
    }

    /// <summary>Generates chat text with the shared settings (Idrak's defaults and its loop stop) and records the speed.</summary>
    protected internal async Task<string> GenerateAsync(
        PretrainedModel model,
        string modelName,
        string system,
        string user,
        int maxTokens,
        float temperature,
        CancellationToken ct,
        IProgress<string>? preview = null) =>
        (await GenerateReplyAsync(model, modelName, system, user, maxTokens, temperature, ct, preview: preview).ConfigureAwait(false)).Text;

    /// <summary>As <see cref="GenerateAsync"/>, with Idrak's reason for the end of the reply.</summary>
    protected async Task<(string Text, string? DoneReason)> GenerateReplyAsync(
        PretrainedModel model,
        string modelName,
        string system,
        string user,
        int maxTokens,
        float temperature,
        CancellationToken ct,
        float repeatPenalty = 1.05f,
        IProgress<string>? preview = null,
        bool think = false)
    {
        (string text, GenerationStats? stats, string? doneReason) = await IdrakChat
            .GenerateAsync(model, system, user, maxTokens, temperature, IdrakModelHost.ContextLength, ct, repeatPenalty: repeatPenalty, repeatStop: RepeatStop, preview: preview, think: think)
            .ConfigureAwait(false);
        if (stats is not null)
        {
            Ai.Telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, modelName);
        }

        return (text, doneReason);
    }

    /// <summary>The embedder when search by meaning can run here, else null and the readiness message as the notice.</summary>
    private protected (IEmbedder? Embedder, string? Id, string? ModelName, string? Notice) ResolveEmbedder(AiFeatureId feature)
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(feature);
        if (readiness.State != AiReadinessState.Ready || Ai.Readiness.ResolveModel(feature) is not { } model)
        {
            return (null, null, null, readiness.Message);
        }

        return (new LeasingEmbedder(Ai.Host, model.Path), EmbedderId(model.Path), model.Name, null);
    }

    // The model's folder and its newest file: replacing the weights in place makes it another model for the saved vectors.
    private static string EmbedderId(string path)
    {
        IEnumerable<FileInfo> files = Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles() : [new FileInfo(path)];
        return $"{path}|{files.Max(f => (DateTime?)f.LastWriteTimeUtc)?.Ticks}";
    }

    internal IdrakModelHost HostForRun => Ai.Host;
}

/// <summary>One running feature call: its progress handle, its model, and loaders that lease that model on its device.</summary>
public sealed class AiRun
{
    private readonly IdrakAiServiceBase _owner;
    private readonly AiFeatureDescriptor _feature;

    internal AiRun(IdrakAiServiceBase owner, AiFeatureDescriptor feature, IOperationHandle operation, DiscoveredIdrakModel? model, AiFeatureReadiness readiness, CancellationToken token)
    {
        _owner = owner;
        _feature = feature;
        Operation = operation;
        Model = model;
        Readiness = readiness;
        Token = token;
    }

    public string FeatureName => _feature.DisplayName;

    public IOperationHandle Operation { get; }

    /// <summary>The model from Settings for the feature, or null (no slot, or the fallback runs).</summary>
    public DiscoveredIdrakModel? Model { get; }

    public AiFeatureReadiness Readiness { get; }

    public CancellationToken Token { get; }

    /// <summary>The model, which a feature without a fallback always has once the gate passed.</summary>
    public DiscoveredIdrakModel RequireModel() =>
        Model ?? throw new InvalidOperationException($"{FeatureName} has no model although its readiness check passed.");

    public void Report(double percent, string detail) => Operation.Report(percent, detail);

    /// <summary>
    /// Leases the run's decoder on its slot's device, reporting the load between 10% and 40%. <paramref name="modelPath"/> is
    /// an installed model the user chose for this one run instead of the one from Settings; <paramref name="context"/> as in
    /// <see cref="IdrakModelHost.LeaseTextAsync"/>, and so are <paramref name="chosen"/> and <paramref name="dropWhenCancelled"/>.
    /// </summary>
    public Task<ModelLease<PretrainedModel>> LeaseTextAsync(string? modelPath = null, int? context = null, ChatLoadSettings? chosen = null, bool dropWhenCancelled = false, IProgress<double>? loading = null)
    {
        string path = modelPath ?? RequireModel().Path;
        string name = modelPath is null ? RequireModel().Name : ModelNames.Of(modelPath);
        Report(10, $"Loading {name}");
        var progress = new Progress<double>(f =>
        {
            Operation.Report(10 + 30 * f, $"Loading {name} ({f:P0})");
            loading?.Report(f);
        });
        AiModelSlot slot = _feature.Slot switch
        {
            AiModelSlot.None => AiModelSlot.Chat,
            AiModelSlot.CodeHelp when Model is { } own => ModelRoles.SlotFor(own.Role), // the device of the model's own kind, so it is not loaded twice
            AiModelSlot.PadAgent => AiModelSlot.Chat, // the device of the chats, so one model is not loaded twice
            _ => _feature.Slot
        };
        return _owner.HostForRun.LeaseTextAsync(path, progress, Token, slot, context, chosen, dropWhenCancelled);
    }

    public Task<ModelLease<ISpeechRecognizer>> LeaseSpeechAsync()
    {
        DiscoveredIdrakModel model = RequireModel();
        Report(15, $"Loading {model.Name}");
        return _owner.HostForRun.LeaseSpeechAsync(model.Path, Token);
    }

    public Task<ModelLease<PretrainedEncoderModel>> LeaseEncoderAsync()
    {
        DiscoveredIdrakModel model = RequireModel();
        Report(15, $"Loading {model.Name}");
        return _owner.HostForRun.LeaseEncoderAsync(model.Path, Token);
    }

    public Task<ModelLease<CrnnRecognizer>> LeaseCrnnAsync()
    {
        DiscoveredIdrakModel model = RequireModel();
        Report(15, $"Loading {model.Name}");
        return _owner.HostForRun.LeaseCrnnAsync(model.Path, Token);
    }

    /// <summary>
    /// Leases the run's decoder and generates one reply through the base's single prompt path (pad persona composed for
    /// <paramref name="personaKind"/>; null skips the persona), script-guarded.
    /// </summary>
    public async Task<string> ChatAsync(
        string system,
        string user,
        int maxTokens,
        float temperature,
        string? referenceText = null,
        string? expectedScript = null,
        AiPromptKind? personaKind = AiPromptKind.Prose,
        IProgress<string>? preview = null,
        string? modelPath = null)
    {
        using ModelLease<PretrainedModel> lease = await LeaseTextAsync(modelPath).ConfigureAwait(false);
        Report(50, "Generating");
        return await _owner.GenerateGuardedAsync(lease.Model, lease.Name, system, user, referenceText, expectedScript, maxTokens, temperature, Token, personaKind, preview).ConfigureAwait(false);
    }
}
