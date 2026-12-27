using Maswadda.Application.Models;

namespace Maswadda.Application.Ai;

/// <summary>Every user-facing AI feature, so readiness, buttons, tooltips and messages refer to the same thing.</summary>
public enum AiFeatureId
{
    Summarize = 0,
    Rewrite = 1,
    SuggestBullets = 2,
    Translate = 3,
    AutoTitle = 4,
    CodeCompletion = 5,
    AutoTag = 6,
    MindMap = 7,
    BranchReply = 8,
    ScratchpadToCode = 9,
    WebSummary = 10,
    Transcribe = 11,
    LiveDictation = 12,
    TimestampedTranscript = 13,
    TextToSpeech = 14,
    WordAlignment = 15,
    ImageOcr = 16,
    HybridSearch = 18,
    CleanAudio = 19,
    BatchEnrichment = 20,
    AskMaswadda = 21,
    CodeChecker = 22,
    RelatedCards = 23,
    CorrectWriting = 55,
    ExplainSimply = 56,
    WeekSummary = 57,
    AskPads = 40,
    PadChat = 41,
    ChatCard = 42,
    PdfText = 30,
    AskPdf = 31,
    AskPage = 32,
    AskFolder = 33,
    TaskSteps = 45,
    ActionItems = 46,
    SuggestCards = 47,
    MeetingPage = 48,
    TranslateCode = 60,
    DiagramFromCode = 61,
    ImproveCode = 62,
    WhatChanged = 63,
    PadAgent = 64,
    AgenticCode = 65,
    AskDatabase = 66,
    Slides = 70,
    WriteDocs = 71,
    FillCard = 72
}

/// <summary>The kind of model a feature needs (one model per slot).</summary>
public enum AiModelSlot
{
    None = 0,
    Chat = 1,
    Coder = 2,
    Embedding = 3,
    Speech = 4,
    LineOcr = 5,
    Denoise = 6,
    SpeechSynthesis = 7,

    /// <summary>The features that write or explain code: any chat or coder model, the chat model until the user chooses.</summary>
    CodeHelp = 8,

    /// <summary>The pad agent: any chat model, the one of the chats until the user chooses.</summary>
    PadAgent = 9
}

/// <summary>The settings switch a feature obeys besides <see cref="AppSettings.EnableAiFeatures"/>.</summary>
public enum AiFeatureToggle
{
    None = 0,
    SmartText = 1,
    VoiceTranscription = 2,
    ImageOcr = 3,
    LocalSearch = 4,
    BatchEnrichment = 5
}

/// <summary>
/// One AI feature: its model slot, its settings switch, and whether it still runs (with a
/// fallback) when its model is missing.
/// </summary>
public sealed record AiFeatureDescriptor(
    AiFeatureId Id,
    string DisplayName,
    AiModelSlot Slot,
    AiFeatureToggle Toggle,
    bool RequiresAi,
    string? FallbackDescription,
    string Summary);

/// <summary>The declared AI features.</summary>
public static class AiFeatureCatalog
{
    private static readonly AiFeatureDescriptor[] Descriptors =
    [
        new(AiFeatureId.Summarize, "Summarize", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Summarizes cards into bullet points."),
        new(AiFeatureId.Rewrite, "Rewrite", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Rewrites a card (presets: formal Arabic, executive bullets, table, checklist)."),
        new(AiFeatureId.SuggestBullets, "Suggest bullets", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Suggests bullet points for a card title."),
        new(AiFeatureId.Translate, "Translate AR↔EN", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Translates a card between Arabic and English."),
        new(AiFeatureId.AutoTitle, "Auto-title", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Writes a short title for a card."),
        new(AiFeatureId.CodeCompletion, "Code completion (FIM)", AiModelSlot.Coder, AiFeatureToggle.None, true, null, "Fills code in at the caret with a fill-in-the-middle coder model."),
        new(AiFeatureId.AutoTag, "Auto-tag", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Tags a card as Task, Decision, Risk, Idea or Reference."),
        new(AiFeatureId.MindMap, "Prompt to mind map", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Turns a prompt into connected cards."),
        new(AiFeatureId.BranchReply, "Branch conversation", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Continues a thread of connected cards."),
        new(AiFeatureId.ScratchpadToCode, "Scratchpad to code", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Turns selected cards into code or a coding-agent prompt."),
        new(AiFeatureId.WebSummary, "Web search summary", AiModelSlot.Chat, AiFeatureToggle.None, true, "a list of the top results", "Summarizes web search results."),
        new(AiFeatureId.Transcribe, "Transcribe audio", AiModelSlot.Speech, AiFeatureToggle.VoiceTranscription, true, null, "Turns a voice note into text."),
        new(AiFeatureId.LiveDictation, "Live dictation", AiModelSlot.Speech, AiFeatureToggle.VoiceTranscription, true, null, "Types what you say as you speak."),
        new(AiFeatureId.TimestampedTranscript, "Timestamped transcript and subtitles", AiModelSlot.Speech, AiFeatureToggle.VoiceTranscription, true, null, "Transcript synced to the audio, with SRT/VTT export."),
        new(AiFeatureId.TextToSpeech, "Read aloud (TTS)", AiModelSlot.SpeechSynthesis, AiFeatureToggle.None, true, null, "Speaks a card's text into an audio card."),
        new(AiFeatureId.WordAlignment, "Word highlighting", AiModelSlot.None, AiFeatureToggle.None, true, null, "Highlights each word of a script as the audio plays. Needs a CTC speech model."),
        new(AiFeatureId.ImageOcr, "Read text in images (OCR)", AiModelSlot.LineOcr, AiFeatureToggle.ImageOcr, true, null, "Reads Arabic and English text lines in an image."),
        new(AiFeatureId.HybridSearch, "Search by meaning", AiModelSlot.Embedding, AiFeatureToggle.LocalSearch, false, "keyword search only", "Finds cards by meaning as well as by words, across all pads."),
        new(AiFeatureId.RelatedCards, "Related cards", AiModelSlot.Embedding, AiFeatureToggle.LocalSearch, true, null, "Finds the cards closest in meaning to a card or a text."),
        new(AiFeatureId.CleanAudio, "Clean audio", AiModelSlot.Denoise, AiFeatureToggle.None, false, "the built-in spectral denoiser", "Removes background noise from a voice note."),
        new(AiFeatureId.BatchEnrichment, "Background text extraction", AiModelSlot.None, AiFeatureToggle.BatchEnrichment, true, null, "Extracts text from dropped images and audio in the background."),
        new(AiFeatureId.AskMaswadda, "Ask Maswadda", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Answers questions and plans board commands in plain language."),
        new(AiFeatureId.CodeChecker, "Code checker", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Explains, diagnoses and validates a coding task, and drafts snippets (Checker panel)."),
        new(AiFeatureId.CorrectWriting, "Correct my writing", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Fixes spelling and grammar in a text card, in its own language."),
        new(AiFeatureId.ExplainSimply, "Explain more simply", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Explains a text card in simpler words with an example, as a linked card."),
        new(AiFeatureId.WeekSummary, "Summary of my week", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Writes the short text above the lists of \"My week\"."),
        new(AiFeatureId.AskPads, "Ask my pads", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Answers a question from the cards on all pads and names them."),
        new(AiFeatureId.PadChat, "Chat beside the pad", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Talks with you about the selected cards."),
        new(AiFeatureId.ChatCard, "Chat card", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Talks with you about the cards of its pad, and names the cards it used."),
        new(AiFeatureId.PadAgent, "Pad agent", AiModelSlot.PadAgent, AiFeatureToggle.None, true, null, "Changes the cards of its pad when you ask in a Chat card with the agent on. It asks before every change."),
        new(AiFeatureId.PdfText, "Text of a PDF", AiModelSlot.None, AiFeatureToggle.None, true, null, "Reads the text of a PDF card, page by page. Pages that are pictures also need the Image OCR model."),
        new(AiFeatureId.AskPdf, "Ask a PDF", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Answers a question about a PDF card, with the pages the answer comes from."),
        new(AiFeatureId.AskPage, "Ask a web page", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Answers a question about the page of a link card, from the page's text."),
        new(AiFeatureId.AskFolder, "Ask a folder", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Answers a question about the files of a folder card, with file names and lines."),
        new(AiFeatureId.TaskSteps, "Break a task into steps", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Proposes the steps of a task, to tick and edit."),
        new(AiFeatureId.ActionItems, "Find action items", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Finds who does what by when in a note, to tick and edit."),
        new(AiFeatureId.SuggestCards, "Suggest the right cards", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Proposes reminder, contact, checklist, table and decision cards for a note."),
        new(AiFeatureId.MeetingPage, "Meeting page", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Summary, decisions and tasks of a recording. Needs a speech model too."),
        new(AiFeatureId.Slides, "Slides", AiModelSlot.Chat, AiFeatureToggle.SmartText, true, null, "Turns a pad, or the selected cards, into short slides to edit and show full screen."),
        new(AiFeatureId.TranslateCode, "Translate code", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Writes a code card again in another programming language, as a linked card."),
        new(AiFeatureId.DiagramFromCode, "Diagram from code", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Draws the classes or the steps of a code card as a Mermaid diagram."),
        new(AiFeatureId.ImproveCode, "Improve code", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Proposes a cleaner version of a code card, as a difference to accept or not."),
        new(AiFeatureId.WriteDocs, "Write docs", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Writes a README, or a page about the classes and methods, of a code card or a folder."),
        new(AiFeatureId.WhatChanged, "What changed?", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Tells what changed in a folder since its last commit, with a commit message to copy."),
        new(AiFeatureId.AgenticCode, "Agentic Code", AiModelSlot.CodeHelp, AiFeatureToggle.None, true, null, "Does a coding job in a safe copy of a folder, with the model chosen in the card."),
        new(AiFeatureId.AskDatabase, "Ask the database", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Writes a query that only reads for a question on a Database card. It does not run it."),
        new(AiFeatureId.FillCard, "Fill a card", AiModelSlot.Chat, AiFeatureToggle.None, true, null, "Writes the content of any card from what you type or say, shown before you accept it. It runs nothing."),
    ];

    private static readonly Dictionary<AiFeatureId, AiFeatureDescriptor> ById = Descriptors.ToDictionary(d => d.Id);

    /// <summary>All declared features.</summary>
    public static IReadOnlyList<AiFeatureDescriptor> All => Descriptors;

    /// <summary>The descriptor of <paramref name="id"/>.</summary>
    public static AiFeatureDescriptor Get(AiFeatureId id) => ById[id];

    /// <summary>The label of a feature switch, as the Settings page shows it.</summary>
    public static string ToggleLabel(AiFeatureToggle toggle) => toggle switch
    {
        AiFeatureToggle.SmartText => "Smart summaries & rewrite",
        AiFeatureToggle.VoiceTranscription => "Voice transcription",
        AiFeatureToggle.ImageOcr => "Image OCR",
        AiFeatureToggle.LocalSearch => "Local search by meaning",
        AiFeatureToggle.BatchEnrichment => "Background text extraction on drop",
        _ => string.Empty
    };

    /// <summary>Whether the feature's own switch is on in <paramref name="settings"/>.</summary>
    public static bool IsToggleOn(AiFeatureToggle toggle, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return toggle switch
        {
            AiFeatureToggle.SmartText => settings.EnableSmartSummariesAndRewrite,
            AiFeatureToggle.VoiceTranscription => settings.EnableVoiceTranscription,
            AiFeatureToggle.ImageOcr => settings.EnableImageAndPdfOcr,
            AiFeatureToggle.LocalSearch => settings.EnableLocalRagSearch,
            AiFeatureToggle.BatchEnrichment => settings.EnableBatchDropEnrichment,
            _ => true
        };
    }

    /// <summary>What a slot's model is called in messages ("tiny chat").</summary>
    public static string SlotPurpose(AiModelSlot slot) => slot switch
    {
        AiModelSlot.Chat or AiModelSlot.PadAgent => "chat",
        AiModelSlot.Coder => "fill-in-the-middle coder",
        AiModelSlot.CodeHelp => "chat or coder",
        AiModelSlot.Embedding => "text embedding",
        AiModelSlot.Speech => "speech recognition (Whisper)",
        AiModelSlot.LineOcr => "line OCR (CRNN)",
        AiModelSlot.Denoise => "RNNoise denoising",
        AiModelSlot.SpeechSynthesis => "text-to-speech",
        _ => "AI"
    };
}
