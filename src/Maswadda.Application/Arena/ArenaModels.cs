using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Arena;

/// <summary>What the local model arena compares models on (L4.10).</summary>
public enum ArenaTaskKind
{
    /// <summary>Chat, rewrite or summarize prompts built from cards; judged by blind vote (and word F1 when a reference card is linked).</summary>
    Chat = 0,

    /// <summary>Questions from Q/A cards; exact match and word F1 against the reference answer.</summary>
    QuestionAnswer = 1,

    /// <summary>Audio cards; word and character error rate against a linked reference transcript.</summary>
    Transcription = 2,

    /// <summary>Image cards; character error rate against linked ground-truth text.</summary>
    Ocr = 3,

    /// <summary>Code cards with held-out lines; exact and line-prefix match of the filled-in middle.</summary>
    FillInMiddle = 4
}

/// <summary>A score as a ratio so scores of many answers add up the way the metric means (Idrak's <c>TuningScore</c>).</summary>
/// <param name="Numerator">What was counted (errors, matches).</param>
/// <param name="Denominator">What it is counted out of (reference characters or words, or 1 per answer).</param>
public readonly record struct MetricScore(double Numerator, double Denominator)
{
    /// <summary>Numerator over denominator; for an empty reference 0 when nothing was counted and 1 otherwise.</summary>
    public double Value => Denominator > 0 ? Numerator / Denominator : Numerator > 0 ? 1 : 0;

    public static MetricScore operator +(MetricScore a, MetricScore b) => new(a.Numerator + b.Numerator, a.Denominator + b.Denominator);
}

/// <summary>One installed model as the arena sees it, with the can-run facts of the model-fit check (S-F1).</summary>
/// <param name="Id">The model's folder or .gguf path (what a runner loads).</param>
/// <param name="Name">Display name.</param>
/// <param name="Role">Detected role (Chat, Coding, FillInMiddle, SpeechWhisper, VisionOcr …).</param>
/// <param name="IsGguf">Whether it is a single .gguf file.</param>
/// <param name="ParameterCount">Weights, when the headers say.</param>
/// <param name="WeightBytes">Weight bytes on disk.</param>
/// <param name="EstimatedBytes">Memory it needs when loaded (weights, cache, overhead); 0 when unknown.</param>
/// <param name="BudgetBytes">Memory the device offers AI work; 0 when unknown.</param>
/// <param name="DeviceName">The device the estimate is for.</param>
/// <param name="FitVerdict">The can-run verdict.</param>
/// <param name="FitReason">One sentence a user can read.</param>
/// <param name="FitSuggestion">How to make it fit, when there is a way.</param>
public sealed record ArenaModelInfo(
    string Id,
    string Name,
    string Role,
    bool IsGguf,
    long? ParameterCount,
    long WeightBytes,
    long EstimatedBytes,
    long BudgetBytes,
    string DeviceName,
    ModelFitVerdict FitVerdict,
    string FitReason,
    string? FitSuggestion = null)
{
    /// <summary>Whisper and other encoder-style models are judged by smaller limits than decoders.</summary>
    public bool IsSpeechModel => Role.StartsWith("Speech", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A model offered for a run: enabled, or listed but disabled with the reason (tier or can-run check).</summary>
public sealed record ArenaCandidate(ArenaModelInfo Model, bool IsEnabled, string? DisabledReason, AiModelTier RequiredTier);

/// <summary>One thing every model answers: a prompt, a question, an audio or image file, or a code hole.</summary>
/// <param name="Id">Stable within a run (the source card id, with a suffix when one card yields several inputs).</param>
/// <param name="Task">The task the input belongs to.</param>
/// <param name="Title">Short label (the card title, plus the question or hole position).</param>
/// <param name="Text">The prompt or question text; for FIM the code with the hole marked; for media a caption.</param>
/// <param name="FilePath">Audio or image file for transcription and OCR.</param>
/// <param name="Prefix">FIM: the code before the hole.</param>
/// <param name="Suffix">FIM: the code after the hole.</param>
/// <param name="Language">FIM: the code card's language.</param>
/// <param name="Reference">The expected answer, transcript, text or held-out lines; null when the card has none.</param>
/// <param name="ReferenceTitle">Where the reference came from (the linked card's title).</param>
/// <param name="SourceCardIds">The cards the input was built from.</param>
public sealed record ArenaInput(
    string Id,
    ArenaTaskKind Task,
    string Title,
    string Text,
    string? FilePath,
    string? Prefix,
    string? Suffix,
    string? Language,
    string? Reference,
    string? ReferenceTitle,
    IReadOnlyList<Guid> SourceCardIds)
{
    public bool HasReference => !string.IsNullOrWhiteSpace(Reference);
}

/// <summary>Settings shared by every model in a run (identical settings make the comparison fair).</summary>
/// <param name="MaxTokens">Most tokens each model may generate per input.</param>
/// <param name="Temperature">Sampling temperature; 0 (greedy) makes runs repeatable.</param>
/// <param name="Instruction">Chat task: the instruction each card is sent with.</param>
/// <param name="AllowParallel">Run models side by side when the can-run check says they fit in memory together.</param>
/// <param name="FimHeldOutLines">FIM: lines held out per hole.</param>
/// <param name="MaxInputs">Most inputs per run.</param>
public sealed record ArenaRunSettings(
    int MaxTokens = 256,
    float Temperature = 0f,
    string? Instruction = null,
    bool AllowParallel = false,
    int FimHeldOutLines = 1,
    int MaxInputs = 24);

/// <summary>A model that took part in a run.</summary>
public sealed record ArenaRunModel(string Id, string Name, string Role, long? ParameterCount);

/// <summary>One model's answer to one input, with timing and scores.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="InputId">The input.</param>
/// <param name="Text">The output (empty when it failed).</param>
/// <param name="Error">Why it failed, when it did.</param>
/// <param name="LatencyMs">Inference time, excluding the model load.</param>
/// <param name="LoadMs">Time spent loading the model for this input (0 when it was already loaded).</param>
/// <param name="TokensPerSecond">Generation speed, when the runtime reports it.</param>
/// <param name="GeneratedTokens">Tokens generated, when known.</param>
/// <param name="PeakMemoryBytes">Peak process (or device) memory during the call.</param>
/// <param name="Device">The device the model ran on.</param>
/// <param name="Metrics">Scores against the reference by metric name (empty without a reference).</param>
public sealed record ArenaOutput(
    string ModelId,
    string InputId,
    string Text,
    string? Error,
    double LatencyMs,
    double LoadMs,
    double? TokensPerSecond,
    int? GeneratedTokens,
    long? PeakMemoryBytes,
    string Device,
    IReadOnlyDictionary<string, MetricScore> Metrics)
{
    public bool Succeeded => Error is null;
}

/// <summary>A blind A/B vote's outcome. Left and right are the positions the outputs were shown in.</summary>
public enum ArenaVoteChoice
{
    Left = 0,
    Right = 1,
    Tie = 2,
    BothBad = 3
}

/// <summary>One blind vote between two models' outputs for one input.</summary>
public sealed record ArenaVote(string InputId, string LeftModelId, string RightModelId, ArenaVoteChoice Choice, DateTimeOffset At)
{
    public string? WinnerId => Choice switch
    {
        ArenaVoteChoice.Left => LeftModelId,
        ArenaVoteChoice.Right => RightModelId,
        _ => null
    };

    public string? LoserId => Choice switch
    {
        ArenaVoteChoice.Left => RightModelId,
        ArenaVoteChoice.Right => LeftModelId,
        _ => null
    };

    public bool Involves(string modelId) =>
        string.Equals(LeftModelId, modelId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(RightModelId, modelId, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A finished arena run, persisted for the leaderboard.</summary>
public sealed record ArenaRunRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ArenaTaskKind Task { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Guid? BoardId { get; init; }
    public string? BoardTitle { get; init; }
    public ArenaRunSettings Settings { get; init; } = new();
    public string ScheduleSummary { get; init; } = string.Empty;
    public IReadOnlyList<ArenaRunModel> Models { get; init; } = [];
    public IReadOnlyList<ArenaInput> Inputs { get; init; } = [];
    public IReadOnlyList<ArenaOutput> Outputs { get; init; } = [];
    public IReadOnlyList<ArenaVote> Votes { get; init; } = [];
    public bool WasCancelled { get; init; }

    public ArenaOutput? OutputFor(string modelId, string inputId) =>
        Outputs.FirstOrDefault(o => string.Equals(o.ModelId, modelId, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(o.InputId, inputId, StringComparison.Ordinal));

    public string ModelName(string modelId) =>
        Models.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))?.Name ?? modelId;
}

/// <summary>Progress of a run, for the arena window.</summary>
public sealed record ArenaProgress(int Done, int Total, string Message, ArenaOutput? Latest = null)
{
    public double Percent => Total <= 0 ? 0 : Math.Clamp(100.0 * Done / Total, 0, 100);
}
