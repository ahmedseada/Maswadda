using Maswadda.Application.Ports;

namespace Maswadda.Application.StagedWriting;

// WAVE2-MERGE: E1 (ai-core) adds model tiers (Tiny default / Standard / Large) and the shared can-run check to the Idrak
// adapter base. When it lands, build CoderModelOption from E1's tier and verdict instead of IdrakStagedCodeModel's local
// rules, and bind the chosen model to E1's per-feature model setting ("Staged code writer").

/// <summary>Model tier (rule 5): Tiny is the default and runs anywhere; larger tiers are opt-in.</summary>
public enum CoderModelTier
{
    Tiny = 0,
    Standard = 1,
    Large = 2
}

/// <summary>An installed model the staged writer can use, with an honest note on fit and quality.</summary>
/// <param name="Id">Stable id (the model path).</param>
/// <param name="DisplayName">Name shown in the picker.</param>
/// <param name="Tier">Tiny / Standard / Large.</param>
/// <param name="WeightBytes">Size of the weights on disk (0 when unknown).</param>
/// <param name="IsCoder">True for a code-tuned model (e.g. Qwen2.5-Coder).</param>
/// <param name="CanRun">False when the machine lacks the memory for it.</param>
/// <param name="FitNote">"Can run: needs ~1.2 GB, 9.8 GB free" or why it cannot run.</param>
/// <param name="QualityNote">What to expect from this size of model.</param>
/// <param name="IsDefault">The model picked when the user has not chosen one.</param>
public sealed record CoderModelOption(
    string Id,
    string DisplayName,
    CoderModelTier Tier,
    long WeightBytes,
    bool IsCoder,
    bool CanRun,
    string FitNote,
    string QualityNote,
    bool IsDefault)
{
    public string Label => $"{DisplayName} · {Tier}{(IsCoder ? " coder" : string.Empty)}{(CanRun ? string.Empty : " · can't run here")}";

    public override string ToString() => Label;
}

/// <summary>The models on offer, or why none can be used.</summary>
/// <param name="Models">Installed text models, best first.</param>
/// <param name="UnavailableReason">When AI is off or no model is installed: what is wrong and how to fix it.</param>
public sealed record CoderModelCatalog(IReadOnlyList<CoderModelOption> Models, string? UnavailableReason)
{
    /// <summary>The Tiny model picked by default; null when only opt-in (larger) models are installed.</summary>
    public CoderModelOption? Default => Models.FirstOrDefault(m => m.IsDefault);
}

/// <summary>The local coder model behind the staged writer's plan and per-file writing (one call per user click).</summary>
public interface IStagedCodeModel
{
    Task<CoderModelCatalog> ListModelsAsync(CancellationToken ct = default);

    /// <summary>One chat turn; <paramref name="partialReply"/> receives the reply so far while it streams.</summary>
    Task<AiResult<string>> GenerateAsync(
        string modelId,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        IProgress<string>? partialReply = null,
        CancellationToken ct = default);
}

/// <summary>Used when no AI adapter is registered: explains how to get a model, writes nothing.</summary>
public sealed class UnavailableStagedCodeModel : IStagedCodeModel
{
    public const string Reason = "No local AI is set up. Turn on AI in Settings and install a coder model (Qwen2.5-Coder-0.5B, about 1 GB) to let Maswadda draft the plan and files. You can still write them yourself and ask Claude Code to review.";

    public Task<CoderModelCatalog> ListModelsAsync(CancellationToken ct = default) =>
        Task.FromResult(new CoderModelCatalog([], Reason));

    public Task<AiResult<string>> GenerateAsync(
        string modelId,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        IProgress<string>? partialReply = null,
        CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Fail(Reason));
}
