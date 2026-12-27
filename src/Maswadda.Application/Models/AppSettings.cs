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
/// The former model size tiers. They no longer choose, limit or block a model; the names stay for the Checker's requests
/// and for older settings files.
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

/// <summary>How the elements toolbar shows the element types.</summary>
public enum ElementsToolbarLayout
{
    /// <summary>Every element in one scrolling row.</summary>
    Free = 0,

    /// <summary>One button per element category; each opens its list.</summary>
    Grouped = 1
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

    /// <summary>Clean every paste (invisible characters, odd spaces, BOMs). Off by default; Ctrl+Shift+V cleans one paste.</summary>
    public bool CleanTextOnPaste { get; init; } = false;
    public bool OpenPreviewOnDoubleClick { get; init; } = true;

    /// <summary>Background given to new pads: a pattern preset id, or a serialized background spec (pattern + image).</summary>
    public string DefaultCanvasBackground { get; init; } = "Doodle";

    /// <summary>Show dark-theme inverted copies of light whiteboard/diagram images on Image cards.</summary>
    public bool SmartInvertImagesInDarkThemes { get; init; } = false;

    // Elements
    public ElementsToolbarLayout ElementsToolbarLayout { get; init; } = ElementsToolbarLayout.Free;
    public bool DefaultShowCodeLineNumbers { get; init; } = true;
    public bool WrapCodeLines { get; init; } = false;

    /// <summary>Language of new Code cards; "auto" lets the card find it.</summary>
    [JsonPropertyName("newCodeLanguage")]
    public string DefaultCodeLanguage { get; init; } = "auto";

    /// <summary>
    /// The same setting under its name in older files. They always hold it, so "csharp", the default then, says nothing about
    /// what the user wants and becomes Auto; any other language was chosen and is kept.
    /// </summary>
    [JsonPropertyName("defaultCodeLanguage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OldDefaultCodeLanguage
    {
        get => null;
        init => DefaultCodeLanguage = string.IsNullOrWhiteSpace(value) || value == "csharp" ? DefaultCodeLanguage : value;
    }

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

    /// <summary>The name of the microphone for voice notes and voice input, or null for Windows' default one.</summary>
    public string? MicrophoneName { get; init; }

    // Performance (eco mode)
    public bool EcoModeEnabled { get; init; } = false;
    public bool EcoPauseBackgroundAiOnBattery { get; init; } = true;

    /// <summary>AI thread cap in eco mode; 0 = automatic (half the cores, a quarter on battery).</summary>
    public int EcoMaxCpuThreads { get; init; } = 0;

    /// <summary>AI memory cap in eco mode, MB; 0 = automatic (a quarter of RAM, at most 2 GB).</summary>
    public int EcoMaxMemoryMegabytes { get; init; } = 0;

    // Voice input: dictation and voice commands share one microphone → cleanup → Idrak live transcription (local Whisper) pipeline.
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
    public bool AutoCompactLargeVaultImages { get; init; } = false;
    /// <summary>Minutes a model of any size stays loaded after its last use; negative keeps it loaded.</summary>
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

    /// <summary>
    /// The device AI models run on: "auto" (Idrak chooses), "cpu", or a device id from the device list ("cuda:0", "vulkan:1", "hip:0").
    /// </summary>
    public string AiDevice { get; init; } = "auto";

    /// <summary>
    /// Per-model-slot device choices as "Slot=device;Slot=device" (slots: Chat, Coder, Embedding, Speech, LineOcr,
    /// SpeechSynthesis); a missing slot uses <see cref="AiDevice"/>. Read and write it with <see cref="Ai.AiSettingLists"/>.
    /// </summary>
    public string? AiSlotDevices { get; init; }

    /// <summary>CPU threads AI may use: 0 leaves it to Idrak.</summary>
    public int AiMaxCpuThreads { get; init; }

    /// <summary>
    /// The model the user chose per model slot, as "Slot=path;Slot=path" (slots are <see cref="Ai.AiModelSlot"/> names: Chat,
    /// Coder, Speech, LineOcr, ...; paths are model folders or .gguf files), set by the model arena's "Use this model". The
    /// locator uses a bound model while it is installed; a slot that is not
    /// listed keeps the automatic choice. Read and write it with <see cref="ModelSlotBindings"/>.
    /// </summary>
    public string? AiSlotModels { get; init; }

    /// <summary>What the user chose for each chat model (weights, context, answers), as JSON. Read and write it with <see cref="Ai.ChatModelChoices"/>; edited in the chats, not a Settings row.</summary>
    public string? ChatModelChoices { get; init; }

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

    // GIPHY picker (GIF / Sticker / Video sticker). The API key is DPAPI-encrypted for the current Windows user.
    // Settings › Integrations: "Set key…" saves through IGiphyApiKeyStore (the protected value is never bound), plus
    // the content rating (g / pg / pg-13 / r) and search language (en / ar) rows.
    public string? GiphyApiKeyProtected { get; init; }
    public string GiphyContentRating { get; init; } = "pg";
    public string GiphyLanguage { get; init; } = "en";

    /// <summary>Classic Outlook's appointments in Calendar and Agenda cards, and "Add to Outlook" (off until the user turns it on).</summary>
    public bool ShowOutlookCalendar { get; init; }

    /// <summary>Classic Outlook's mail in Mail cards, read only (off until the user turns it on).</summary>
    public bool ShowOutlookMail { get; init; }

    /// <summary>The GitHub token of Repository cards, DPAPI-encrypted for the Windows user (never bound; see IRepositoryTokenStore).</summary>
    public string? GitHubTokenProtected { get; init; }

    /// <summary>The Azure DevOps token of Repository cards, kept in the same way.</summary>
    public string? AzureDevOpsTokenProtected { get; init; }

    /// <summary>The client ID of Maswadda's GitHub App, which is public; null: the built-in one (see GitHubAppRegistration).</summary>
    public string? GitHubAppClientId { get; init; }

    /// <summary>That app's name in its address, github.com/apps/NAME; null: the built-in one.</summary>
    public string? GitHubAppName { get; init; }

    /// <summary>The user's own GitLab server, as typed; read it through GitLabServers, which checks it.</summary>
    public string? GitLabServer { get; init; }

    /// <summary>The public client ID of Maswadda's application on gitlab.com; null: the built-in one.</summary>
    public string? GitLabClientId { get; init; }

    /// <summary>The public client ID of the application on the user's own GitLab server.</summary>
    public string? GitLabServerClientId { get; init; }

    /// <summary>The token for gitlab.com, kept as GitHub's, together with the name of its server.</summary>
    public string? GitLabTokenProtected { get; init; }

    /// <summary>The token for the user's own GitLab server, together with that server's name: it is sent to no other.</summary>
    public string? GitLabServerTokenProtected { get; init; }

    /// <summary>The public client ID of Maswadda's app at Microsoft Entra, for Azure DevOps; null: the built-in one (see AzureDevOpsRegistration).</summary>
    public string? AzureDevOpsClientId { get; init; }

    /// <summary>The Microsoft tenant to sign in to, as an ID or a domain; null: any work or school account.</summary>
    public string? AzureDevOpsTenant { get; init; }

    /// <summary>The project folder last used by a card's "Send to Agent…" (offered first next time; not a Settings row).</summary>
    public string? ClaudeCodeFolder { get; init; }

    /// <summary>The command name of the agent "Send to Agent…" starts with, unless the pad has its own; null: claude.</summary>
    public string? DefaultAgentCommand { get; init; }

    // Canvas intelligence (K1). WAVE2-MERGE: B2 — add a Settings row (AI › Auto-file); the Auto-file panel binds it too.
    /// <summary>Suggest a destination pad when a card lands in a pad named "Inbox" (off by default).</summary>
    public bool AutoFileSuggestOnInboxPaste { get; init; } = false;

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
