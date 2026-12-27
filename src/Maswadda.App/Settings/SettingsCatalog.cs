using System.Reflection;
using Maswadda.App.CanvasLayer;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.App.Settings;

/// <summary>
/// The single list of every setting shown on the Settings page. Each entry says where it lives, what it does, its type
/// and range, and how it maps onto <see cref="AppSettings"/>; the page, its search, validation and persistence are
/// generated from this list.
/// </summary>
public static class SettingsCatalog
{
    public const string OpenDataFolderAction = "OpenDataFolder";
    public const string OpenLogsFolderAction = "OpenLogsFolder";
    public const string ProbeHardwareAction = "ProbeHardware";
    public const string UnloadIdleModelsAction = "UnloadIdleModels";
    public const string ResetAllAction = "ResetAllSettings";
    public const string RunAiDoctorAction = "RunAiDoctor";
    public const string ReleaseAiMemoryAction = "ReleaseAiMemory";
    public const string ClearDefaultImageAction = "ClearDefaultPadImage";
    public const string EcoStatusInfo = "EcoStatus";
    public const string AiStatusInfo = "AiStatus";
    public const string SetGiphyKeyAction = "SetGiphyApiKey";
    public const string RemoveGiphyKeyAction = "RemoveGiphyApiKey";
    public const string GetGiphyKeyAction = "GetGiphyApiKey";
    public const string SetGitHubTokenAction = "SetGitHubToken";
    public const string RemoveGitHubTokenAction = "RemoveGitHubToken";
    public const string SetGitLabTokenAction = "SetGitLabToken";
    public const string RemoveGitLabTokenAction = "RemoveGitLabToken";
    public const string SetGitLabServerTokenAction = "SetGitLabServerToken";
    public const string RemoveGitLabServerTokenAction = "RemoveGitLabServerToken";
    public const string SetAzureDevOpsTokenAction = "SetAzureDevOpsToken";
    public const string RemoveAzureDevOpsTokenAction = "RemoveAzureDevOpsToken";

    /// <summary>Section of Integrations holding the GIPHY rows.</summary>
    public const string OutlookSection = "Outlook";
    public const string RepositorySection = "GitHub, GitLab and Azure DevOps (Account and Repository cards)";
    public const string GiphySection = "GIPHY (GIF / Sticker picker)";
    public const string CheckVoiceReadinessAction = "CheckVoiceReadiness";
    public const string CompareModelsAction = "CompareModels";

    /// <summary>Section of Diagnostics that lists the AI Doctor's checks.</summary>
    public const string DoctorSection = "AI Doctor";

    private static readonly Func<AppSettings, bool> AiOn = s => s.EnableAiFeatures;

    /// <summary>The row where the pasted token of a site is set.</summary>
    public static string SetTokenActionOf(RepositorySite site) => site.Service switch
    {
        RepositoryService.GitHub => SetGitHubTokenAction,
        RepositoryService.GitLab => site.IsOwnServer ? SetGitLabServerTokenAction : SetGitLabTokenAction,
        _ => SetAzureDevOpsTokenAction
    };

    public static IReadOnlyList<SettingCategoryInfo> Categories { get; } =
    [
        new(SettingCategory.General, "General", "Notifications, deleting, previews, audio, dropped files and exports", "IconSettings"),
        new(SettingCategory.Appearance, "Appearance", "Theme, background of new pads and the look of new notes", "IconPalette"),
        new(SettingCategory.Canvas, "Canvas", "Snap grid size and zoom", "IconGrid"),
        new(SettingCategory.Elements, "Elements", "Elements toolbar, and defaults for code blocks and other elements", "IconCode"),
        new(SettingCategory.Pads, "Pads", "Snapping for new pads", "IconNote"),
        new(SettingCategory.AiModels, "AI & Models", "Idrak AI features, models and compute devices", "IconSparkle"),
        new(SettingCategory.Performance, "Performance", "Eco mode: keep the canvas smooth and save battery", "IconFit"),
        new(SettingCategory.Diagnostics, "Diagnostics", "AI Doctor: what works on this PC and what to fix", "IconPreview"),
        new(SettingCategory.Integrations, "Integrations", "Online services: the GIPHY key and content options of the GIF / Sticker picker", "IconSparkle"),
        new(SettingCategory.Shortcuts, "Shortcuts", "Keyboard and mouse shortcuts", "IconQuickText"),
        new(SettingCategory.LogsAbout, "Logs & About", "Version, data folders, logging and reset", "IconActivity")
    ];

    /// <summary>The microphone choices: Windows' default, the connected ones, and the saved one when it is not connected.</summary>
    public static IReadOnlyList<ChoiceOption> MicrophoneOptions(IEnumerable<string> connected, string? saved)
    {
        List<ChoiceOption> options = [new(string.Empty, "Default microphone"), .. connected.Distinct().Select(name => new ChoiceOption(name, name))];
        if (!string.IsNullOrWhiteSpace(saved) && options.All(o => !Equals(o.Value, saved)))
        {
            options.Add(new ChoiceOption(saved, $"{saved} (not connected)"));
        }

        return options;
    }

    /// <summary>GIPHY content ratings (values are GIPHY's own ids).</summary>
    public static IReadOnlyList<ChoiceOption> GiphyRatingOptions { get; } =
    [
        new("g", "G: everyone"),
        new("pg", "PG: mild (default)"),
        new("pg-13", "PG-13: teens and up"),
        new("r", "R: adults")
    ];

    /// <summary>GIPHY search languages offered by the picker.</summary>
    public static IReadOnlyList<ChoiceOption> GiphyLanguageOptions { get; } =
    [
        new("en", "English"),
        new("ar", "Arabic (العربية)")
    ];

    public static SettingCategoryInfo CategoryInfo(SettingCategory category) =>
        Categories.First(c => c.Id == category);

    /// <summary>Common languages offered for new code blocks (the card's own language box still accepts anything).</summary>
    public static IReadOnlyList<ChoiceOption> CodeLanguages { get; } =
    [
        new(Application.Elements.CodeLanguages.Auto, "Auto (found from the text)"),
        .. Application.Elements.CodeLanguages.All.Select(l => new ChoiceOption(l.Id, l.Name))
    ];

    /// <summary>
    /// Every keyboard and mouse shortcut, as shown on the Shortcuts page: built from the ONE shortcut catalog the window
    /// dispatches keys from and the command palette shows (<see cref="Actions.ShortcutCatalog"/>).
    /// </summary>
    public static IReadOnlyList<(string Action, string Keys, string Section)> Shortcuts { get; } =
        Actions.ShortcutCatalog.All.Select(s => (s.Label, s.Keys, s.Section)).ToList();

    // The GIPHY key, rating and language are set only here (Settings › Integrations); the GIF picker shows them read-only
    // with an "Integrations settings…" link and a "Set up GIPHY in Settings" call to action (OpenAt(SetGiphyKeyAction)).
    public static IReadOnlyList<SettingDescriptor> All { get; } = Build();

    public static SettingDescriptor? Find(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    private static List<SettingDescriptor> Build()
    {
        var list = new List<SettingDescriptor>();

        // ---------------- General ----------------
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.ShowToastNotifications), SettingCategory.General,
            "Show pop-up notifications",
            "Brief messages in the bottom-right corner after actions. Errors always show.",
            s => s.ShowToastNotifications, (s, v) => s with { ShowToastNotifications = v })
        { Section = "Notifications", Keywords = ["toast", "popup", "message"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.ToastDurationSeconds), SettingCategory.General,
            "Notification duration",
            "How long a pop-up notification stays on screen.",
            new NumberRange(2, 30, WholeNumber: true, Unit: "s"),
            s => s.ToastDurationSeconds, (s, v) => s with { ToastDurationSeconds = (int)v })
        { Section = "Notifications", Keywords = ["toast", "seconds"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.ConfirmBeforeDelete), SettingCategory.General,
            "Ask before deleting cards",
            "Show a confirmation before the selected cards are deleted.",
            s => s.ConfirmBeforeDelete, (s, v) => s with { ConfirmBeforeDelete = v })
        { Section = "Cards", Keywords = ["delete", "confirm", "remove"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.CleanTextOnPaste), SettingCategory.General,
            "Clean text on every paste",
            "Removes invisible characters, byte-order marks and odd spaces from pasted text. Off: only Ctrl+Shift+V (Paste as clean text) cleans. Ctrl+Z restores the text exactly as pasted.",
            s => s.CleanTextOnPaste, (s, v) => s with { CleanTextOnPaste = v })
        { Section = "Cards", Keywords = ["paste", "clean", "invisible", "zero width", "unicode"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.OpenPreviewOnDoubleClick), SettingCategory.General,
            "Double-click a card to preview it",
            "Opens the large preview window when you double-click a card.",
            s => s.OpenPreviewOnDoubleClick, (s, v) => s with { OpenPreviewOnDoubleClick = v })
        { Section = "Cards", Keywords = ["popup", "maximize", "preview"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.AutoPlayMediaInPreview), SettingCategory.General,
            "Play audio and video when previewed",
            "Media starts playing as soon as its preview opens.",
            s => s.AutoPlayMediaInPreview, (s, v) => s with { AutoPlayMediaInPreview = v })
        { Section = "Media", Keywords = ["autoplay", "sound", "music"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.MaxVoiceNoteMinutes), SettingCategory.General,
            "Longest voice note",
            "Recording stops and saves the voice note automatically after this many minutes.",
            new NumberRange(1, 120, WholeNumber: true, Unit: "min"),
            s => s.MaxVoiceNoteMinutes, (s, v) => s with { MaxVoiceNoteMinutes = (int)v })
        { Section = "Media", Keywords = ["record", "microphone", "audio", "limit"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.MicrophoneName), SettingCategory.General,
            "Microphone",
            "Used for voice notes, dictation and voice commands. If it is not connected, the default microphone is used.",
            MicrophoneOptions([], null),
            s => s.MicrophoneName ?? string.Empty,
            (s, v) => s with { MicrophoneName = TextSettingDescriptor.Normalize(v as string) })
        { Section = "Audio", Keywords = ["microphone", "mic", "input", "device", "headset", "record", "voice", "dictation"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.LiveMicCleanup), SettingCategory.General,
            "Clean up the microphone while recording",
            "Voice notes and voice input are cleaned as you speak: hum cut, background noise reduced, level held steady. Needs no AI model.",
            s => s.LiveMicCleanup, (s, v) => s with { LiveMicCleanup = v })
        { Section = "Audio", Keywords = ["noise", "denoise", "microphone", "voice", "clean", "hum", "dictation", "speech"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.LiveMicCleanupChain), SettingCategory.General,
            "Advanced cleanup chain",
            "Filter chain used while recording. Leave empty for the default chain; an invalid chain records plain audio.",
            s => s.LiveMicCleanupChain, (s, v) => s with { LiveMicCleanupChain = TextSettingDescriptor.Normalize(v) })
        { Section = "Audio", Placeholder = "Default chain", EnabledWhen = s => s.LiveMicCleanup, Keywords = ["chain", "filter", "ffmpeg", "advanced"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.DefaultDroppedFileStorage), SettingCategory.General,
            "Dropped files",
            "What happens to a file you drop or paste onto a pad.",
            [
                new ChoiceOption(StorageMode.ExternalLinked, "Link to the original file", "The card points at the file where it is."),
                new ChoiceOption(StorageMode.VaultManaged, "Copy into the pad's vault", "A private copy is kept with the pad.")
            ],
            s => s.DefaultDroppedFileStorage,
            (s, v) => v is StorageMode m ? s with { DefaultDroppedFileStorage = m } : s)
        { Section = "Dropped files", Keywords = ["drag", "drop", "import", "storage", "vault", "copy", "link"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.MaxInlineTextPreviewKb), SettingCategory.General,
            "Read dropped text files into the card up to",
            "Text files up to this size show their content on the card; bigger files become file cards.",
            new NumberRange(16, 4096, WholeNumber: true, Unit: "KB"),
            s => s.MaxInlineTextPreviewKb, (s, v) => s with { MaxInlineTextPreviewKb = (int)v })
        { Section = "Dropped files", Keywords = ["inline", "text", "size", "limit", "kb"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.DefaultStudySheetPaperStyle), SettingCategory.General,
            "Default study sheet paper",
            "Paper used by Export ▾ › Study sheet unless you pick another style there.",
            ChoiceSettingDescriptor.EnumOptions<StudySheetPaperStyle>(PaperStyleLabel),
            s => s.DefaultStudySheetPaperStyle,
            ChoiceSettingDescriptor<AppSettings>.EnumSetter<StudySheetPaperStyle>((s, v) => s with { DefaultStudySheetPaperStyle = v }))
        { Section = "Export", Keywords = ["study sheet", "paper", "export", "png", "print"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.ExportIncludesBackground), SettingCategory.General,
            "Include the pad background in PNG exports",
            "On: the image shows the pad's pattern or background image. Off: a plain theme-coloured background.",
            s => s.ExportIncludesBackground, (s, v) => s with { ExportIncludesBackground = v })
        { Section = "Export", Keywords = ["export", "png", "background", "image", "pattern"] });

        // ---------------- Appearance ----------------
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.Theme), SettingCategory.Appearance,
            "Theme",
            "Colours of the whole app. Also on the top toolbar.",
            ChoiceSettingDescriptor.EnumOptions<AppTheme>(t => t switch { AppTheme.Dark => "Dark", AppTheme.Dracula => "Dracula", _ => "Light" }),
            s => s.Theme,
            ChoiceSettingDescriptor<AppSettings>.EnumSetter<AppTheme>((s, v) => s with { Theme = v }))
        { Section = "Theme", Keywords = ["dark", "light", "dracula", "colour", "color", "mode"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.DefaultFontSize), SettingCategory.Appearance,
            "Font size of new notes",
            "Text size of notes you create from now on. Existing notes keep their size (change it with A− / A+ on the card).",
            new NumberRange(10, 28, Unit: "pt", Decimals: 1),
            s => s.DefaultFontSize, (s, v) => s with { DefaultFontSize = v })
        { Section = "New notes", Keywords = ["text", "size", "typography", "font"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.DefaultRtlText), SettingCategory.Appearance,
            "Write new notes right-to-left",
            "New notes start right-aligned in Arabic reading direction.",
            s => s.DefaultRtlText, (s, v) => s with { DefaultRtlText = v })
        { Section = "New notes", Keywords = ["arabic", "rtl", "direction", "bidi"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.DefaultCanvasBackground), SettingCategory.Appearance,
            "Background pattern of new pads",
            "Pattern a new pad starts with. Change the open pad's background, or give it an image, from Pad ▾ on the canvas toolbar.",
            CanvasBackgroundPresets.All.Select(p => new ChoiceOption(p.Id, p.DisplayName, p.Description, p)).ToList(),
            s => CanvasBackgroundSpec.Parse(s.DefaultCanvasBackground).PatternId,
            (s, v) => v is string id
                ? s with { DefaultCanvasBackground = (CanvasBackgroundSpec.Parse(s.DefaultCanvasBackground) with { PatternId = id }).Serialize() }
                : s)
        { Section = "New pads", Keywords = ["background", "pattern", "doodle", "dots", "grid", "paper", "wallpaper", "pads"] });
        list.Add(new ActionSettingDescriptor(
            ClearDefaultImageAction, SettingCategory.Appearance,
            "Background image of new pads",
            "To give new pads an image, open Pad ▾ on a pad with the image you like and choose \"Use for new pads\".",
            "Remove default image")
        { Section = "New pads", EnabledWhen = s => CanvasBackgroundSpec.Parse(s.DefaultCanvasBackground).HasImage, Keywords = ["background", "image", "wallpaper", "photo", "pads"] });
        // WAVE2-MERGE: C/F — the Image card body shows IImageSmartInvertPort.RenderInvertedAsync output (cached per path +
        // mtime) when this is on and the theme is Dark/Dracula; the consumer lives in the element template, not on this branch.
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.SmartInvertImagesInDarkThemes), SettingCategory.Appearance,
            "Invert whiteboard images in dark themes",
            "Light whiteboard photos, scans and diagrams on Image cards are shown light-on-dark in Dark and Dracula. The files are not changed.",
            s => s.SmartInvertImagesInDarkThemes, (s, v) => s with { SmartInvertImagesInDarkThemes = v })
        { Section = "Images", Keywords = ["invert", "dark", "whiteboard", "scan", "diagram", "image"] });

        // ---------------- Canvas ----------------
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.GridSize), SettingCategory.Canvas,
            "Snap grid size",
            "Distance between grid lines when a pad snaps cards to the grid. The grid is drawn while snapping is on.",
            new NumberRange(8, 96, WholeNumber: true, Unit: "px"),
            s => s.GridSize, (s, v) => s with { GridSize = v })
        { Section = "Grid", Keywords = ["snap", "grid", "align", "spacing"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.ZoomStep), SettingCategory.Canvas,
            "Zoom step",
            "How much one mouse-wheel notch or the − / + buttons zoom (0.12 = 12 %).",
            new NumberRange(0.05, 0.5, Decimals: 2),
            s => s.ZoomStep, (s, v) => s with { ZoomStep = v })
        { Section = "Zoom", Keywords = ["wheel", "zoom", "scale", "speed"] });

        // ---------------- Elements ----------------
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.ElementsToolbarLayout), SettingCategory.Elements,
            "Elements toolbar",
            "How the toolbar above the canvas shows the elements you can add. Also on that toolbar.",
            [
                new ChoiceOption(ElementsToolbarLayout.Free, "Free", "Every element in one row."),
                new ChoiceOption(ElementsToolbarLayout.Grouped, "Grouped", "One button per group; each opens its list.")
            ],
            s => s.ElementsToolbarLayout,
            ChoiceSettingDescriptor<AppSettings>.EnumSetter<ElementsToolbarLayout>((s, v) => s with { ElementsToolbarLayout = v }))
        { Section = "Toolbar", Keywords = ["toolbar", "bar", "layout", "free", "grouped", "group", "category", "elements"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.DefaultShowCodeLineNumbers), SettingCategory.Elements,
            "Show line numbers in code blocks",
            "Default for every code block. A single block can override it with \"Line #\" on its toolbar.",
            s => s.DefaultShowCodeLineNumbers, (s, v) => s with { DefaultShowCodeLineNumbers = v })
        { Section = "Code blocks", Keywords = ["gutter", "line numbers", "code"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.WrapCodeLines), SettingCategory.Elements,
            "Wrap long code lines",
            "Long lines in code blocks continue on the next line instead of scrolling sideways.",
            s => s.WrapCodeLines, (s, v) => s with { WrapCodeLines = v })
        { Section = "Code blocks", Keywords = ["wrap", "word wrap", "code"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.DefaultCodeLanguage), SettingCategory.Elements,
            "Language of new code blocks",
            "Auto finds the language from what you type or paste. Every block has its own list to choose from.",
            CodeLanguages,
            s => CodeLanguages.FirstOrDefault(o => string.Equals((string)o.Value, s.DefaultCodeLanguage, StringComparison.OrdinalIgnoreCase))?.Value ?? s.DefaultCodeLanguage,
            (s, v) => v is string lang ? s with { DefaultCodeLanguage = lang } : s)
        { Section = "Code blocks", Keywords = ["language", "syntax", "auto", "csharp", "python", "markdown", "code"] });

        // ---------------- Pads ----------------

        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.DefaultGridSnap), SettingCategory.Pads,
            "Snap cards to the grid on new pads",
            "New pads start with grid snapping on. Turn it on or off for the open pad from Pad ▾.",
            s => s.DefaultGridSnap, (s, v) => s with { DefaultGridSnap = v })
        { Section = "New pads", Keywords = ["snap", "grid", "align"] });

        // ---------------- AI & Models ----------------
        list.Add(new InfoSettingDescriptor(
            "AiStatus", SettingCategory.AiModels,
            "Status",
            "Whether AI features are on and which runtime answers them.",
            s => s.EnableAiFeatures ? "AI features are on" : "AI features are off")
        { Section = "Idrak AI", Keywords = ["ai", "runtime"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.EnableAiFeatures), SettingCategory.AiModels,
            "Turn on AI features",
            "Master switch for every Idrak AI action. Everything runs on this computer.",
            s => s.EnableAiFeatures, (s, v) => s with { EnableAiFeatures = v })
        { Section = "Idrak AI", Keywords = ["ai", "idrak", "enable", "llm"] });
        AddAiToggle(list, nameof(AppSettings.EnableVoiceTranscription), "Voice transcription", "Turn voice notes into text.",
            s => s.EnableVoiceTranscription, (s, v) => s with { EnableVoiceTranscription = v }, "Features", "speech", "whisper", "audio");
        AddAiToggle(list, nameof(AppSettings.EnableImageAndPdfOcr), "Read text from images (OCR)", "Extract text from pictures and photos of documents.",
            s => s.EnableImageAndPdfOcr, (s, v) => s with { EnableImageAndPdfOcr = v }, "Features", "ocr", "vision", "scan");
        AddAiToggle(list, nameof(AppSettings.EnableSmartSummariesAndRewrite), "Summaries and rewriting", "Summarize, rewrite, translate and title cards.",
            s => s.EnableSmartSummariesAndRewrite, (s, v) => s with { EnableSmartSummariesAndRewrite = v }, "Features", "summary", "rewrite", "translate");
        AddAiToggle(list, nameof(AppSettings.EnableLocalRagSearch), "Meaning-based search", "Find cards by meaning with a local embedding model.",
            s => s.EnableLocalRagSearch, (s, v) => s with { EnableLocalRagSearch = v }, "Features", "rag", "semantic", "embedding", "search");
        AddAiToggle(list, nameof(AppSettings.EnableThinkingReasoningCards), "Show reasoning cards", "AI replies add a folded \"Reasoning trace\" card next to the answer.",
            s => s.EnableThinkingReasoningCards, (s, v) => s with { EnableThinkingReasoningCards = v }, "Features", "think", "reasoning", "trace");
        AddAiToggle(list, nameof(AppSettings.EnableBatchDropEnrichment), "Enrich dropped batches", "Off by default. When on, text is extracted from dropped media in a visible, pausable queue, and each result is shown for Apply or Discard before it reaches a card.",
            s => s.EnableBatchDropEnrichment, (s, v) => s with { EnableBatchDropEnrichment = v }, "Features", "batch", "drop", "enrich", "queue");
        AddAiToggle(list, nameof(AppSettings.EnableSearchIndexUpdates), "Keep the search index up to date", "Card edits update the search-by-meaning index (shown with Pause/Resume in the AI models panel above). It never changes your cards.",
            s => s.EnableSearchIndexUpdates, (s, v) => s with { EnableSearchIndexUpdates = v }, "Features", "index", "search", "background", "pause");
        AddAiToggle(list, nameof(AppSettings.AutoCompactLargeVaultImages), "Shrink large dropped images", "Images over 1 MB copied into the vault are resized and recompressed automatically.",
            s => s.AutoCompactLargeVaultImages, (s, v) => s with { AutoCompactLargeVaultImages = v }, "Features", "compress", "image", "vault", "optimize");

        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.IdrakModelsDirectory), SettingCategory.AiModels,
            "Extra models folder",
            "An optional extra folder to look for models in. Idrak's own model caches are always searched; link more folders in the AI models panel above.",
            s => s.IdrakModelsDirectory, (s, v) => s with { IdrakModelsDirectory = TextSettingDescriptor.Normalize(v) })
        { Section = "Models", IsPath = true, Placeholder = "None (Idrak caches only)", EnabledWhen = AiOn, Keywords = ["models", "folder", "directory", "path", "gguf", "onnx"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.HeavyModelIdleMinutes), SettingCategory.AiModels,
            "Unload models after",
            "Minutes of inactivity before a model is freed from memory. -1 keeps models loaded.",
            new NumberRange(-1, 240, WholeNumber: true, Unit: "min"),
            s => s.HeavyModelIdleMinutes, (s, v) => s with { HeavyModelIdleMinutes = (int)v })
        { Section = "Models", EnabledWhen = AiOn, Keywords = ["idle", "unload", "memory", "timeout"] });
        list.Add(new ActionSettingDescriptor(
            CompareModelsAction, SettingCategory.AiModels,
            "Compare models",
            Services.ModelArenaActions.SettingsCompare.Tooltip,
            Services.ModelArenaActions.SettingsCompare.Label)
        { Section = "Models", EnabledWhen = AiOn, Keywords = ["arena", "compare", "benchmark", "leaderboard", "model", "vote", "wer", "cer"] });
        // "Unload all" (loaded models) and the detected devices live in E1's AI models panel above: no duplicate rows here.

        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.AiMaxCpuThreads), SettingCategory.AiModels,
            "CPU threads for AI",
            "0 = Idrak decides. Choose the device for each model in the AI models panel above.",
            new NumberRange(0, 256, WholeNumber: true, Unit: "threads"),
            s => s.AiMaxCpuThreads, (s, v) => s with { AiMaxCpuThreads = (int)v })
        { Section = "Compute devices", EnabledWhen = AiOn, Keywords = ["threads", "cpu", "cores", "device", "compute", "performance"] });

        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.LiveDictationStepSeconds), SettingCategory.AiModels,
            "Live dictation update interval",
            "How often live dictation transcribes what you have said so far.",
            new NumberRange(0.3, 5, Unit: "s", Decimals: 1),
            s => s.LiveDictationStepSeconds, (s, v) => s with { LiveDictationStepSeconds = v })
        { Section = "Voice", EnabledWhen = AiOn, Keywords = ["dictation", "live", "step", "interval"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.LiveDictationSilenceSeconds), SettingCategory.AiModels,
            "Pause that starts a new dictation card",
            "Silence longer than this during live dictation starts a new card.",
            new NumberRange(0.3, 5, Unit: "s", Decimals: 1),
            s => s.LiveDictationSilenceSeconds, (s, v) => s with { LiveDictationSilenceSeconds = v })
        { Section = "Voice", EnabledWhen = AiOn, Keywords = ["dictation", "silence", "pause", "branch"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.SilenceSplitMinSilenceSeconds), SettingCategory.AiModels,
            "Pause that splits a recording",
            "\"Split at silences\" cuts an audio card wherever the silence is at least this long.",
            new NumberRange(0.15, 5, Unit: "s", Decimals: 2),
            s => s.SilenceSplitMinSilenceSeconds, (s, v) => s with { SilenceSplitMinSilenceSeconds = v })
        { Section = "Voice", EnabledWhen = AiOn, Keywords = ["split", "silence", "audio", "gap"] });

        // Voice input (dictation into text fields and voice commands; one microphone pipeline, local Whisper).
        string[] voiceKeywords = ["voice", "speech", "microphone", "dictation", "whisper"];
        list.Add(new ActionSettingDescriptor(
            CheckVoiceReadinessAction, SettingCategory.AiModels,
            "Voice input status",
            "Whether dictation and voice commands can run now (microphone, AI switch, Whisper model) and what to fix.",
            "Check again")
        { Section = "Voice", Keywords = [.. voiceKeywords, "ready", "status"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.VoiceLanguage), SettingCategory.AiModels,
            "Speech language",
            "Auto detects Arabic or English per phrase.",
            ChoiceSettingDescriptor.EnumOptions<VoiceLanguage>(l => l switch
            {
                VoiceLanguage.Arabic => "العربية",
                VoiceLanguage.English => "English",
                _ => "Auto (Arabic or English)"
            }),
            s => s.VoiceLanguage,
            ChoiceSettingDescriptor<AppSettings>.EnumSetter<VoiceLanguage>((s, v) => s with { VoiceLanguage = v }))
        { Section = "Voice", EnabledWhen = AiOn, Keywords = [.. voiceKeywords, "language", "arabic", "english"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.VoiceActivationMode), SettingCategory.AiModels,
            "Hotkey mode",
            "Push-to-talk: hold the hotkey while speaking. Toggle: press to start and again to stop.",
            ChoiceSettingDescriptor.EnumOptions<VoiceActivationMode>(m => m == VoiceActivationMode.Toggle ? "Toggle" : "Push-to-talk"),
            s => s.VoiceActivationMode,
            ChoiceSettingDescriptor<AppSettings>.EnumSetter<VoiceActivationMode>((s, v) => s with { VoiceActivationMode = v }))
        { Section = "Voice", EnabledWhen = AiOn, Keywords = [.. voiceKeywords, "push", "talk", "toggle", "hotkey"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.VoiceHotkey), SettingCategory.AiModels,
            "Voice hotkey",
            "Dictates into the focused field, or listens for a command when no field is focused. Use Ctrl or Alt with a key (Ctrl+Shift+Space, Alt+V) or a function key (F9); anything else keeps the current hotkey.",
            s => s.VoiceHotkey,
            (s, v) => s with { VoiceHotkey = Services.Voice.VoiceHotkey.TryParse(v)?.Display ?? s.VoiceHotkey })
        { Section = "Voice", Placeholder = Services.Voice.VoiceHotkey.DefaultText, EnabledWhen = AiOn, Keywords = [.. voiceKeywords, "hotkey", "shortcut", "key"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.EnableVoiceCommands), SettingCategory.AiModels,
            "Voice commands",
            "With no text field focused, the hotkey listens for a command (\"new note\", \"ملاحظة جديدة\").",
            s => s.EnableVoiceCommands, (s, v) => s with { EnableVoiceCommands = v })
        { Section = "Voice", EnabledWhen = AiOn, Keywords = [.. voiceKeywords, "command"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.VoiceSpokenConfirmations), SettingCategory.AiModels,
            "Spoken confirmations",
            "Answer \"Run this?\" with yes / نعم or no / لا.",
            s => s.VoiceSpokenConfirmations, (s, v) => s with { VoiceSpokenConfirmations = v })
        { Section = "Voice", EnabledWhen = AiOn, Keywords = [.. voiceKeywords, "confirm", "yes", "no"] });

        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.DefaultAgentCommand), SettingCategory.AiModels,
            "Agent command",
            "The agent that \"Send to Agent…\" starts in the terminal: the command name of any agent installed on this PC, such as claude, agy or codex. A pad can have its own in Pad ▾.",
            s => s.DefaultAgentCommand,
            (s, v) => string.IsNullOrWhiteSpace(v) ? s with { DefaultAgentCommand = null } : s with { DefaultAgentCommand = CliAgent.Parse(v) ?? s.DefaultAgentCommand })
        {
            Section = "Send to Agent", Placeholder = CliAgent.Default, Check = v => CliAgent.Parse(v) is null ? CliAgent.NameProblem : null,
            Keywords = ["agent", "claude", "agy", "codex", "terminal", "default"]
        });

        // MCP: Maswadda's local MCP server (L3.17) and what MCP clients may do. The token, external servers and web
        // search tool are edited in the AI workbench's MCP panel (Start / Stop and status live there too).
        string[] mcpKeywords = ["mcp", "server", "claude", "ide", "client", "tools"];
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.McpServerStartWithApp), SettingCategory.AiModels,
            "Start MCP server with Maswadda",
            "Serve boards to MCP clients (Claude Code, IDEs) on localhost when Maswadda starts. Off: start it from the AI workbench's MCP panel.",
            s => s.McpServerStartWithApp, (s, v) => s with { McpServerStartWithApp = v })
        { Section = "MCP", Keywords = [.. mcpKeywords, "startup", "automatic"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.McpServerPort), SettingCategory.AiModels,
            "MCP server port",
            "Loopback port of the streamable HTTP endpoint (http://127.0.0.1:PORT/mcp).",
            new NumberRange(1024, 65535, WholeNumber: true),
            s => s.McpServerPort, (s, v) => s with { McpServerPort = (int)v })
        { Section = "MCP", Keywords = [.. mcpKeywords, "port", "http", "localhost"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.McpServerEnableStdioBridge), SettingCategory.AiModels,
            "Allow stdio clients",
            "Accept clients that start Maswadda.McpBridge (stdio) and relay over a named pipe.",
            s => s.McpServerEnableStdioBridge, (s, v) => s with { McpServerEnableStdioBridge = v })
        { Section = "MCP", Keywords = [.. mcpKeywords, "stdio", "bridge", "pipe"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.McpAllowWriteTools), SettingCategory.AiModels,
            "Allow MCP write tools",
            "Let MCP clients create or move cards, connect cards and run repo commands.",
            s => s.McpAllowWriteTools, (s, v) => s with { McpAllowWriteTools = v })
        { Section = "MCP", Keywords = [.. mcpKeywords, "write", "edit", "permission"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.McpConfirmWriteTools), SettingCategory.AiModels,
            "Confirm each MCP change",
            "Ask in Maswadda before an MCP client changes a board or runs a command.",
            s => s.McpConfirmWriteTools, (s, v) => s with { McpConfirmWriteTools = v })
        { Section = "MCP", EnabledWhen = s => s.McpAllowWriteTools, Keywords = [.. mcpKeywords, "confirm", "approve", "ask"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.McpRepoCommandPrograms), SettingCategory.AiModels,
            "Repo command programs",
            "Programs maswadda_repo_command may start (comma separated); git is read-only. Empty restores dotnet,git.",
            s => s.McpRepoCommandPrograms, (s, v) => s with { McpRepoCommandPrograms = TextSettingDescriptor.Normalize(v) ?? AppSettings.Default.McpRepoCommandPrograms })
        { Section = "MCP", Placeholder = "dotnet,git", EnabledWhen = s => s.McpAllowWriteTools, Keywords = [.. mcpKeywords, "repo", "command", "git", "dotnet"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.McpRepoCommandTimeoutSeconds), SettingCategory.AiModels,
            "Repo command timeout",
            "A repo command started by an MCP client is stopped after this long.",
            new NumberRange(5, 1800, WholeNumber: true, Unit: "s"),
            s => s.McpRepoCommandTimeoutSeconds, (s, v) => s with { McpRepoCommandTimeoutSeconds = (int)v })
        { Section = "MCP", EnabledWhen = s => s.McpAllowWriteTools, Keywords = [.. mcpKeywords, "timeout", "repo"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.McpResearchMaxSources), SettingCategory.AiModels,
            "Web research sources",
            "Pages fetched and summarized per web research query.",
            new NumberRange(1, 8, WholeNumber: true),
            s => s.McpResearchMaxSources, (s, v) => s with { McpResearchMaxSources = (int)v })
        { Section = "MCP", Keywords = [.. mcpKeywords, "research", "web", "sources", "search"] });

        // ---------------- Performance ----------------
        list.Add(new InfoSettingDescriptor(
            EcoStatusInfo, SettingCategory.Performance,
            "Status",
            "What eco mode is doing right now. A leaf icon on the top toolbar shows while it is on.",
            _ => string.Empty)
        { Section = "Eco mode", Keywords = ["eco", "battery", "status"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.EcoModeEnabled), SettingCategory.Performance,
            "Eco mode",
            "Caps the threads and memory AI work may use so the canvas stays smooth and the battery lasts longer.",
            s => s.EcoModeEnabled, (s, v) => s with { EcoModeEnabled = v })
        { Section = "Eco mode", Keywords = ["eco", "battery", "power", "cpu", "ram", "smooth", "performance"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.EcoPauseBackgroundAiOnBattery), SettingCategory.Performance,
            "Pause background AI on battery",
            "Background enrichment and indexing wait until the PC is plugged in.",
            s => s.EcoPauseBackgroundAiOnBattery, (s, v) => s with { EcoPauseBackgroundAiOnBattery = v })
        { Section = "Eco mode", EnabledWhen = s => s.EcoModeEnabled, Keywords = ["battery", "background", "pause", "defer"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.EcoMaxCpuThreads), SettingCategory.Performance,
            "Most CPU threads for AI",
            "0 = automatic (half the cores, a quarter on battery).",
            new NumberRange(0, 256, WholeNumber: true, Unit: "threads"),
            s => s.EcoMaxCpuThreads, (s, v) => s with { EcoMaxCpuThreads = (int)v })
        { Section = "Eco mode", EnabledWhen = s => s.EcoModeEnabled, Keywords = ["threads", "cpu", "cores", "limit"] });
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.EcoMaxMemoryMegabytes), SettingCategory.Performance,
            "Most memory for AI",
            "0 = automatic (a quarter of the PC's memory, at most 2 GB).",
            new NumberRange(0, 262144, WholeNumber: true, Unit: "MB"),
            s => s.EcoMaxMemoryMegabytes, (s, v) => s with { EcoMaxMemoryMegabytes = (int)v })
        { Section = "Eco mode", EnabledWhen = s => s.EcoModeEnabled, Keywords = ["memory", "ram", "limit", "mb"] });
        list.Add(new ActionSettingDescriptor(
            ReleaseAiMemoryAction, SettingCategory.Performance,
            "Free AI memory now",
            "Hands memory the AI runtime keeps cached back to Windows.",
            "Free memory")
        { Section = "Eco mode", Keywords = ["memory", "free", "release", "cache"] });

        // ---------------- Diagnostics ----------------
        list.Add(new ActionSettingDescriptor(
            RunAiDoctorAction, SettingCategory.Diagnostics,
            "AI Doctor",
            "Checks devices, models for each role, model files and storage, and runs a short CPU/GPU self-test. Each problem comes with a fix.",
            "Run AI Doctor")
        { Section = DoctorSection, Keywords = ["doctor", "diagnose", "check", "gpu", "cpu", "models", "self-test", "problem"] });

        // ---------------- Integrations ----------------
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.ShowOutlookCalendar), SettingCategory.Integrations,
            "Outlook calendar",
            "Lets Calendar and Agenda cards show classic Outlook's appointments (title, time and place), and adds \"Add to Outlook\" to reminders and events. Nothing in Outlook is changed or sent, and nothing is stored. Not for the new Outlook app: use .ics files there.",
            s => s.ShowOutlookCalendar, (s, v) => s with { ShowOutlookCalendar = v })
        { Section = OutlookSection, Keywords = ["outlook", "calendar", "appointment", "meeting", "agenda"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.ShowOutlookMail), SettingCategory.Integrations,
            "Outlook mail",
            "Lets Mail cards read classic Outlook's mail when you click: the folder names, and each message's subject, sender, date, text and attachment names. It can't send, delete, move or mark mail as read. Mail is not stored, searched, logged or given to AI. Outlook may ask you to allow it. Not for the new Outlook app.",
            s => s.ShowOutlookMail, (s, v) => s with { ShowOutlookMail = v })
        { Section = OutlookSection, Keywords = ["outlook", "mail", "email", "inbox", "message"] });
        list.Add(new ActionSettingDescriptor(
            SetGitHubTokenAction, SettingCategory.Integrations,
            "GitHub token",
            "Lets Repository cards read private repositories, and more often. Public ones work without it. On GitHub, make a fine-grained personal access token for your repositories with these Read-only rights: Issues, Pull requests, Actions, Contents and Commit statuses. A Repository card where you allow changes needs Read and write for what you change. Signing in on an Account card goes before this token. It is encrypted for your Windows account (DPAPI), never shown again, and sent only to api.github.com.",
            "Set token…")
        { Section = RepositorySection, Keywords = ["github", "token", "repository", "issues", "pull request", "actions"] });
        list.Add(new ActionSettingDescriptor(
            RemoveGitHubTokenAction, SettingCategory.Integrations,
            "Remove the GitHub token",
            "Delete the saved token from this PC. It stays valid on GitHub until you delete it there too.",
            "Remove token")
        { Section = RepositorySection, EnabledWhen = s => !string.IsNullOrWhiteSpace(s.GitHubTokenProtected), Keywords = ["github", "token", "remove", "delete"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.GitHubAppClientId), SettingCategory.Integrations,
            "GitHub App client ID",
            "Lets Account cards sign in to GitHub in your browser. It is the public client ID of the GitHub App that Maswadda uses, not a secret. Leave it empty for the one that comes with Maswadda.",
            s => s.GitHubAppClientId, (s, v) => s with { GitHubAppClientId = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "Built in", Keywords = ["github", "app", "client", "sign in", "login", "account"],
            Check = t => GitHubAppRegistration.IsClientId(t.Trim()) ? null : "This is not a client ID. It has only letters, digits, dots and dashes."
        });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.GitHubAppName), SettingCategory.Integrations,
            "GitHub App name",
            "The name in the app's address, github.com/apps/NAME. “Choose repositories” on an Account card opens its page.",
            s => s.GitHubAppName, (s, v) => s with { GitHubAppName = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "Built in", Keywords = ["github", "app", "name", "install", "repositories", "account"],
            Check = t => GitHubAppRegistration.IsAppName(t.Trim()) ? null : "Only small letters, digits and dashes, as in the app's address."
        });
        list.Add(new ActionSettingDescriptor(
            SetGitLabTokenAction, SettingCategory.Integrations,
            "GitLab token",
            "Lets Repository cards read private projects on gitlab.com. On GitLab, make a personal access token with the scope read_api. A Repository card where you allow changes needs the scope api instead. Signing in on an Account card goes before this token. It is encrypted for your Windows account (DPAPI), never shown again, and sent only to gitlab.com.",
            "Set token…")
        { Section = RepositorySection, Keywords = ["gitlab", "token", "repository", "project", "issues", "merge request", "pipelines"] });
        list.Add(new ActionSettingDescriptor(
            RemoveGitLabTokenAction, SettingCategory.Integrations,
            "Remove the GitLab token",
            "Delete the saved token from this PC. It stays valid on GitLab until you revoke it there too.",
            "Remove token")
        { Section = RepositorySection, EnabledWhen = s => !string.IsNullOrWhiteSpace(s.GitLabTokenProtected), Keywords = ["gitlab", "token", "remove", "delete"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.GitLabClientId), SettingCategory.Integrations,
            "GitLab application ID",
            "Lets Account cards sign in to gitlab.com in your browser. It is the public ID of the application that Maswadda uses there, not a secret. Leave it empty for the one that comes with Maswadda.",
            s => s.GitLabClientId, (s, v) => s with { GitLabClientId = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "Built in", Keywords = ["gitlab", "application", "client", "sign in", "login", "account"],
            Check = t => GitHubAppRegistration.IsClientId(t.Trim()) ? null : "This is not an application ID. It has only letters, digits, dots and dashes."
        });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.GitLabServer), SettingCategory.Integrations,
            "GitLab server",
            "Your own GitLab server, for example git.example.com. Type only a server that you trust: Repository and Account cards then connect to it, over HTTPS only. Each token stays with the server it was made for.",
            s => s.GitLabServer, (s, v) => s with { GitLabServer = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "None", Keywords = ["gitlab", "server", "self-managed", "own", "company", "host", "address"],
            Check = t => GitLabServers.HostOf(t) is not null ? null : "Type the name of the server only, for example git.example.com. It must use HTTPS on its normal port."
        });
        list.Add(new ActionSettingDescriptor(
            SetGitLabServerTokenAction, SettingCategory.Integrations,
            "Token for your GitLab server",
            "The easy way in for your own server. There, make a personal access token with the scope read_api, or api where you allow changes. It is encrypted for your Windows account (DPAPI), never shown again, and sent only to the server above.",
            "Set token…")
        { Section = RepositorySection, EnabledWhen = s => GitLabServers.OwnServerOf(s) is not null, Keywords = ["gitlab", "server", "token", "self-managed", "own"] });
        list.Add(new ActionSettingDescriptor(
            RemoveGitLabServerTokenAction, SettingCategory.Integrations,
            "Remove the token for your GitLab server",
            "Delete the saved token from this PC. It stays valid on the server until you revoke it there too.",
            "Remove token")
        { Section = RepositorySection, EnabledWhen = s => !string.IsNullOrWhiteSpace(s.GitLabServerTokenProtected), Keywords = ["gitlab", "server", "token", "remove", "delete"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.GitLabServerClientId), SettingCategory.Integrations,
            "Application ID on your GitLab server",
            "Lets Account cards sign in to your own server in your browser, when it has GitLab 17.9 or later. It is the public ID of an application that you or the server's administrator made there, not a secret. Without it a token works.",
            s => s.GitLabServerClientId, (s, v) => s with { GitLabServerClientId = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "None", Keywords = ["gitlab", "server", "application", "client", "sign in", "login", "account"],
            Check = t => GitHubAppRegistration.IsClientId(t.Trim()) ? null : "This is not an application ID. It has only letters, digits, dots and dashes."
        });
        list.Add(new ActionSettingDescriptor(
            SetAzureDevOpsTokenAction, SettingCategory.Integrations,
            "Azure DevOps token",
            "Lets Repository cards read your organization. In Azure DevOps, open User settings › Personal access tokens and make a token for that one organization with these rights only: Work Items (Read), Code (Read) and Build (Read). A Repository card where you allow changes needs Work Items (Read & write), Code (Read & write) and Build (Read & execute). Signing in on an Account card goes before this token. It is encrypted for your Windows account (DPAPI), never shown again, and sent only to dev.azure.com.",
            "Set token…")
        { Section = RepositorySection, Keywords = ["azure", "devops", "token", "repository", "work items", "pull request", "pipelines"] });
        list.Add(new ActionSettingDescriptor(
            RemoveAzureDevOpsTokenAction, SettingCategory.Integrations,
            "Remove the Azure DevOps token",
            "Delete the saved token from this PC. It stays valid in Azure DevOps until you revoke it there too.",
            "Remove token")
        { Section = RepositorySection, EnabledWhen = s => !string.IsNullOrWhiteSpace(s.AzureDevOpsTokenProtected), Keywords = ["azure", "devops", "token", "remove", "delete"] });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.AzureDevOpsClientId), SettingCategory.Integrations,
            "Microsoft application ID",
            "Lets Account cards sign in to Azure DevOps, and Teams Chat cards to Microsoft Teams, in your browser with a work or school account. It is the public application (client) ID of the app that Maswadda uses at Microsoft Entra, not a secret. Leave it empty for the one that comes with Maswadda.",
            s => s.AzureDevOpsClientId, (s, v) => s with { AzureDevOpsClientId = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "Built in", Keywords = ["azure", "devops", "teams", "microsoft", "entra", "application", "client", "sign in", "login", "account"],
            Check = t => AzureDevOpsRegistration.IsClientId(t.Trim()) ? null : "This is not an application ID. It looks like 00000000-0000-0000-0000-000000000000."
        });
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.AzureDevOpsTenant), SettingCategory.Integrations,
            "Microsoft tenant",
            "Only for an app that belongs to one organization: its tenant ID or a domain, for example contoso.com. Leave it empty for any work or school account. Personal Microsoft accounts can't sign in to Azure DevOps this way; use a token for them.",
            s => s.AzureDevOpsTenant, (s, v) => s with { AzureDevOpsTenant = TextSettingDescriptor.Normalize(v) })
        {
            Section = RepositorySection, Placeholder = "Any organization", Keywords = ["azure", "devops", "microsoft", "entra", "tenant", "directory", "organization", "account"],
            Check = t => AzureDevOpsRegistration.IsTenant(t.Trim()) ? null : "Type a tenant ID or a domain such as contoso.com."
        });
        list.Add(new ActionSettingDescriptor(
            SetGiphyKeyAction, SettingCategory.Integrations,
            "GIPHY API key",
            "Your own free GIPHY key for the GIF / Sticker picker. It is encrypted for your Windows account (DPAPI) and never shown again.",
            "Set key…")
        { Section = GiphySection, Keywords = ["giphy", "gif", "sticker", "api", "key", "token"] });
        list.Add(new ActionSettingDescriptor(
            RemoveGiphyKeyAction, SettingCategory.Integrations,
            "Remove the GIPHY key",
            "Delete the saved key from this PC. The picker asks for a key again the next time it opens.",
            "Remove key")
        { Section = GiphySection, EnabledWhen = s => !string.IsNullOrWhiteSpace(s.GiphyApiKeyProtected), Keywords = ["giphy", "key", "remove", "delete"] });
        list.Add(new ActionSettingDescriptor(
            GetGiphyKeyAction, SettingCategory.Integrations,
            "Get a free key",
            "Open the GIPHY developer dashboard in your browser, create an app and copy its API key.",
            "Open developers.giphy.com")
        { Section = GiphySection, Keywords = ["giphy", "key", "developer", "dashboard", "free"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.GiphyContentRating), SettingCategory.Integrations,
            "Content rating",
            "The most mature GIPHY rating the picker may show.",
            GiphyRatingOptions,
            s => GiphyContentOptions.NormalizeRating(s.GiphyContentRating),
            (s, v) => s with { GiphyContentRating = GiphyContentOptions.NormalizeRating(v as string) })
        { Section = GiphySection, Keywords = ["giphy", "rating", "safe", "pg", "g", "content", "filter"] });
        list.Add(new ChoiceSettingDescriptor(
            nameof(AppSettings.GiphyLanguage), SettingCategory.Integrations,
            "Search language",
            "Language GIPHY uses to match search phrases and regional results.",
            GiphyLanguageOptions,
            s => GiphyContentOptions.NormalizeLanguage(s.GiphyLanguage),
            (s, v) => s with { GiphyLanguage = GiphyContentOptions.NormalizeLanguage(v as string) })
        { Section = GiphySection, Keywords = ["giphy", "language", "arabic", "english", "search"] });

        // ---------------- Shortcuts ----------------
        foreach ((string action, string keys, string section) in Shortcuts)
        {
            list.Add(new InfoSettingDescriptor("Shortcut:" + action, SettingCategory.Shortcuts, action, string.Empty, _ => keys)
            { Section = section, IsShortcut = true, Keywords = ["shortcut", "key", "keyboard", keys] });
        }

        // ---------------- Logs & About ----------------
        list.Add(new InfoSettingDescriptor(
            "Version", SettingCategory.LogsAbout,
            "Maswadda version",
            "The version of the app you are running.",
            _ => AppVersion)
        { Section = "About", Keywords = ["version", "about", "build"] });
        list.Add(new InfoSettingDescriptor(
            "DataFolder", SettingCategory.LogsAbout,
            "Data folder",
            "Where your pads, vault files, settings and logs are stored.",
            _ => MaswaddaStorageOptions.Default.DataDirectory)
        { Section = "About", Keywords = ["data", "folder", "database", "sqlite", "vault"] });
        list.Add(new ActionSettingDescriptor(
            OpenDataFolderAction, SettingCategory.LogsAbout,
            "Open the data folder",
            "Show the data folder in File Explorer.",
            "Open data folder")
        { Section = "About", Keywords = ["data", "folder", "explorer", "vault"] });
        list.Add(new ActionSettingDescriptor(
            OpenLogsFolderAction, SettingCategory.LogsAbout,
            "Open the logs folder",
            "Show the daily log files in File Explorer (useful when reporting a problem).",
            "Open logs folder")
        { Section = "Logs", Keywords = ["logs", "folder", "diagnostics", "explorer"] });
        list.Add(new ToggleSettingDescriptor(
            nameof(AppSettings.VerboseLogging), SettingCategory.LogsAbout,
            "Verbose logging",
            "Write detailed diagnostic messages to the log files. Takes effect immediately.",
            s => s.VerboseLogging, (s, v) => s with { VerboseLogging = v })
        { Section = "Logs", Keywords = ["debug", "diagnostics", "logs", "verbose"] });
        list.Add(new ActionSettingDescriptor(
            ResetAllAction, SettingCategory.LogsAbout,
            "Reset all settings",
            "Put every setting back to its default. Your pads and cards are not touched.",
            "Reset to defaults…")
        { Section = "Reset", Keywords = ["reset", "defaults", "restore"] });

        return list;
    }

    public static string AppVersion
    {
        get
        {
            Assembly assembly = typeof(SettingsCatalog).Assembly;
            string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                int plus = informational.IndexOf('+', StringComparison.Ordinal);
                return plus > 0 ? informational[..plus] : informational;
            }

            return assembly.GetName().Version?.ToString() ?? "1.0";
        }
    }

    public static string PaperStyleLabel(StudySheetPaperStyle style) => style switch
    {
        StudySheetPaperStyle.Lined => "Lined paper",
        StudySheetPaperStyle.Grid => "Grid paper",
        StudySheetPaperStyle.Sticky => "Sticky note",
        StudySheetPaperStyle.Archive => "Archive paper",
        _ => "Clean white"
    };

    private static void AddAiToggle(
        List<SettingDescriptor> list,
        string key,
        string label,
        string description,
        Func<AppSettings, bool> get,
        Func<AppSettings, bool, AppSettings> set,
        string section,
        params string[] keywords)
    {
        list.Add(new ToggleSettingDescriptor(key, SettingCategory.AiModels, label, description, get, set)
        { Section = section, EnabledWhen = AiOn, Keywords = ["ai", .. keywords] });
    }
}
