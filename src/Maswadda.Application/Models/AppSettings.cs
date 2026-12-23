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

    /// <summary>Body font size given to new text notes (13 is the card's built-in size).</summary>
    public double DefaultFontSize { get; init; } = 13.0;
    public bool ShowToastNotifications { get; init; } = true;
    public int ToastDurationSeconds { get; init; } = 5;

    // Spatial Canvas & Interaction
    public bool DefaultGridSnap { get; init; } = false;
    public double GridSize { get; init; } = 24.0;
    public double ZoomStep { get; init; } = 0.12;
    public bool ConfirmBeforeDelete { get; init; } = false;
    public bool OpenPreviewOnDoubleClick { get; init; } = true;

    /// <summary>Background given to new pads: a pattern preset id, or a serialized background spec (pattern + image).</summary>
    public string DefaultCanvasBackground { get; init; } = "Doodle";

    /// <summary>Show dark-theme inverted copies of light whiteboard/diagram images on Image cards.</summary>
    public bool SmartInvertImagesInDarkThemes { get; init; } = false;

    // Elements
    public bool DefaultShowCodeLineNumbers { get; init; } = true;
    public bool WrapCodeLines { get; init; } = false;
    public string DefaultCodeLanguage { get; init; } = "csharp";

    // Storage & Capture
    public StorageMode DefaultDroppedFileStorage { get; init; } = StorageMode.ExternalLinked;
    public int MaxInlineTextPreviewKb { get; init; } = 256;
    public bool VerboseLogging { get; init; } = false;

    /// <summary>PNG export draws the pad's background (colour, pattern, image) instead of a plain theme colour.</summary>
    public bool ExportIncludesBackground { get; init; } = true;

    // Media & Audio
    public bool AutoPlayMediaInPreview { get; init; } = false;
    public int MaxVoiceNoteMinutes { get; init; } = 15;
    public bool LiveMicCleanup { get; init; } = false;
    public string? LiveMicCleanupChain { get; init; }

    // Performance (eco mode)
    public bool EcoModeEnabled { get; init; } = false;
    public bool EcoPauseBackgroundAiOnBattery { get; init; } = true;

    /// <summary>AI thread cap in eco mode; 0 = automatic (half the cores, a quarter on battery).</summary>
    public int EcoMaxCpuThreads { get; init; } = 0;

    /// <summary>AI memory cap in eco mode, MB; 0 = automatic (a quarter of RAM, at most 2 GB).</summary>
    public int EcoMaxMemoryMegabytes { get; init; } = 0;

    // Voice input: dictation and voice commands share one microphone → cleanup → pause detection → local Whisper pipeline.
    // The cleanup stage follows LiveMicCleanup / LiveMicCleanupChain (one switch for voice notes and voice input).
    public VoiceLanguage VoiceLanguage { get; init; } = VoiceLanguage.Auto;
    public VoiceActivationMode VoiceActivationMode { get; init; } = VoiceActivationMode.PushToTalk;
    public string VoiceHotkey { get; init; } = "Ctrl+Shift+Space";
    public bool EnableVoiceCommands { get; init; } = true;
    public bool VoiceSpokenConfirmations { get; init; } = true;

    // AI & Idrak (Phase 2 & Level 1 Controls)
    public bool EnableAiFeatures { get; init; } = false;
    public bool EnableVoiceTranscription { get; init; } = true;
    public bool EnableImageAndPdfOcr { get; init; } = true;
    public bool EnableSmartSummariesAndRewrite { get; init; } = true;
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

    // AI & Idrak Level 2 Spatial Workflow Controls
    public bool EnableThinkingReasoningCards { get; init; } = true;
    public bool EnableBatchDropEnrichment { get; init; } = true;
    public double LiveDictationStepSeconds { get; init; } = 1.0;
    public double LiveDictationSilenceSeconds { get; init; } = 1.2;
    public double SilenceSplitMinSilenceSeconds { get; init; } = 0.6;
    public StudySheetPaperStyle DefaultStudySheetPaperStyle { get; init; } = StudySheetPaperStyle.Clean;

    // GIPHY picker (GIF / Sticker / Video sticker). The API key is DPAPI-encrypted for the current Windows user.
    // Settings › Integrations: "Set key…" saves through IGiphyApiKeyStore (the protected value is never bound), plus
    // the content rating (g / pg / pg-13 / r) and search language (en / ar) rows.
    public string? GiphyApiKeyProtected { get; init; }
    public string GiphyContentRating { get; init; } = "pg";
    public string GiphyLanguage { get; init; } = "en";

    // MCP server (L3.17) and external client hub (L3.18). The server binds to 127.0.0.1 only and always requires the token.
    // The Settings page shows these under AI & Models > MCP (SettingsCatalog).
    //   McpServerToken / McpExternalServers / McpWebSearchTool are edited in the AI workbench's MCP panel, not as rows.
    public bool McpServerStartWithApp { get; init; } = false;
    public int McpServerPort { get; init; } = 47615;
    public string? McpServerToken { get; init; }
    public bool McpServerEnableStdioBridge { get; init; } = true;
    public bool McpAllowWriteTools { get; init; } = true;
    public bool McpConfirmWriteTools { get; init; } = true;
    public string McpRepoCommandPrograms { get; init; } = "dotnet,git";
    public int McpRepoCommandTimeoutSeconds { get; init; } = 120;
    public string? McpExternalServersJson { get; init; }

    /// <summary>The external MCP servers (stored as JSON in <see cref="McpExternalServersJson"/> so settings keep value equality).</summary>
    [JsonIgnore]
    public IReadOnlyList<McpExternalServerSettings> McpExternalServers
    {
        get => McpExternalServerJson.Read(McpExternalServersJson);
        init => McpExternalServersJson = McpExternalServerJson.Write(value);
    }

    public string? McpWebSearchTool { get; init; }
    public int McpResearchMaxSources { get; init; } = 4;

    public static AppSettings Default { get; } = new();
}
