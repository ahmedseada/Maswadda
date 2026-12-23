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

    // AI & Idrak Level 2 Spatial Workflow Controls
    public bool EnableThinkingReasoningCards { get; init; } = true;
    public bool EnableBatchDropEnrichment { get; init; } = true;
    public double LiveDictationStepSeconds { get; init; } = 1.0;
    public double LiveDictationSilenceSeconds { get; init; } = 1.2;
    public double SilenceSplitMinSilenceSeconds { get; init; } = 0.6;
    public StudySheetPaperStyle DefaultStudySheetPaperStyle { get; init; } = StudySheetPaperStyle.Clean;

    // MCP server (L3.17) and external client hub (L3.18). The server binds to 127.0.0.1 only and always requires the token.
    // WAVE2-MERGE: B2's Settings page — add these setting descriptors (category "MCP"):
    //   McpServerStartWithApp  bool  "Start MCP server with Maswadda"  tooltip "Serve boards to MCP clients (Claude Code, IDEs) on localhost when Maswadda starts."
    //   McpServerPort          int 1024–65535  "MCP server port"         tooltip "Loopback port of the streamable HTTP endpoint (http://127.0.0.1:PORT/mcp)."
    //   McpServerEnableStdioBridge bool "Allow stdio clients"         tooltip "Accept clients that start Maswadda.McpBridge (stdio) and relay over a named pipe."
    //   McpAllowWriteTools     bool  "Allow MCP write tools"           tooltip "Let MCP clients create/move cards, connect cards and run repo commands."
    //   McpConfirmWriteTools   bool  "Confirm each MCP change"         tooltip "Ask in Maswadda before an MCP client changes a board or runs a command."
    //   McpRepoCommandPrograms string "Repo command programs"          tooltip "Programs maswadda_repo_command may start (comma separated); git is read-only."
    //   McpRepoCommandTimeoutSeconds int 5–1800 "Repo command timeout (s)"
    //   McpResearchMaxSources  int 1–8 "Web research sources"            tooltip "Pages fetched and summarized per web research query."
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
