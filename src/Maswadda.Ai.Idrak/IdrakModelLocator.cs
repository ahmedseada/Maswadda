using System.Text.Json.Nodes;
using Idrak.Data;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>Functional role detected for a locally installed Idrak model.</summary>
public enum IdrakModelRole
{
    Chat = 0,
    Coding = 1,
    FillInMiddle = 2,
    VisionOcr = 3,
    SpeechWhisper = 4,
    Embedding = 5,
    Seq2Seq = 6,
    SpeechVits = 7,
    LineOcrCrnn = 8,
    VisionDetector = 9,
    VisionSegmenter = 10,
    ImageClassifier = 11,
    SpeechCtc = 12
}

/// <summary>Metadata describing a discovered local model folder or GGUF file.</summary>
public sealed record DiscoveredIdrakModel(
    string Name,
    string Path,
    IdrakModelRole Role,
    string? Architecture,
    bool IsGguf);

/// <summary>
/// Discovers local Idrak models under <see cref="ISettingsService.Current"/>'s
/// <c>IdrakModelsDirectory</c> (defaulting to <c>%LocalAppData%\Maswadda\Models\Idrak</c>)
/// and resolves the best installed model for Chat, FIM, Coding, VLM OCR, Whisper, and Embeddings.
/// </summary>
public sealed class IdrakModelLocator
{
    private static readonly HashSet<string> VlmArchitectures = new(StringComparer.OrdinalIgnoreCase)
    {
        "Gemma3ForConditionalGeneration",
        "Qwen2_5_VLForConditionalGeneration",
        "Qwen2VLForConditionalGeneration",
        "LlavaForConditionalGeneration",
        "IdrakVisionForConditionalGeneration"
    };

    private static readonly HashSet<string> EncoderArchitectures = new(StringComparer.OrdinalIgnoreCase)
    {
        "BertModel",
        "BertForMaskedLM",
        "BertForSequenceClassification"
    };

    private static readonly HashSet<string> CausalLmArchitectures = new(StringComparer.OrdinalIgnoreCase)
    {
        "Qwen2ForCausalLM",
        "Qwen3ForCausalLM",
        "Qwen2MoeForCausalLM",
        "Qwen3MoeForCausalLM",
        "LlamaForCausalLM",
        "MistralForCausalLM",
        "MixtralForCausalLM",
        "GemmaForCausalLM",
        "Gemma2ForCausalLM",
        "Gemma3ForCausalLM"
    };

    private readonly ISettingsService _settingsService;
    private readonly ILogger<IdrakModelLocator> _logger;

    public IdrakModelLocator(ISettingsService settingsService, ILogger<IdrakModelLocator> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Default local root directory when <c>IdrakModelsDirectory</c> is not set.</summary>
    public static string DefaultModelsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Maswadda",
        "Models",
        "Idrak");

    /// <summary>Resolves the configured models root directory (without throwing if absent).</summary>
    public string GetModelsRootDirectory()
    {
        string? configured = _settingsService.Current.IdrakModelsDirectory;
        return string.IsNullOrWhiteSpace(configured)
            ? DefaultModelsDirectory
            : Path.GetFullPath(configured.Trim());
    }

    /// <summary>Returns the download cache folder inside the active models directory.</summary>
    public string GetDownloadsCacheDirectory() => Path.Combine(GetModelsRootDirectory(), "downloads");

    /// <summary>Discovers all complete model folders and GGUF files in the configured models directory.</summary>
    public IReadOnlyList<DiscoveredIdrakModel> DiscoverInstalledModels()
    {
        string root = GetModelsRootDirectory();
        if (!Directory.Exists(root))
        {
            return [];
        }

        var discovered = new List<DiscoveredIdrakModel>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ScanDirectory(root, root, depth: 0, maxDepth: 6, discovered, seenPaths);

        return discovered
            .OrderBy(m => m.Role)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Finds the best installed model for general chat / summarization / rewrite.</summary>
    public DiscoveredIdrakModel? FindChatModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return FindBound(all, ModelSlotBindings.Chat)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Chat)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Coding)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.FillInMiddle)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.VisionOcr);
    }

    /// <summary>Finds the best installed model for Fill-in-the-Middle autocomplete.</summary>
    public DiscoveredIdrakModel? FindFimModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return FindBound(all, ModelSlotBindings.Coder)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.FillInMiddle)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Coding)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Chat);
    }

    /// <summary>Finds the best installed model for coding tasks (e.g., Qwen Coder).</summary>
    public DiscoveredIdrakModel? FindCodingModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return FindBound(all, ModelSlotBindings.Coder)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Coding)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.FillInMiddle)
            ?? all.FirstOrDefault(m => m.Role == IdrakModelRole.Chat);
    }

    /// <summary>Finds the best installed Vision-Language model (Gemma3 / Qwen2.5-VL).</summary>
    public DiscoveredIdrakModel? FindVisionModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return FindBound(all, ModelSlotBindings.Vision) ?? all
            .Where(m => m.Role == IdrakModelRole.VisionOcr)
            .OrderByDescending(m => m.Name.Contains("gemma", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("qwen", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    /// <summary>Finds the best installed Whisper speech recognition model (preferring Arabic-capable tiny/small models).</summary>
    public DiscoveredIdrakModel? FindWhisperModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return FindBound(all, ModelSlotBindings.Speech) ?? all
            .Where(m => m.Role == IdrakModelRole.SpeechWhisper)
            .OrderByDescending(m => m.Name.Contains("arabic", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("whisper-ar", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m.Name.Contains("tiny", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    /// <summary>Finds an installed BERT / sequence-encoder embedding model.</summary>
    public DiscoveredIdrakModel? FindEmbeddingModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return all.FirstOrDefault(m => m.Role == IdrakModelRole.Embedding);
    }

    /// <summary>Finds an installed T5 / mT5 encoder-decoder model for translation or condensing (L1.03).</summary>
    public DiscoveredIdrakModel? FindSeq2SeqModel()
    {
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        return all.FirstOrDefault(m => m.Role == IdrakModelRole.Seq2Seq);
    }

    /// <summary>
    /// The largest weights (on disk) a Level 2 workflow will load: about a 1B-parameter model in bfloat16, or a quantized
    /// model of similar size, so every Level 2 feature runs on a CPU-only 8 GB laptop.
    /// </summary>
    public const long TinyModelMaxBytes = 2_400L * 1024 * 1024;

    private static readonly string[] WeightFilePatterns = ["*.safetensors", "*.gguf", "*.bin", "*.pt", "*.onnx"];

    /// <summary>The bytes of <paramref name="model"/>'s weight files (0 when none are found, e.g. a synthetic test model).</summary>
    public static long EstimateWeightBytes(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        try
        {
            if (model.IsGguf || File.Exists(model.Path))
            {
                return File.Exists(model.Path) ? new FileInfo(model.Path).Length : 0;
            }

            if (!Directory.Exists(model.Path))
            {
                return 0;
            }

            long total = 0;
            foreach (string pattern in WeightFilePatterns)
            {
                foreach (string file in Directory.EnumerateFiles(model.Path, pattern, SearchOption.AllDirectories))
                {
                    total += new FileInfo(file).Length;
                }
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The smallest installed model of the first of <paramref name="roles"/> that has one within
    /// <see cref="TinyModelMaxBytes"/>; null when only larger models (or none) are installed. Level 2 workflows use this
    /// so they default to tiny, CPU-friendly models and never pick a large one.
    /// </summary>
    public DiscoveredIdrakModel? FindTinyModel(params IdrakModelRole[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        foreach (IdrakModelRole role in roles)
        {
            DiscoveredIdrakModel? smallest = all
                .Where(m => m.Role == role)
                .Select(m => (Model: m, Bytes: EstimateWeightBytes(m)))
                .Where(x => x.Bytes <= TinyModelMaxBytes)
                .OrderBy(x => x.Bytes)
                .ThenBy(x => x.Model.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Model)
                .FirstOrDefault();
            if (smallest is not null)
            {
                return smallest;
            }
        }

        return null;
    }

    /// <summary>The smallest tiny chat-capable text model (chat, then coder, then FIM) for Level 2 graph and branch workflows (L2.01–L2.03).</summary>
    public DiscoveredIdrakModel? FindTinyChatModel() =>
        FindBound(DiscoverInstalledModels(), ModelSlotBindings.Chat)
        ?? FindTinyModel(IdrakModelRole.Chat, IdrakModelRole.Coding, IdrakModelRole.FillInMiddle);

    /// <summary>The smallest tiny Whisper model (tiny/base) for Level 2 dictation, scrubbing and subtitles (L2.14, L2.16, L2.17).</summary>
    public DiscoveredIdrakModel? FindTinyWhisperModel() =>
        FindBound(DiscoverInstalledModels(), ModelSlotBindings.Speech) ?? FindTinyModel(IdrakModelRole.SpeechWhisper);

    /// <summary>The smallest tiny vision-language model (e.g. a 256M–500M VLM), used only as a line-reading fallback (L2.04).</summary>
    public DiscoveredIdrakModel? FindTinyVisionModel() =>
        FindBound(DiscoverInstalledModels(), ModelSlotBindings.Vision) ?? FindTinyModel(IdrakModelRole.VisionOcr);

    /// <summary>Finds the smallest installed VITS neural Text-to-Speech model (L2.18).</summary>
    public DiscoveredIdrakModel? FindVitsModel() => FindTinyModel(IdrakModelRole.SpeechVits);

    /// <summary>Finds the smallest installed CRNN line-recognition OCR model (L2.04).</summary>
    public DiscoveredIdrakModel? FindCrnnModel() => FindTinyModel(IdrakModelRole.LineOcrCrnn);

    /// <summary>Finds the smallest installed object detection model for UI region splitting (L2.07).</summary>
    public DiscoveredIdrakModel? FindDetectorModel() => FindTinyModel(IdrakModelRole.VisionDetector);

    /// <summary>Finds the smallest installed pixel segmentation model for subject cutouts (L2.08).</summary>
    public DiscoveredIdrakModel? FindSegmenterModel() => FindTinyModel(IdrakModelRole.VisionSegmenter);

    /// <summary>Finds the smallest installed region/image classification model (L2.09).</summary>
    public DiscoveredIdrakModel? FindClassifierModel() => FindTinyModel(IdrakModelRole.ImageClassifier);

    /// <summary>Finds the smallest installed IdrakAudio CTC speech model for forced alignment (L2.19).</summary>
    public DiscoveredIdrakModel? FindCtcSpeechModel() => FindTinyModel(IdrakModelRole.SpeechCtc);

    /// <summary>
    /// Finds a smaller compatible draft model for speculative decoding alongside <paramref name="target"/> (L1.02).
    /// </summary>
    public DiscoveredIdrakModel? FindDraftModelFor(DiscoveredIdrakModel target, string? preferredDraftName = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        IReadOnlyList<DiscoveredIdrakModel> all = DiscoverInstalledModels();
        var candidates = all
            .Where(m => !string.Equals(m.Path, target.Path, StringComparison.OrdinalIgnoreCase)
                        && m.Role is IdrakModelRole.Chat or IdrakModelRole.Coding or IdrakModelRole.FillInMiddle)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredDraftName))
        {
            DiscoveredIdrakModel? explicitMatch = candidates.FirstOrDefault(m =>
                m.Name.Contains(preferredDraftName.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.Path, preferredDraftName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (explicitMatch is not null)
            {
                return explicitMatch;
            }
        }

        // Prefer tiny 0.5B / 1.5B / 1B models sharing the target's architecture or family name prefix.
        string familyToken = ExtractFamilyToken(target.Name);
        return candidates
            .OrderByDescending(m => !string.IsNullOrEmpty(familyToken) && m.Name.Contains(familyToken, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m.Name.Contains("0.5b", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("1.5b", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("1b", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("mini", StringComparison.OrdinalIgnoreCase)
                                    || m.Name.Contains("tiny", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    /// <summary>Reads <c>max_position_embeddings</c> from config.json when available, defaulting to 4096.</summary>
    public static int ReadMaxPositions(DiscoveredIdrakModel model, int fallback = 4096)
    {
        if (model.IsGguf || string.IsNullOrWhiteSpace(model.Path) || !Directory.Exists(model.Path))
        {
            return fallback;
        }

        try
        {
            string configPath = Path.Combine(model.Path, "config.json");
            if (!File.Exists(configPath))
            {
                return fallback;
            }

            if (JsonNode.Parse(File.ReadAllText(configPath)) is JsonObject json)
            {
                int? maxPos = (int?)json["max_position_embeddings"] ?? (int?)json["n_positions"];
                if (maxPos is > 128 and <= 1_048_576)
                {
                    return maxPos.Value;
                }
            }
        }
        catch
        {
            // Safe fallback.
        }

        return fallback;
    }

    /// <summary>
    /// The installed model the user bound to <paramref name="slot"/> (the model arena's "Use this model",
    /// <see cref="AppSettings.AiSlotModels"/>); null when the slot is automatic or the bound model is gone.
    /// </summary>
    // WAVE2-MERGE: (N model-arena) move this override into E1's tier policy Resolve(slot) so every adapter honours it.
    public DiscoveredIdrakModel? FindBound(IReadOnlyList<DiscoveredIdrakModel> installed, string slot)
    {
        ArgumentNullException.ThrowIfNull(installed);
        string? bound = ModelSlotBindings.TryGetPath(_settingsService.Current, slot);
        return bound is null ? null : installed.FirstOrDefault(m => ModelSlotBindings.SamePath(m.Path, bound));
    }

    private static string ExtractFamilyToken(string name)
    {
        string leaf = name.Contains('/') ? name.Split('/')[^1] : name;
        int dash = leaf.IndexOfAny(['-', '_']);
        return dash > 0 ? leaf[..dash] : leaf;
    }

    private void ScanDirectory(
        string root,
        string current,
        int depth,
        int maxDepth,
        List<DiscoveredIdrakModel> results,
        HashSet<string> seenPaths)
    {
        if (depth > maxDepth)
        {
            return;
        }

        string dirName = Path.GetFileName(current);
        if (depth > 0 && (dirName.StartsWith('.') || dirName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        try
        {
            string configPath = Path.Combine(current, "config.json");
            if (File.Exists(configPath) && IsCompletedFolder(current))
            {
                if (TryInspectModelFolder(root, current, configPath, out DiscoveredIdrakModel? folderModel)
                    && folderModel is not null
                    && seenPaths.Add(folderModel.Path))
                {
                    results.Add(folderModel);
                }

                // A model folder is a leaf unit; do not recurse inside it.
                return;
            }

            foreach (string gguf in Directory.EnumerateFiles(current, "*.gguf", SearchOption.TopDirectoryOnly))
            {
                if (gguf.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fullGguf = Path.GetFullPath(gguf);
                if (seenPaths.Add(fullGguf))
                {
                    string name = Path.GetFileNameWithoutExtension(fullGguf);
                    IdrakModelRole role = ClassifyByName(name);
                    results.Add(new DiscoveredIdrakModel(name, fullGguf, role, "gguf", IsGguf: true));
                }
            }

            foreach (string sub in Directory.EnumerateDirectories(current))
            {
                ScanDirectory(root, sub, depth + 1, maxDepth, results, seenPaths);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _logger.LogDebug(ex, "Skipping inaccessible model scan directory {Directory}.", current);
        }
    }

    private static bool IsCompletedFolder(string folder)
    {
        try
        {
            if (File.Exists(Path.Combine(folder, HuggingFaceModels.PullMarker)))
            {
                return false;
            }

            bool hasWeights = Directory.EnumerateFiles(folder, "*.safetensors", SearchOption.TopDirectoryOnly).Any()
                || Directory.EnumerateFiles(folder, "*.bin", SearchOption.TopDirectoryOnly).Any()
                || Directory.EnumerateFiles(folder, "*.pth", SearchOption.TopDirectoryOnly).Any()
                || Directory.EnumerateFiles(folder, "*.pt", SearchOption.TopDirectoryOnly).Any();

            if (!hasWeights)
            {
                return false;
            }

            return !Directory.EnumerateFiles(folder, "*.part", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    private bool TryInspectModelFolder(
        string root,
        string folder,
        string configPath,
        out DiscoveredIdrakModel? model)
    {
        model = null;
        try
        {
            JsonObject? config = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            if (config is null)
            {
                return false;
            }

            string? arch = (string?)config["architectures"]?[0] ?? (string?)config["architecture"];
            bool hasVisionConfig = config["vision_config"] is JsonObject;
            string displayName = DeriveModelName(root, folder);
            IdrakModelRole role = ClassifyModel(displayName, arch, hasVisionConfig);

            model = new DiscoveredIdrakModel(displayName, Path.GetFullPath(folder), role, arch, IsGguf: false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to inspect config.json in {Folder}.", folder);
            return false;
        }
    }

    private static string DeriveModelName(string root, string folder)
    {
        string relative = Path.GetRelativePath(root, folder).Replace('\\', '/');
        // Collapse cache paths like downloads/huggingface/models/<owner>/<name>/<commit> -> <owner>/<name>
        const string hfPrefix = "downloads/huggingface/models/";
        int idx = relative.IndexOf(hfPrefix, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string rest = relative[(idx + hfPrefix.Length)..];
            string[] parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return $"{parts[0]}/{parts[1]}";
            }
        }

        return relative == "." ? Path.GetFileName(folder) : relative;
    }

    private static IdrakModelRole ClassifyModel(string name, string? arch, bool hasVisionConfig)
    {
        if (string.Equals(arch, "T5ForConditionalGeneration", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arch, "MT5ForConditionalGeneration", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.Seq2Seq;
        }

        if (string.Equals(arch, "WhisperForConditionalGeneration", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.SpeechWhisper;
        }

        if (string.Equals(arch, "VitsModel", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arch, "Vits", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.SpeechVits;
        }

        // Idrak.Vision.Plugins' CRNN line recognizer (CrnnPlugin.Architecture).
        if (string.Equals(arch, "CrnnForLineRecognition", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.LineOcrCrnn;
        }

        if (string.Equals(arch, "DetrForObjectDetection", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arch, "YolosForObjectDetection", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.VisionDetector;
        }

        if (string.Equals(arch, "SegformerForSemanticSegmentation", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.VisionSegmenter;
        }

        if (string.Equals(arch, "ResNetForImageClassification", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arch, "ViTForImageClassification", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.ImageClassifier;
        }

        if (string.Equals(arch, "IdrakAudio", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.SpeechCtc;
        }

        if (hasVisionConfig || (arch is not null && VlmArchitectures.Contains(arch)))
        {
            return IdrakModelRole.VisionOcr;
        }

        if (arch is not null && EncoderArchitectures.Contains(arch))
        {
            return IdrakModelRole.Embedding;
        }

        if (arch is not null && CausalLmArchitectures.Contains(arch))
        {
            return ClassifyByName(name);
        }

        return ClassifyByName(name);
    }

    private static IdrakModelRole ClassifyByName(string name)
    {
        if (name.Contains("whisper", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.SpeechWhisper;
        }

        if (name.Contains("-vl", StringComparison.OrdinalIgnoreCase)
            || name.Contains("gemma-3", StringComparison.OrdinalIgnoreCase)
            || name.Contains("gemma3", StringComparison.OrdinalIgnoreCase)
            || name.Contains("llava", StringComparison.OrdinalIgnoreCase)
            || name.Contains("vision", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.VisionOcr;
        }

        if (name.Contains("embed", StringComparison.OrdinalIgnoreCase)
            || name.Contains("bge", StringComparison.OrdinalIgnoreCase)
            || name.Contains("minilm", StringComparison.OrdinalIgnoreCase)
            || name.Contains("bert", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.Embedding;
        }

        if (name.Contains("fim", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.FillInMiddle;
        }

        if (name.Contains("coder", StringComparison.OrdinalIgnoreCase)
            || name.Contains("code", StringComparison.OrdinalIgnoreCase)
            || name.Contains("codestral", StringComparison.OrdinalIgnoreCase))
        {
            return IdrakModelRole.Coding;
        }

        return IdrakModelRole.Chat;
    }
}
