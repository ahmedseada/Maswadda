using System.Text.Json.Nodes;
using Idrak.Audio.Abstractions;
using Idrak.Models.Abstractions;
using Idrak.Vision.Abstractions;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The architectures of the families handed to Idrak: a model is classified only through these, never by its name
/// alone. Abstracted so the policy can be tested without Idrak's plug-ins.
/// </summary>
public interface IModelArchitectureCatalog
{
    bool IsDecoder(string architecture);
    bool IsEncoder(string architecture);
    bool IsSeq2Seq(string architecture);
    bool IsSpeechRecognizer(string architecture);
    bool IsSpeechSynthesizer(string architecture);
    bool IsImageModel(string architecture);
    bool IsVisionLanguage(string architecture, JsonObject config);

    /// <summary>The decoder's parameter count from its spec, or null when it cannot be read.</summary>
    long? DecoderParameters(string architecture, JsonObject config);

    /// <summary>The Hugging Face architecture a GGUF file's general.architecture maps to, or null when unregistered.</summary>
    string? GgufArchitecture(string ggufArchitecture);
}

/// <summary>The catalog over the families Maswadda hands to Idrak (<see cref="IdrakFamilies"/>).</summary>
public sealed class IdrakArchitectureCatalog(IReadOnlyList<ISpeechSynthesisFamily>? voices = null) : IModelArchitectureCatalog
{
    public static IdrakArchitectureCatalog Instance { get; } = new();

    /// <summary>The decoder family that states <paramref name="architecture"/>, or null.</summary>
    public static IPretrainedArchitecture? Decoder(string architecture) =>
        IdrakFamilies.Text.Families.FirstOrDefault(f => f.Names.Contains(architecture, StringComparer.Ordinal));

    public bool IsDecoder(string architecture) => Decoder(architecture) is not null;

    public bool IsEncoder(string architecture) => IdrakFamilies.Text.EncoderFamilies.Any(f => f.Names.Contains(architecture, StringComparer.Ordinal));

    public bool IsSeq2Seq(string architecture) => IdrakFamilies.Text.Seq2SeqFamilies.Any(f => f.Names.Contains(architecture, StringComparer.Ordinal));

    public bool IsSpeechRecognizer(string architecture) => IdrakFamilies.Speech.Any(f => f.Name == architecture);

    public bool IsSpeechSynthesizer(string architecture) => (voices ?? IdrakFamilies.Synthesis).Any(f => f.Name == architecture);

    public bool IsImageModel(string architecture) => IdrakFamilies.Images.Any(f => f.Name == architecture);

    public bool IsVisionLanguage(string architecture, JsonObject config) =>
        config["vision_config"] is JsonObject || IdrakFamilies.Text.VisionFamilies.Any(f => f.Names.Contains(architecture, StringComparer.Ordinal));

    public long? DecoderParameters(string architecture, JsonObject config)
    {
        try
        {
            return Decoder(architecture)?.Spec(config, []).ParameterCount;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public string? GgufArchitecture(string ggufArchitecture)
    {
        string? hf = IdrakFamilies.Text.GgufArchitectures.FirstOrDefault(g => g.Names.Contains(ggufArchitecture, StringComparer.Ordinal))?.HuggingFace;
        return hf is not null && IsDecoder(hf) ? hf : null;
    }
}

/// <summary>What a model folder or file is, by its registered architecture.</summary>
public static class ModelClassifier
{
    private static readonly string[] CoderMarkers = ["coder", "codegemma", "starcoder", "codellama", "deepseek-coder", "granite-code", "codestral"];
    private static readonly string[] EmbeddingMarkers = ["sentence-transformers", "minilm", "mpnet", "e5-", "bge-", "gte-", "embed", "labse"];

    /// <summary>
    /// Classifies a model folder's config.json. The architecture must be registered in Idrak; a vision-language model is
    /// classified (to say why it is refused) but never used.
    /// </summary>
    public static DiscoveredIdrakModel Classify(
        IModelArchitectureCatalog catalog,
        string name,
        string path,
        JsonObject config,
        long diskBytes)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(config);
        string? arch = (string?)config["architectures"]?[0] ?? (string?)config["architecture"];
        var unknown = new DiscoveredIdrakModel(name, path, IdrakModelRole.Unknown, arch, false) { DiskBytes = diskBytes };
        if (string.IsNullOrWhiteSpace(arch))
        {
            return unknown with { Rejection = "its config.json names no architecture" };
        }

        if (catalog.IsVisionLanguage(arch, config))
        {
            return unknown with
            {
                Role = IdrakModelRole.VisionLanguage,
                Rejection = "vision-language models are never used for text features (OCR uses the tiny CRNN line reader)"
            };
        }

        if (catalog.IsDecoder(arch))
        {
            IdrakModelRole role = IsCoderName(name) ? IdrakModelRole.Coding : IdrakModelRole.Chat;
            return unknown with { Role = role, Parameters = catalog.DecoderParameters(arch, config) };
        }

        long? estimated = EstimateParameters(config, diskBytes);
        if (catalog.IsEncoder(arch))
        {
            bool sentenceEncoder = arch.EndsWith("Model", StringComparison.Ordinal) || ContainsAny(name, EmbeddingMarkers);
            return sentenceEncoder
                ? unknown with { Role = IdrakModelRole.Embedding, Parameters = estimated }
                : unknown with { Parameters = estimated, Rejection = $"{arch} is an encoder with a task head, not a sentence embedder" };
        }

        if (catalog.IsSeq2Seq(arch))
        {
            return unknown with
            {
                Role = IdrakModelRole.Seq2Seq,
                Parameters = estimated,
                Rejection = "encoder-decoder models (T5/mT5) are not used; translation and titles use the chat model"
            };
        }

        if (catalog.IsSpeechRecognizer(arch))
        {
            bool whisper = arch.StartsWith("Whisper", StringComparison.Ordinal);
            return unknown with
            {
                Role = whisper ? IdrakModelRole.SpeechWhisper : IdrakModelRole.SpeechCtc,
                Parameters = estimated,
                AudioWidth = whisper ? (int?)config["d_model"] : null
            };
        }

        if (catalog.IsSpeechSynthesizer(arch))
        {
            return unknown with { Role = IdrakModelRole.SpeechVits, Parameters = estimated };
        }

        if (catalog.IsImageModel(arch))
        {
            IdrakModelRole role = arch switch
            {
                "CrnnForLineRecognition" => IdrakModelRole.LineOcrCrnn,
                _ when arch.Contains("ObjectDetection", StringComparison.Ordinal) => IdrakModelRole.VisionDetector,
                _ when arch.Contains("Segmentation", StringComparison.Ordinal) => IdrakModelRole.VisionSegmenter,
                _ when arch.Contains("ImageClassification", StringComparison.Ordinal) => IdrakModelRole.ImageClassifier,
                _ => IdrakModelRole.Unknown
            };
            return unknown with { Role = role, Parameters = estimated };
        }

        return unknown with { Rejection = $"architecture '{arch}' is not registered in Idrak" };
    }

    /// <summary>Whether a model name marks a fill-in-the-middle-trained coder.</summary>
    public static bool IsCoderName(string name) => ContainsAny(name, CoderMarkers);

    /// <summary>Parameters from the weights' bytes and dtype (float32 unless config.json says otherwise).</summary>
    public static long? EstimateParameters(JsonObject config, long diskBytes)
    {
        if (diskBytes <= 0)
        {
            return null;
        }

        string? dtype = (string?)config["torch_dtype"] ?? (string?)config["dtype"];
        int bytesPerValue = dtype is "float16" or "bfloat16" ? 2 : 4;
        return diskBytes / bytesPerValue;
    }

    private static bool ContainsAny(string text, string[] markers) =>
        markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
}
