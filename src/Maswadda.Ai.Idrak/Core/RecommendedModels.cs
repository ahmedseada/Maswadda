using Maswadda.Application.Ai;
using Maswadda.Application.Models;

namespace Maswadda.Ai.Idrak;

/// <summary>One curated model: where it comes from, its size, and the slot it serves.</summary>
/// <param name="Repository">A Hugging Face repository ("owner/name"), or null for a model that is linked, not downloaded.</param>
/// <param name="File">The one GGUF file of the repository, or null for the whole model.</param>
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
    string? ManualInstallNote = null,
    string? File = null)
{
    public string Source => Repository is null ? "local folder" : $"Hugging Face: {Repository}";

    public string SourceUrl => Repository is null ? string.Empty : $"https://huggingface.co/{Repository}";

    public bool CanDownload => Repository is not null;

    /// <summary>What <see cref="IdrakModelDownloader"/> is asked for: "owner/name" or "owner/name/file.gguf".</summary>
    public string? DownloadId => File is null ? Repository : $"{Repository}/{File}";

    /// <summary>What the locator calls it once it is here.</summary>
    public string? InstalledName => File is null ? Repository : Path.GetFileNameWithoutExtension(File);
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

    /// <summary>
    /// More chat models, from tiny to very large. Read on huggingface.co on 27 December 2026 without signing in: size, licence and
    /// kind of model. Each kind is one Idrak runs, and Idrak's own reader of chat templates shows the tools in its template and
    /// reads a call back (docs/MASWADDA-AI-FEATURES.md, M1).
    /// </summary>
    public static IReadOnlyList<RecommendedModel> MoreChat { get; } =
    [
        More("qwen3-0.6b-q4", "Qwen3-0.6B", "unsloth/Qwen3-0.6B-GGUF", "Qwen3-0.6B-Q4_K_M.gguf", 396_705_472, 596_049_920, "Apache-2.0", "Tiny and very fast, for short requests"),
        More("qwen3.5-0.8b-q4", "Qwen3.5-0.8B", "unsloth/Qwen3.5-0.8B-GGUF", "Qwen3.5-0.8B-Q4_K_M.gguf", 532_517_120, 752_393_024, "Apache-2.0", "Tiny and very fast, for short requests"),
        More("llama-3.2-1b-q4", "Llama 3.2 1B", "bartowski/Llama-3.2-1B-Instruct-GGUF", "Llama-3.2-1B-Instruct-Q4_K_M.gguf", 807_694_464, 1_235_814_400, "Llama 3.2 Community", "Tiny, for short English chats"),
        More("qwen3-1.7b-q4", "Qwen3-1.7B", "unsloth/Qwen3-1.7B-GGUF", "Qwen3-1.7B-Q4_K_M.gguf", 1_107_409_472, 1_720_574_976, "Apache-2.0", "Fast chats and simple changes"),
        More("qwen3.5-2b-q4", "Qwen3.5-2B", "unsloth/Qwen3.5-2B-GGUF", "Qwen3.5-2B-Q4_K_M.gguf", 1_280_835_840, 1_881_825_088, "Apache-2.0", "Fast chats in many languages"),
        More("llama-3.2-3b-q4", "Llama 3.2 3B", "bartowski/Llama-3.2-3B-Instruct-GGUF", "Llama-3.2-3B-Instruct-Q4_K_M.gguf", 2_019_377_696, 3_212_749_824, "Llama 3.2 Community", "Chats and summaries, best in English"),
        More("qwen3-4b-q4", "Qwen3-4B", "Qwen/Qwen3-4B-GGUF", "Qwen3-4B-Q4_K_M.gguf", 2_497_280_256, 4_022_468_096, "Apache-2.0", "Chats and writing, can reason first"),
        More("qwen3-4b-2507-q4", "Qwen3-4B 2507", "unsloth/Qwen3-4B-Instruct-2507-GGUF", "Qwen3-4B-Instruct-2507-Q4_K_M.gguf", 2_497_281_120, 4_022_468_096, "Apache-2.0", "Chats and writing, always answers at once"),
        More("qwen3.5-4b-q4", "Qwen3.5-4B", "unsloth/Qwen3.5-4B-GGUF", "Qwen3.5-4B-Q4_K_M.gguf", 2_740_937_888, 4_205_751_296, "Apache-2.0", "Chats and writing in many languages"),
        More("qwen2.5-7b-q4", "Qwen2.5-7B", "bartowski/Qwen2.5-7B-Instruct-GGUF", "Qwen2.5-7B-Instruct-Q4_K_M.gguf", 4_683_074_240, 7_615_616_512, "Apache-2.0", "Chats and writing in many languages"),
        More("llama-3.1-8b-q4", "Llama 3.1 8B", "bartowski/Meta-Llama-3.1-8B-Instruct-GGUF", "Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf", 4_920_739_232, 8_030_261_248, "Llama 3.1 Community", "Chats and long texts, best in English"),
        More("qwen3-8b-q4", "Qwen3-8B", "Qwen/Qwen3-8B-GGUF", "Qwen3-8B-Q4_K_M.gguf", 5_027_783_488, 8_190_735_360, "Apache-2.0", "Good writing and careful changes, can reason first"),
        More("qwen3.5-9b-q4", "Qwen3.5-9B", "unsloth/Qwen3.5-9B-GGUF", "Qwen3.5-9B-Q4_K_M.gguf", 5_680_522_464, 8_953_803_264, "Apache-2.0", "Good writing in many languages"),
        More("qwen3-14b-q4", "Qwen3-14B", "Qwen/Qwen3-14B-GGUF", "Qwen3-14B-Q4_K_M.gguf", 9_001_752_960, 14_768_307_200, "Apache-2.0", "Better writing and harder questions"),
        More("qwen3.6-27b-q4", "Qwen3.6-27B", "unsloth/Qwen3.6-27B-GGUF", "Qwen3.6-27B-Q4_K_M.gguf", 16_817_244_384, 26_895_998_464, "Apache-2.0", "Strong writing and code"),
        More("qwen3-30b-a3b-2507-q4", "Qwen3-30B-A3B 2507", "unsloth/Qwen3-30B-A3B-Instruct-2507-GGUF", "Qwen3-30B-A3B-Instruct-2507-Q4_K_M.gguf", 18_556_686_752, 30_532_122_624, "Apache-2.0", "Strong answers, quick for its size"),
        More("qwen3-32b-q4", "Qwen3-32B", "Qwen/Qwen3-32B-GGUF", "Qwen3-32B-Q4_K_M.gguf", 19_762_149_024, 32_762_123_264, "Apache-2.0", "Strong writing and hard questions"),
        More("qwen3.6-35b-a3b-q4", "Qwen3.6-35B-A3B", "unsloth/Qwen3.6-35B-A3B-GGUF", "Qwen3.6-35B-A3B-UD-Q4_K_M.gguf", 22_134_528_992, 34_660_610_688, "Apache-2.0", "Strong writing and code, quick for its size"),
        More("llama-3.3-70b-q4", "Llama 3.3 70B", "bartowski/Llama-3.3-70B-Instruct-GGUF", "Llama-3.3-70B-Instruct-Q4_K_M.gguf", 42_520_398_816, 70_553_706_496, "Llama 3.3 Community", "Very strong answers, best in English"),
        More("llama-3.2-1b", "Llama 3.2 1B", "unsloth/Llama-3.2-1B-Instruct", null, 2_488_915_611, 1_235_814_400, "Llama 3.2 Community", "Tiny, for short English chats"),
        More("llama-3.2-3b", "Llama 3.2 3B", "unsloth/Llama-3.2-3B-Instruct", null, 6_442_819_961, 3_212_749_824, "Llama 3.2 Community", "Chats and summaries, best in English"),
        More("qwen3-4b", "Qwen3-4B", "Qwen/Qwen3-4B", null, 8_060_896_856, 4_022_468_096, "Apache-2.0", "Chats and writing, can reason first"),
        More("mistral-7b-v0.3", "Mistral 7B v0.3", "mistralai/Mistral-7B-Instruct-v0.3", null, 14_498_795_835, 7_248_023_552, "Apache-2.0", "Chats, best in English"),
        More("llama-3.1-8b", "Llama 3.1 8B", "unsloth/Meta-Llama-3.1-8B-Instruct", null, 16_077_847_388, 8_030_261_248, "Llama 3.1 Community", "Chats and long texts, best in English"),
        More("toolace-2-8b", "ToolACE 2 8B", "Team-ACE/ToolACE-2-Llama-3.1-8B", null, 16_077_847_464, 8_030_261_248, "Apache-2.0", "Llama 3.1 trained further for functions"),
        More("falcon3-10b", "Falcon3 10B", "tiiuae/Falcon3-10B-Instruct", null, 20_621_526_654, 10_305_653_760, "Falcon LLM licence", "Chats and science questions"),
        More("mistral-nemo-12b", "Mistral Nemo 12B", "mistralai/Mistral-Nemo-Instruct-2407", null, 24_510_683_806, 12_247_782_400, "Apache-2.0", "Chats and long texts in many languages"),
        More("qwen3-14b", "Qwen3-14B", "Qwen/Qwen3-14B", null, 29_552_584_193, 14_768_307_200, "Apache-2.0", "Better writing and harder questions"),
        More("hermes-4-14b", "Hermes 4 14B", "NousResearch/Hermes-4-14B", null, 29_552_585_905, 14_768_307_200, "Apache-2.0", "Qwen3-14B trained further, also for functions"),
        More("mistral-small-24b", "Mistral Small 24B", "mistralai/Mistral-Small-24B-Instruct-2501", null, 47_162_190_900, 23_572_403_200, "Apache-2.0", "Strong chats in many languages"),
        More("qwen3-30b-a3b-2507", "Qwen3-30B-A3B 2507", "Qwen/Qwen3-30B-A3B-Instruct-2507", null, 61_084_157_319, 30_532_122_624, "Apache-2.0", "Strong answers, quick for its size"),
        More("qwen3-32b", "Qwen3-32B", "Qwen/Qwen3-32B", null, 65_540_268_929, 32_762_123_264, "Apache-2.0", "Strong writing and hard questions"),
        More("llama-3.3-70b", "Llama 3.3 70B", "unsloth/Llama-3.3-70B-Instruct", null, 141_124_829_096, 70_553_706_496, "Llama 3.3 Community", "Very strong answers, best in English"),
        More("qwen3-235b-a22b-2507", "Qwen3-235B-A22B 2507", "Qwen/Qwen3-235B-A22B-Instruct-2507", null, 470_211_089_152, 235_093_634_560, "Apache-2.0", "The strongest here, for workstations and servers"),
    ];

    /// <summary>Every chat model that can be downloaded.</summary>
    public static IEnumerable<RecommendedModel> ChatModels => All.Where(m => m is { Slot: AiModelSlot.Chat, CanDownload: true }).Concat(MoreChat);

    private static RecommendedModel More(string key, string name, string repository, string? file, long bytes, long parameters, string license, string goodAt) =>
        new(key, AiModelSlot.Chat, name, repository, bytes, parameters, license, goodAt, false, File: file);

    /// <summary>The entry with <paramref name="key"/>, or null.</summary>
    public static RecommendedModel? Find(string key) =>
        All.Concat(MoreChat).FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The model to suggest when <paramref name="slot"/> has none: the starter one.</summary>
    public static RecommendedModel? StarterFor(AiModelSlot slot) =>
        All.Where(m => m.Slot == (ModelRoles.FollowsChat(slot) ? AiModelSlot.Chat : slot)).OrderByDescending(m => m.InRecommendedSet).FirstOrDefault();

    /// <summary>The Hugging Face repository of a discovered model's name ("owner/name"), for matching a recommendation.</summary>
    public static RecommendedModel? Match(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return All.Concat(MoreChat).FirstOrDefault(m => m.InstalledName is not null && string.Equals(m.InstalledName, model.Name, StringComparison.OrdinalIgnoreCase))
            ?? (model.Role switch
            {
                IdrakModelRole.LineOcrCrnn => Find("qari-crnn-v3.1"),
                IdrakModelRole.Denoiser => Find("rnnoise"),
                _ => null
            });
    }
}
