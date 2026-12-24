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
    RelatedCards = 23
}

/// <summary>The kind of model a feature needs (one model per slot is resolved by the tier policy).</summary>
public enum AiModelSlot
{
    None = 0,
    Chat = 1,
    Coder = 2,
    Embedding = 3,
    Speech = 4,
    LineOcr = 5,
    Denoise = 6,
    SpeechSynthesis = 7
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
/// One AI feature: its model slot, the lowest tier it runs at, its settings switch, and whether it still runs (with a
/// fallback) when its model is missing.
/// </summary>
public sealed record AiFeatureDescriptor(
    AiFeatureId Id,
    string DisplayName,
    AiModelSlot Slot,
    AiModelTier MinimumTier,
    AiFeatureToggle Toggle,
    bool RequiresAi,
    string? FallbackDescription,
    string Summary);

/// <summary>The declared AI features. Each declares its minimum tier; every current feature runs at Tiny.</summary>
public static class AiFeatureCatalog
{
    private static readonly AiFeatureDescriptor[] Descriptors =
    [
        new(AiFeatureId.Summarize, "Summarize", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Summarizes cards into bullet points."),
        new(AiFeatureId.Rewrite, "Rewrite", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Rewrites a card (presets: formal Arabic, executive bullets, table, checklist)."),
        new(AiFeatureId.SuggestBullets, "Suggest bullets", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Suggests bullet points for a card title."),
        new(AiFeatureId.Translate, "Translate AR↔EN", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Translates a card between Arabic and English."),
        new(AiFeatureId.AutoTitle, "Auto-title", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Writes a short title for a card."),
        new(AiFeatureId.CodeCompletion, "Code completion (FIM)", AiModelSlot.Coder, AiModelTier.Tiny, AiFeatureToggle.None, true, null, "Fills code in at the caret with a fill-in-the-middle coder model."),
        new(AiFeatureId.AutoTag, "Auto-tag", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, "keyword matching", "Tags a card as Task, Decision, Risk, Idea or Reference."),
        new(AiFeatureId.MindMap, "Prompt to mind map", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.SmartText, true, null, "Turns a prompt into connected cards."),
        new(AiFeatureId.BranchReply, "Branch conversation", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.None, true, null, "Continues a thread of connected cards."),
        new(AiFeatureId.ScratchpadToCode, "Scratchpad to code", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.None, true, null, "Turns selected cards into code or a coding-agent prompt."),
        new(AiFeatureId.WebSummary, "Web search summary", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.None, true, "a list of the top results", "Summarizes web search results."),
        new(AiFeatureId.Transcribe, "Transcribe audio", AiModelSlot.Speech, AiModelTier.Tiny, AiFeatureToggle.VoiceTranscription, true, null, "Turns a voice note into text."),
        new(AiFeatureId.LiveDictation, "Live dictation", AiModelSlot.Speech, AiModelTier.Tiny, AiFeatureToggle.VoiceTranscription, true, null, "Types what you say as you speak."),
        new(AiFeatureId.TimestampedTranscript, "Timestamped transcript and subtitles", AiModelSlot.Speech, AiModelTier.Tiny, AiFeatureToggle.VoiceTranscription, true, null, "Transcript synced to the audio, with SRT/VTT export."),
        new(AiFeatureId.TextToSpeech, "Read aloud (TTS)", AiModelSlot.SpeechSynthesis, AiModelTier.Tiny, AiFeatureToggle.None, true, null, "Speaks a card's text into an audio card."),
        new(AiFeatureId.WordAlignment, "Word highlighting", AiModelSlot.None, AiModelTier.Tiny, AiFeatureToggle.None, true, "even word timing", "Highlights each word of a script as the audio plays."),
        new(AiFeatureId.ImageOcr, "Read text in images (OCR)", AiModelSlot.LineOcr, AiModelTier.Tiny, AiFeatureToggle.ImageOcr, true, null, "Reads Arabic and English text lines in an image."),
        new(AiFeatureId.HybridSearch, "Search by meaning", AiModelSlot.Embedding, AiModelTier.Tiny, AiFeatureToggle.LocalSearch, false, "keyword search only", "Finds cards by meaning as well as by words, across all pads."),
        new(AiFeatureId.RelatedCards, "Related cards", AiModelSlot.Embedding, AiModelTier.Tiny, AiFeatureToggle.LocalSearch, true, null, "Finds the cards closest in meaning to a card or a text."),
        new(AiFeatureId.CleanAudio, "Clean audio", AiModelSlot.Denoise, AiModelTier.Tiny, AiFeatureToggle.None, false, "the built-in spectral denoiser", "Removes background noise from a voice note."),
        new(AiFeatureId.BatchEnrichment, "Background text extraction", AiModelSlot.None, AiModelTier.Tiny, AiFeatureToggle.BatchEnrichment, true, null, "Extracts text from dropped images and audio in the background."),
        new(AiFeatureId.AskMaswadda, "Ask Maswadda", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.None, true, null, "Answers questions and plans board commands in plain language."),
        new(AiFeatureId.CodeChecker, "Code checker", AiModelSlot.Chat, AiModelTier.Tiny, AiFeatureToggle.None, false, "rule-based checks", "Explains, diagnoses and validates a coding task, and drafts snippets (Checker panel)."),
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
        AiModelSlot.Chat => "chat",
        AiModelSlot.Coder => "fill-in-the-middle coder",
        AiModelSlot.Embedding => "text embedding",
        AiModelSlot.Speech => "speech recognition (Whisper)",
        AiModelSlot.LineOcr => "line OCR (CRNN)",
        AiModelSlot.Denoise => "RNNoise denoising",
        AiModelSlot.SpeechSynthesis => "text-to-speech",
        _ => "AI"
    };
}
