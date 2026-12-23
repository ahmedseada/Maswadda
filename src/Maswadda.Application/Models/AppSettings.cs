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

/// <summary>Legacy compute backend choice; superseded by <see cref="AppSettings.AiDevice"/> and <see cref="AppSettings.AiSlotDevices"/>.</summary>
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
    public bool AutoCompactLargeVaultImages { get; init; } = false;
    /// <summary>Keep small models loaded between uses (opt-in: off, a model unloads after <see cref="HeavyModelIdleMinutes"/>).</summary>
    public bool KeepTinyModelsWarm { get; init; } = false;
    public int HeavyModelIdleMinutes { get; init; } = 5;
    // Legacy per-workload backend choices (read only when AiDevice/AiSlotDevices say nothing).
    public IdrakComputeDevice PreferredIdrakDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice TextModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice VisionModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice SpeechModelDevice { get; init; } = IdrakComputeDevice.Auto;
    public IdrakComputeDevice EmbeddingModelDevice { get; init; } = IdrakComputeDevice.Auto;

    /// <summary>An optional extra folder to look for models in, besides Idrak's own caches (which are always searched).</summary>
    public string? IdrakModelsDirectory { get; init; }

    /// <summary>
    /// Model folders or files the user linked in Settings → AI & Models (used in place, never copied or deleted), joined
    /// with '|' (read and write it with <see cref="Ai.AiSettingLists"/>; a string keeps the record's value equality).
    /// </summary>
    public string? LinkedModelFolders { get; init; }

    /// <summary>The model size tier (Tiny by default); larger tiers are opt-in.</summary>
    public AiModelTier ModelTier { get; init; } = AiModelTier.Tiny;

    /// <summary>
    /// The device AI models run on: "auto" (tiny models on the CPU, larger ones on the best available GPU that fits, else
    /// the CPU), "cpu", or a device id from the device list ("cuda:0", "vulkan:1", "hip:0").
    /// </summary>
    public string AiDevice { get; init; } = "auto";

    /// <summary>
    /// Per-model-slot device choices as "Slot=device;Slot=device" (slots: Chat, Coder, Embedding, Speech, LineOcr,
    /// SpeechSynthesis); a missing slot uses <see cref="AiDevice"/>. Read and write it with <see cref="Ai.AiSettingLists"/>.
    /// </summary>
    public string? AiSlotDevices { get; init; }

    /// <summary>CPU threads AI may use: 0 means automatic (all logical cores but one, so the app stays responsive).</summary>
    public int AiMaxCpuThreads { get; init; }

    // AI & Idrak Level 2 Spatial Workflow Controls
    public bool EnableThinkingReasoningCards { get; init; } = true;
    /// <summary>Offer background text extraction for dropped media (opt-in; results are reviewed before they reach a card).</summary>
    public bool EnableBatchDropEnrichment { get; init; } = false;

    /// <summary>Keep the search index in step with card edits (visible and pausable; it never changes content).</summary>
    public bool EnableSearchIndexUpdates { get; init; } = true;
    public double LiveDictationStepSeconds { get; init; } = 1.0;
    public double LiveDictationSilenceSeconds { get; init; } = 1.2;
    public double SilenceSplitMinSilenceSeconds { get; init; } = 0.6;
    public StudySheetPaperStyle DefaultStudySheetPaperStyle { get; init; } = StudySheetPaperStyle.Clean;

    public static AppSettings Default { get; } = new();
}
