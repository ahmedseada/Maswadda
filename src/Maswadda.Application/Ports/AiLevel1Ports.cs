using Maswadda.Application.Models;

namespace Maswadda.Application.Ports;

/// <summary>Target language mode for bilingual Arabic <-> English card translation (L1.03).</summary>
public enum TranslationTargetLanguage
{
    AutoFlip = 0,
    Arabic = 1,
    English = 2
}

/// <summary>Structured rewrite register/format presets (L1.05).</summary>
public enum CardRewritePreset
{
    FormalArabic = 0,
    ExecutiveBullets = 1,
    MarkdownTable = 2,
    ActionChecklist = 3
}

/// <summary>Port for bilingual card translation, auto-title condensing, and preset format rewriting (L1.03, L1.05).</summary>
public interface ICardLanguagePort
{
    Task<AiResult<string>> TranslateAsync(
        string text,
        TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip,
        CancellationToken ct = default);

    Task<AiResult<string>> CondenseTitleAsync(
        string text,
        int maxWords = 6,
        CancellationToken ct = default);

    /// <summary>The same title; <paramref name="preview"/> gets the text so far while it is written.</summary>
    Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords, IProgress<string>? preview, CancellationToken ct = default) =>
        CondenseTitleAsync(text, maxWords, ct);

    Task<AiResult<string>> RewriteWithPresetAsync(
        string text,
        CardRewritePreset preset,
        CancellationToken ct = default);

    /// <summary>The same translation; <paramref name="preview"/> gets the text so far while it is written (empty: starting again).</summary>
    Task<AiResult<string>> TranslateAsync(
        string text,
        TranslationTargetLanguage targetLanguage,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        TranslateAsync(text, targetLanguage, ct);

    /// <summary>The same rewrite; <paramref name="preview"/> gets the text so far while it is written (empty: starting again).</summary>
    Task<AiResult<string>> RewriteWithPresetAsync(
        string text,
        CardRewritePreset preset,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        RewriteWithPresetAsync(text, preset, ct);
}

/// <summary>The tokens of the selected cards, counted with the chat model's tokenizer (L1.06).</summary>
public sealed record TokenBudgetEstimate(
    int TokenCount,
    int ContextLimit,
    string? ModelName)
{
    public double UsageRatio => ContextLimit > 0 ? (double)TokenCount / ContextLimit : 0.0;
    public bool IsNearLimit => ContextLimit > 0 && TokenCount >= (int)(ContextLimit * 0.8);
    public bool IsOverLimit => ContextLimit > 0 && TokenCount > ContextLimit;
}

/// <summary>Counts tokens across card texts with the chat model's own tokenizer (L1.06).</summary>
public interface ITokenCounterPort
{
    /// <summary>The count, or null when no tokenizer is installed. Quick enough for the UI thread: runs on every selection.</summary>
    TokenBudgetEstimate? EstimateTokens(IReadOnlyList<string> texts);

    /// <summary>Raised (on any thread) when the same texts would now give another count, e.g. the model's tokenizer was found.</summary>
    event Action? EstimatesChanged
    {
        add { }
        remove { }
    }
}

/// <summary>Semantic card category assigned by auto-tagging (L1.07).</summary>
public enum CardSemanticCategory
{
    Idea = 0,
    Task = 1,
    Decision = 2,
    Risk = 3,
    Reference = 4
}

/// <summary>Result of classifying a card into semantic tags, task flag, and theme-safe colors (L1.07).</summary>
public sealed record CardClassificationResult(
    CardSemanticCategory Category,
    bool IsTask,
    string AccentColorHex,
    string BorderColorHex,
    string? BackgroundColorHex,
    string Reason)
{
    /// <summary>The accent and border colour that mark a card as a decision.</summary>
    public const string DecisionColorHex = "#3B82F6";
}

/// <summary>Port for semantic auto-tagging, accent coloring, and task classification (L1.07).</summary>
public interface ICardClassifierPort
{
    Task<AiResult<CardClassificationResult>> ClassifyCardAsync(
        string title,
        string? textContent,
        CancellationToken ct = default);
}

/// <summary>Result of compacting/optimizing a vault image file (L1.08).</summary>
public sealed record ImageCompactionResult(
    string NewVaultRelativePath,
    long OriginalBytes,
    long CompactedBytes,
    int Width,
    int Height);

/// <summary>Pure-.NET vault image compactor and optimizer port (L1.08).</summary>
public interface IVaultImageCompactorPort
{
    Task<AiResult<ImageCompactionResult>> CompactImageAsync(
        Guid boardId,
        string sourceFilePath,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default);

    Task<AiResult<byte[]>> CompactImageBytesAsync(
        byte[] imageBytes,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default);
}

/// <summary>Non-destructive preview enhancement presets for images (L1.09).</summary>
public enum ImageEnhancementPreset
{
    Reset = 0,
    BoostWhiteboardInk = 1,
    AutoContrast = 2,
    Sharpen = 3,
    Grayscale = 4
}

/// <summary>Port for non-destructive image enhancement previews (L1.09).</summary>
public interface IImageEnhancementPort
{
    Task<AiResult<byte[]>> ApplyEnhancementAsync(
        string imageFilePath,
        ImageEnhancementPreset preset,
        CancellationToken ct = default);
}

/// <summary>Target audio export format for transcoding (L1.10).</summary>
public enum AudioExportFormat
{
    Wav16kMono = 0,
    Mp3 = 1
}

/// <summary>Port for zero-dependency FLAC/MP3/WAV transcoding, 16kHz resampling, and voice denoising (L1.10, L1.11).</summary>
public interface IAudioProcessingPort
{
    Task<AiResult<string>> TranscodeAsync(
        string inputAudioPath,
        string outputPath,
        AudioExportFormat format,
        CancellationToken ct = default);

    Task<AiResult<string>> CleanVoiceAsync(
        string inputAudioPath,
        string outputPath,
        bool useRnNoiseIfAvailable = true,
        CancellationToken ct = default);
}

/// <summary>Single syntax diagnostic for an inline Code card (L1.12).</summary>
public sealed record CodeDiagnostic(
    int Line,
    int Column,
    string Severity,
    string Id,
    string Message);

/// <summary>Syntax verification result for an inline C# Code card (L1.12).</summary>
public sealed record CodeSyntaxCheckResult(
    bool IsValid,
    int ErrorCount,
    int WarningCount,
    string Summary,
    IReadOnlyList<CodeDiagnostic> Diagnostics,
    IReadOnlyList<string> SuggestedUsings);

/// <summary>Port for inline C# Code card syntax verification (L1.12).</summary>
public interface ICodeSyntaxVerifierPort
{
    CodeSyntaxCheckResult VerifyCSharpSyntax(string code);
}

/// <summary>Idrak inference workload categories for per-workload device routing (L1.13).</summary>
public enum IdrakWorkloadKind
{
    General = 0,
    Text = 1,
    Vision = 2,
    Speech = 3,
    Embedding = 4
}

/// <summary>Hardware compute device entry reported safely by the active backend catalog (L1.13).</summary>
public sealed record DetectedComputeDevice(
    string Id,
    string Kind,
    string Backend,
    string Name,
    long? MemoryBytes,
    bool IsAvailable,
    string? UnavailableReason = null);

/// <summary>Port for inspecting detected compute devices and resolving per-workload backends (L1.13).</summary>
public interface IComputeDeviceCatalogPort
{
    IReadOnlyList<DetectedComputeDevice> GetDetectedDevices();
    string DescribeWorkloadDevice(IdrakWorkloadKind workload);
}

/// <summary>Live hardware utilization and token throughput telemetry snapshot (L1.14).</summary>
public sealed record HardwareTelemetrySnapshot(
    string ActiveBackend,
    string DeviceName,
    long? UsedMemoryBytes,
    long? TotalMemoryBytes,
    double LastTokensPerSecond,
    int LoadedModelsCount,
    DateTimeOffset UpdatedAt);

/// <summary>Port providing live GPU/CPU telemetry and token throughput updates (L1.14).</summary>
public interface IHardwareTelemetryPort
{
    HardwareTelemetrySnapshot GetSnapshot();
    event Action<HardwareTelemetrySnapshot>? SnapshotChanged;
    void RecordGenerationMetrics(double tokensPerSecond, string? modelName = null);
}

/// <summary>A loaded model or voice (L1.15). ExpiresAt: when it unloads if unused; null while it is in use or kept loaded.</summary>
public sealed record LoadedModelLeaseInfo(
    string Key,
    string Name,
    string Role,
    bool IsPinnedWarm,
    DateTimeOffset LoadedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>Port managing model leases, warm pinning, and idle unloading (L1.15).</summary>
public interface IModelLeaseManagerPort
{
    IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels();
    Task<int> UnloadIdleModelsAsync(CancellationToken ct = default);
    Task UnloadAllModelsAsync(CancellationToken ct = default);

    /// <summary>
    /// The user switched to the model at <paramref name="modelPath"/> (null: the automatic one): the other text models nobody
    /// is using are unloaded, so they do not keep their memory from it.
    /// </summary>
    Task UnloadOtherTextModelsAsync(string? modelPath, CancellationToken ct = default);
}
