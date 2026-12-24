using Maswadda.Application.Ai;
using Maswadda.Application.Models;

namespace Maswadda.Ai.Idrak;

/// <summary>One curated model: where it comes from, its size, and the slot it serves.</summary>
/// <param name="Repository">A Hugging Face repository ("owner/name"), or null for a model that is linked, not downloaded.</param>
/// <param name="InRecommendedSet">Part of the starter set ("Download the starter models").</param>
public sealed record RecommendedModel(
    string Key,
    AiModelSlot Slot,
    string DisplayName,
    string? Repository,
    long ApproxDownloadBytes,
    long Parameters,
    string License,
    string Purpose,
    bool InRecommendedSet,
    string? ManualInstallNote = null)
{
    public string Source => Repository is null ? "local folder" : $"Hugging Face: {Repository}";

    public string SourceUrl => Repository is null ? string.Empty : $"https://huggingface.co/{Repository}";

    public bool CanDownload => Repository is not null;
}

/// <summary>
/// Maswadda's curated models per slot: small ones that make a starter set (about 3.3 GB), and larger ones to choose from.
/// </summary>
public static class RecommendedModels
{
    public static IReadOnlyList<RecommendedModel> All { get; } =
    [
        new("qwen3-0.6b", AiModelSlot.Chat, "Qwen3-0.6B", "Qwen/Qwen3-0.6B", 1_510_000_000, 600_000_000, "Apache-2.0",
            "Summaries, rewrite, translation, titles, bullets, mind maps, coding prompts", true),
        new("qwen2.5-coder-0.5b", AiModelSlot.Coder, "Qwen2.5-Coder-0.5B", "Qwen/Qwen2.5-Coder-0.5B", 1_000_000_000, 494_000_000, "Apache-2.0",
            "Code completion (fill-in-the-middle)", true),
        new("minilm-l12-multilingual", AiModelSlot.Embedding, "paraphrase-multilingual-MiniLM-L12-v2",
            "sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2", 480_000_000, 118_000_000, "Apache-2.0",
            "Search by meaning (Arabic and English)", true),
        new("whisper-base", AiModelSlot.Speech, "whisper-base", "openai/whisper-base", 295_000_000, 74_000_000, "MIT",
            "Transcription, live dictation, subtitles", true),
        new("whisper-tiny", AiModelSlot.Speech, "whisper-tiny", "openai/whisper-tiny", 155_000_000, 39_000_000, "MIT",
            "Faster, less accurate transcription", false),
        new("mms-tts-ara", AiModelSlot.SpeechSynthesis, "MMS voice, Arabic", "facebook/mms-tts-ara", 145_000_000, 36_000_000, "CC-BY-NC 4.0 (non-commercial use only)",
            "Read aloud in Arabic", false),
        new("mms-tts-eng", AiModelSlot.SpeechSynthesis, "MMS voice, English", "facebook/mms-tts-eng", 145_000_000, 36_000_000, "CC-BY-NC 4.0 (non-commercial use only)",
            "Read aloud in English", false),
        new("qari-crnn-v3.1", AiModelSlot.LineOcr, "Qari CRNN v3.1 (Arabic + Latin line OCR)", null, 3_300_000, 800_000, "Qari project",
            "Reading text lines in images", true,
            "Link the crnn-v3.1 folder of a Qari release (it holds config.json and model.safetensors) with \"Link folder…\"."),
        new("rnnoise", AiModelSlot.Denoise, "RNNoise weights (.rnnn)", null, 100_000, 90_000, "BSD-3-Clause (xiph)",
            "Clean audio with RNNoise instead of the spectral denoiser", false,
            "Copy rnnoise.rnnn (from an Idrak checkout: tests/Idrak.Tests/data/audio/rnnoise) into Idrak's cache rnnoise folder, or link the file with \"Link folder…\"."),

        new("qwen3-1.7b", AiModelSlot.Chat, "Qwen3-1.7B", "Qwen/Qwen3-1.7B", 4_060_000_000, 1_700_000_000, "Apache-2.0",
            "Better summaries, rewrite and translation", false),
        new("qwen2.5-coder-1.5b", AiModelSlot.Coder, "Qwen2.5-Coder-1.5B", "Qwen/Qwen2.5-Coder-1.5B", 3_090_000_000, 1_540_000_000, "Apache-2.0",
            "Better code completion", false),
        new("whisper-small", AiModelSlot.Speech, "whisper-small", "openai/whisper-small", 967_000_000, 244_000_000, "MIT",
            "More accurate transcription", false),

        new("qwen3-8b", AiModelSlot.Chat, "Qwen3-8B", "Qwen/Qwen3-8B", 16_400_000_000, 8_200_000_000, "Apache-2.0",
            "Best text quality", false),
        new("qwen2.5-coder-7b", AiModelSlot.Coder, "Qwen2.5-Coder-7B", "Qwen/Qwen2.5-Coder-7B", 15_200_000_000, 7_600_000_000, "Apache-2.0",
            "Best code completion", false),
    ];

    /// <summary>The entry with <paramref name="key"/>, or null.</summary>
    public static RecommendedModel? Find(string key) =>
        All.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The model to suggest when <paramref name="slot"/> has none: the starter one.</summary>
    public static RecommendedModel? StarterFor(AiModelSlot slot) =>
        All.Where(m => m.Slot == (slot == AiModelSlot.CodeHelp ? AiModelSlot.Chat : slot)).OrderByDescending(m => m.InRecommendedSet).FirstOrDefault();

    /// <summary>The Hugging Face repository of a discovered model's name ("owner/name"), for matching a recommendation.</summary>
    public static RecommendedModel? Match(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return All.FirstOrDefault(m => m.Repository is not null && string.Equals(m.Repository, model.Name, StringComparison.OrdinalIgnoreCase))
            ?? (model.Role switch
            {
                IdrakModelRole.LineOcrCrnn => Find("qari-crnn-v3.1"),
                IdrakModelRole.Denoiser => Find("rnnoise"),
                _ => null
            });
    }
}
