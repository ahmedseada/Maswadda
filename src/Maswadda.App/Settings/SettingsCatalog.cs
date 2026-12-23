using System.Reflection;
using Maswadda.App.CanvasLayer;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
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
    public const string CheckModelsAction = "CheckInstalledModels";
    public const string RunAiDoctorAction = "RunAiDoctor";
    public const string ReleaseAiMemoryAction = "ReleaseAiMemory";
    public const string ClearDefaultImageAction = "ClearDefaultPadImage";
    public const string EcoStatusInfo = "EcoStatus";
    public const string AiStatusInfo = "AiStatus";
    public const string SetGiphyKeyAction = "SetGiphyApiKey";
    public const string RemoveGiphyKeyAction = "RemoveGiphyApiKey";
    public const string GetGiphyKeyAction = "GetGiphyApiKey";

    /// <summary>Section of Integrations holding the GIPHY rows.</summary>
    public const string GiphySection = "GIPHY (GIF / Sticker picker)";
    public const string CheckVoiceReadinessAction = "CheckVoiceReadiness";

    /// <summary>Section of AI &amp; Models that lists installed models with their fit verdicts.</summary>
    public const string InstalledModelsSection = "Installed models";

    /// <summary>Section of Diagnostics that lists the AI Doctor's checks.</summary>
    public const string DoctorSection = "AI Doctor";

    private static readonly Func<AppSettings, bool> AiOn = s => s.EnableAiFeatures;

    public static IReadOnlyList<SettingCategoryInfo> Categories { get; } =
    [
        new(SettingCategory.General, "General", "Notifications, deleting, previews, audio, dropped files and exports", "IconSettings"),
        new(SettingCategory.Appearance, "Appearance", "Theme, background of new pads and the look of new notes", "IconPalette"),
        new(SettingCategory.Canvas, "Canvas", "Snap grid size and zoom", "IconGrid"),
        new(SettingCategory.Elements, "Elements", "Defaults for code blocks and other elements", "IconCode"),
        new(SettingCategory.Pads, "Pads", "Snapping for new pads", "IconNote"),
        new(SettingCategory.AiModels, "AI & Models", "Idrak AI features, models and compute devices", "IconSparkle"),
        new(SettingCategory.Performance, "Performance", "Eco mode: keep the canvas smooth and save battery", "IconFit"),
        new(SettingCategory.Diagnostics, "Diagnostics", "AI Doctor: what works on this PC and what to fix", "IconPreview"),
        new(SettingCategory.Integrations, "Integrations", "Online services: the GIPHY key and content options of the GIF / Sticker picker", "IconSparkle"),
        new(SettingCategory.Shortcuts, "Shortcuts", "Keyboard and mouse shortcuts", "IconQuickText"),
        new(SettingCategory.LogsAbout, "Logs & About", "Version, data folders, logging and reset", "IconActivity")
    ];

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
        new("csharp", "C#"),
        new("python", "Python"),
        new("javascript", "JavaScript"),
        new("typescript", "TypeScript"),
        new("json", "JSON"),
        new("xml", "XML"),
        new("html", "HTML"),
        new("css", "CSS"),
        new("sql", "SQL"),
        new("powershell", "PowerShell"),
        new("bash", "Bash"),
        new("markdown", "Markdown"),
        new("plaintext", "Plain text")
    ];

    /// <summary>Every real keyboard and mouse shortcut, as shown on the Shortcuts page.</summary>
    // WAVE2-MERGE: when the shared action registry lands (F defines it, B1 consumes it), build this list from the
    // registry's shortcut fields instead of keeping it by hand.
    public static IReadOnlyList<(string Action, string Keys, string Section)> Shortcuts { get; } =
    [
        ("Quick Open (pads, cards, commands)", "Ctrl+P", "Navigation"),
        ("Command palette", "Ctrl+Shift+P  or  Ctrl+K", "Navigation"),
        ("Search text in all pads", "Ctrl+F", "Navigation"),
        ("Open Settings", "Ctrl+,", "Navigation"),
        ("Show or hide the sidebar", "Ctrl+B", "Navigation"),
        ("Close the open panel, or clear the selection", "Esc", "Navigation"),
        ("New note at the centre of the view", "Ctrl+N", "Cards"),
        ("New quick text where you click", "Double-click empty canvas", "Cards"),
        ("Paste as cards", "Ctrl+V", "Cards"),
        ("Select every card", "Ctrl+A", "Cards"),
        ("Add or remove a card from the selection", "Ctrl+click  or  Shift+click", "Cards"),
        ("Rename the selected card", "F2", "Cards"),
        ("Delete the selected cards or link", "Delete", "Cards"),
        ("AI code completion at the cursor", "Ctrl+Space", "Cards"),
        ("Pan the view", "Right-drag  or  middle-drag", "View"),
        ("Zoom at the cursor", "Mouse wheel", "View"),
        ("Fit all cards in view", "Ctrl+0", "View"),
        ("Export the pad as a PNG image", "Ctrl+E", "View")
    ];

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
            "Language a new code block starts with. You can still type any language in the block's Lang box.",
            CodeLanguages,
            s => CodeLanguages.FirstOrDefault(o => string.Equals((string)o.Value, s.DefaultCodeLanguage, StringComparison.OrdinalIgnoreCase))?.Value ?? s.DefaultCodeLanguage,
            (s, v) => v is string lang ? s with { DefaultCodeLanguage = lang } : s)
        { Section = "Code blocks", Keywords = ["language", "syntax", "csharp", "python", "code"] });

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
            "Master switch for every Idrak AI action. Everything runs locally on tiny models.",
            s => s.EnableAiFeatures, (s, v) => s with { EnableAiFeatures = v })
        { Section = "Idrak AI", Keywords = ["ai", "idrak", "enable", "llm"] });
        AddAiToggle(list, nameof(AppSettings.EnableVoiceTranscription), "Voice transcription", "Turn voice notes into text.",
            s => s.EnableVoiceTranscription, (s, v) => s with { EnableVoiceTranscription = v }, "Features", "speech", "whisper", "audio");
        AddAiToggle(list, nameof(AppSettings.EnableImageAndPdfOcr), "Read text from images and PDFs (OCR)", "Extract text from pictures and scanned documents.",
            s => s.EnableImageAndPdfOcr, (s, v) => s with { EnableImageAndPdfOcr = v }, "Features", "ocr", "vision", "scan");
        AddAiToggle(list, nameof(AppSettings.EnableSmartSummariesAndRewrite), "Summaries and rewriting", "Summarize, rewrite, translate and title cards.",
            s => s.EnableSmartSummariesAndRewrite, (s, v) => s with { EnableSmartSummariesAndRewrite = v }, "Features", "summary", "rewrite", "translate");
        AddAiToggle(list, nameof(AppSettings.EnableLocalRagSearch), "Meaning-based search", "Find cards by meaning with a local embedding model.",
            s => s.EnableLocalRagSearch, (s, v) => s with { EnableLocalRagSearch = v }, "Features", "rag", "semantic", "embedding", "search");
        AddAiToggle(list, nameof(AppSettings.EnableThinkingReasoningCards), "Show reasoning cards", "AI replies add a folded \"Reasoning trace\" card next to the answer.",
            s => s.EnableThinkingReasoningCards, (s, v) => s with { EnableThinkingReasoningCards = v }, "Features", "think", "reasoning", "trace");
        AddAiToggle(list, nameof(AppSettings.EnableBatchDropEnrichment), "Enrich dropped batches", "When 3 or more files are dropped at once, tag and describe them in the background.",
            s => s.EnableBatchDropEnrichment, (s, v) => s with { EnableBatchDropEnrichment = v }, "Features", "batch", "drop", "enrich", "queue");
        AddAiToggle(list, nameof(AppSettings.AutoCompactLargeVaultImages), "Shrink large dropped images", "Images over 1 MB copied into the vault are resized and recompressed automatically.",
            s => s.AutoCompactLargeVaultImages, (s, v) => s with { AutoCompactLargeVaultImages = v }, "Features", "compress", "image", "vault", "optimize");

        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.IdrakModelsDirectory), SettingCategory.AiModels,
            "Models folder",
            "Folder holding the Idrak model files. Leave empty for the default folder.",
            s => s.IdrakModelsDirectory, (s, v) => s with { IdrakModelsDirectory = TextSettingDescriptor.Normalize(v) })
        { Section = "Models", IsPath = true, Placeholder = "Default models folder", EnabledWhen = AiOn, Keywords = ["models", "folder", "directory", "path", "gguf", "onnx"] });
        AddAiToggle(list, nameof(AppSettings.EnableSpeculativeDecoding), "Faster replies with a draft model", "Speculative decoding: a tiny draft model proposes words that the main model checks.",
            s => s.EnableSpeculativeDecoding, (s, v) => s with { EnableSpeculativeDecoding = v }, "Models", "speculative", "turbo", "draft");
        list.Add(new TextSettingDescriptor(
            nameof(AppSettings.SpeculativeDraftModelName), SettingCategory.AiModels,
            "Draft model",
            "Name of the draft model to use. Leave empty to pick one automatically.",
            s => s.SpeculativeDraftModelName, (s, v) => s with { SpeculativeDraftModelName = TextSettingDescriptor.Normalize(v) })
        { Section = "Models", Placeholder = "Automatic", EnabledWhen = s => s.EnableAiFeatures && s.EnableSpeculativeDecoding, Keywords = ["speculative", "draft", "model"] });
        AddAiToggle(list, nameof(AppSettings.KeepTinyModelsWarm), "Keep tiny models loaded", "Completion and embedding models stay in memory for instant answers.",
            s => s.KeepTinyModelsWarm, (s, v) => s with { KeepTinyModelsWarm = v }, "Models", "warm", "memory", "cache");
        list.Add(new NumberSettingDescriptor(
            nameof(AppSettings.HeavyModelIdleMinutes), SettingCategory.AiModels,
            "Unload big models after",
            "Minutes of inactivity before larger models are freed from memory. -1 keeps them loaded.",
            new NumberRange(-1, 240, WholeNumber: true, Unit: "min"),
            s => s.HeavyModelIdleMinutes, (s, v) => s with { HeavyModelIdleMinutes = (int)v })
        { Section = "Models", EnabledWhen = AiOn, Keywords = ["idle", "unload", "memory", "timeout"] });
        list.Add(new ActionSettingDescriptor(
            CheckModelsAction, SettingCategory.AiModels,
            "Will my models run here?",
            "Reads each installed model's size and checks it against this PC's memory: Tiny (AI features use it), Too large for the tiny rule, or Too big.",
            "Check models")
        { Section = InstalledModelsSection, Keywords = ["model", "fit", "size", "tiny", "memory", "gguf", "verdict"] });
        list.Add(new ActionSettingDescriptor(
            UnloadIdleModelsAction, SettingCategory.AiModels,
            "Loaded models",
            "Free the memory used by big models that are not in use right now.",
            "Unload idle models")
        { Section = "Models", EnabledWhen = AiOn, Keywords = ["unload", "memory", "cache", "ram", "vram"] });

        AddDevice(list, nameof(AppSettings.PreferredIdrakDevice), "Default compute device", "Hardware used by AI features that have no device of their own below.",
            s => s.PreferredIdrakDevice, (s, v) => s with { PreferredIdrakDevice = v });
        AddDevice(list, nameof(AppSettings.TextModelDevice), "Text, chat and completion", "Hardware for text models.",
            s => s.TextModelDevice, (s, v) => s with { TextModelDevice = v });
        AddDevice(list, nameof(AppSettings.VisionModelDevice), "Vision and OCR", "Hardware for image models.",
            s => s.VisionModelDevice, (s, v) => s with { VisionModelDevice = v });
        AddDevice(list, nameof(AppSettings.SpeechModelDevice), "Speech", "Hardware for transcription models.",
            s => s.SpeechModelDevice, (s, v) => s with { SpeechModelDevice = v });
        AddDevice(list, nameof(AppSettings.EmbeddingModelDevice), "Embeddings", "Hardware for meaning-based search models.",
            s => s.EmbeddingModelDevice, (s, v) => s with { EmbeddingModelDevice = v });
        list.Add(new ActionSettingDescriptor(
            ProbeHardwareAction, SettingCategory.AiModels,
            "Detected hardware",
            "Look again for CPUs and GPUs that AI features can use.",
            "Detect again")
        { Section = "Compute devices", Keywords = ["gpu", "cpu", "cuda", "vulkan", "hardware", "probe"] });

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

    private static void AddDevice(
        List<SettingDescriptor> list,
        string key,
        string label,
        string description,
        Func<AppSettings, IdrakComputeDevice> get,
        Func<AppSettings, IdrakComputeDevice, AppSettings> set)
    {
        list.Add(new ChoiceSettingDescriptor(
            key, SettingCategory.AiModels, label, description,
            ChoiceSettingDescriptor.EnumOptions<IdrakComputeDevice>(d => d switch
            {
                IdrakComputeDevice.Cpu => "CPU",
                IdrakComputeDevice.Cuda => "NVIDIA GPU (CUDA)",
                IdrakComputeDevice.Vulkan => "Any GPU (Vulkan)",
                IdrakComputeDevice.Hip => "AMD GPU (HIP)",
                _ => "Automatic"
            }),
            s => get(s),
            ChoiceSettingDescriptor<AppSettings>.EnumSetter(set))
        { Section = "Compute devices", EnabledWhen = AiOn, Keywords = ["device", "gpu", "cpu", "cuda", "vulkan", "hardware", "compute"] });
    }
}
