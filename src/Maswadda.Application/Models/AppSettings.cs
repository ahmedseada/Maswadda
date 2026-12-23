using System.Text.Json.Serialization;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Models;

/// <summary>Built-in editor color themes.</summary>
public enum AppTheme
{
    Light = 0,
    Dark = 1,
    Dracula = 2
}

/// <summary>Preferred compute backend for future Phase 2 Idrak AI execution.</summary>
public enum IdrakComputeDevice
{
    Auto = 0,
    Cpu = 1,
    Cuda = 2,
    Vulkan = 3,
    Hip = 4
}

/// <summary>
/// The model size tier: Tiny is the default and the baseline every feature runs at on any device (about 1.1B parameters
/// or less, CPU); Standard (about 1.5B-4B) and Large (7B+, GPU recommended) are opt-in.
/// </summary>
public enum AiModelTier
{
    Tiny = 0,
    Standard = 1,
    Large = 2
}

/// <summary>Skeuomorphic paper background style for board and study sheet exports (L2.13).</summary>
public enum StudySheetPaperStyle
{
    Clean = 0,
    Lined = 1,
    Grid = 2,
    Sticky = 3,
    Archive = 4
}

/// <summary>Comprehensive persisted user preferences covering UI, canvas, storage, media, and Idrak AI toggles.</summary>
public sealed record AppSettings
{
    private readonly AppTheme _theme = AppTheme.Light;

    // Appearance & Typography
    public AppTheme Theme
    {
        get => _theme;
        init => _theme = value;
    }

    [JsonIgnore]
    public bool IsDarkTheme
    {
        get => _theme != AppTheme.Light;
        init => _theme = value ? (_theme == AppTheme.Light ? AppTheme.Dark : _theme) : AppTheme.Light;
    }

    public bool DefaultRtlText { get; init; } = false;
    public double DefaultFontSize { get; init; } = 14.0;
    public bool ShowToastNotifications { get; init; } = true;
    public int ToastDurationSeconds { get; init; } = 5;

    // Spatial Canvas & Interaction
    public bool DefaultGridSnap { get; init; } = false;
    public double GridSize { get; init; } = 24.0;
    public double ZoomStep { get; init; } = 0.12;
    public bool ConfirmBeforeDelete { get; init; } = false;
    public bool OpenPreviewOnDoubleClick { get; init; } = true;

    // Storage & Capture
    public StorageMode DefaultDroppedFileStorage { get; init; } = StorageMode.ExternalLinked;
    public int MaxInlineTextPreviewKb { get; init; } = 256;
    public bool VerboseLogging { get; init; } = false;

    // Media & Audio
    public bool AutoPlayMediaInPreview { get; init; } = false;
    public int MaxVoiceNoteMinutes { get; init; } = 15;

    // AI & Idrak (Phase 2 & Level 1 Controls)
    public bool EnableAiFeatures { get; init; } = false;
    public bool EnableVoiceTranscription { get; init; } = true;
    public bool EnableImageAndPdfOcr { get; init; } = true;
    public bool EnableSmartSummariesAndRewrite { get; init; } = true;
    public bool EnableSemanticAutoConnect { get; init; } = true;
    public bool EnableLocalRagSearch { get; init; } = true;
    public bool EnableSpeculativeDecoding { get; init; } = false;
    public string? SpeculativeDraftModelName { get; init; }
    public bool AutoCompactLargeVaultImages { get; init; } = false;
    public bool KeepTinyModelsWarm { get; init; } = true;
    public int HeavyModelIdleMinutes { get; init; } = 5;
    public IdrakComputeDevice PreferredIdrakDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice TextModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice VisionModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice SpeechModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice EmbeddingModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public string? IdrakModelsDirectory { get; init; }

    /// <summary>The model size tier (Tiny by default); larger tiers are opt-in.</summary>
    // WAVE2-MERGE: (N model-arena) identical to E1's AiModelTier/ModelTier; keep one copy when merging.
    public AiModelTier ModelTier { get; init; } = AiModelTier.Tiny;

    /// <summary>
    /// The model the user chose per model slot, as "Slot=path;Slot=path" (slots as <c>ModelSlotBindings</c>: Chat, Coder,
    /// Speech, Vision; paths are model folders or .gguf files), e.g. set by the model arena's "Use this model". A slot that
    /// is not listed keeps the automatic choice. A string (not a dictionary) so the record's equality stays by value.
    /// </summary>
    // WAVE2-MERGE: (N model-arena) same "Slot=value;…" format as E1's AiSlotDevices (read/write with AiSettingLists.Map /
    // JoinMap); the tier policy's Resolve(slot) should honour a bound model first (as IdrakModelLocator does on this branch).
    public string? AiSlotModels { get; init; }

    // AI & Idrak Level 2 Spatial Workflow Controls
    public bool EnableThinkingReasoningCards { get; init; } = true;
    public bool EnableBatchDropEnrichment { get; init; } = true;
    public double LiveDictationStepSeconds { get; init; } = 1.0;
    public double LiveDictationSilenceSeconds { get; init; } = 1.2;
    public double SilenceSplitMinSilenceSeconds { get; init; } = 0.6;
    public StudySheetPaperStyle DefaultStudySheetPaperStyle { get; init; } = StudySheetPaperStyle.Clean;

    public static AppSettings Default { get; } = new();
}
