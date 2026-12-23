using System.Text.Json;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// Fallbacks for the model-free Idrak "extras" (idrak-capabilities.md Part 2) when the Idrak adapters are not
/// registered: plain .NET behaviour where it is cheap (exact search, JSON validation), "not configured" otherwise.
/// <c>AddMaswaddaIdrakExtras()</c> in Maswadda.Ai.Idrak replaces every registration here.
/// </summary>
public sealed class NoOpIdrakExtrasServices :
    ITextSearchMatcherPort,
    IBidiTextPort,
    ITextCleanerPort,
    IJsonRepairPort,
    ITemplateRenderPort,
    IPlaceholderTextPort,
    IAudioEnhancePort,
    ILiveAudioCleanupPort,
    ISpectrogramPort,
    IAudioClipEditorPort,
    IImageSmartInvertPort,
    ITextStickerPort,
    IFontPreviewPort,
    IModelFitAdvisorPort,
    IEcoModePort,
    IAiDoctorPort
{
    private const string Provider = "Idrak";

    // ---- text ----

    public FoldedText Fold(string text)
    {
        string lower = (text ?? string.Empty).ToLowerInvariant();
        return new FoldedText(lower, Enumerable.Range(0, lower.Length).ToArray());
    }

    public string? Romanize(string text) => null;

    public PreparedSearchText Prepare(string text) => new(text ?? string.Empty, Fold(text ?? string.Empty), null, null, null);

    public TextSearchHit? Find(string query, PreparedSearchText text, int from = 0, TextSearchOptions? options = null) =>
        Find(query, text.Original, from, options);

    public TextSearchHit? Find(string query, string text, int from = 0, TextSearchOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrEmpty(text))
        {
            return null;
        }

        string trimmed = query.Trim();
        int at = text.IndexOf(trimmed, Math.Clamp(from, 0, text.Length), StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : new TextSearchHit(at, trimmed.Length, TextSearchMatchKind.Exact);
    }

    public bool ContainsRightToLeft(string text) =>
        !string.IsNullOrEmpty(text) && text.Any(c => c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFEFC'));

    public string ToBidiSafe(string text, bool? rightToLeft = null) => text ?? string.Empty;

    public string ToPreShaped(string text, bool? rightToLeft = null) => text ?? string.Empty;

    public TextCleanResult Clean(string text, TextCleanOptions options = TextCleanOptions.Default) =>
        new(text ?? string.Empty, new Dictionary<TextCleanOptions, int>());

    public bool IsValidJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public JsonRepairOutcome Repair(string text, bool indent = true) =>
        IsValidJson(text)
            ? new JsonRepairOutcome(true, false, text)
            : new JsonRepairOutcome(false, false, text ?? string.Empty, "JSON repair needs the Idrak text tools.");

    public TemplateRenderOutcome Validate(string template) =>
        new(false, string.Empty, "Template cards need the Idrak text tools.");

    public TemplateRenderOutcome Render(string template, IReadOnlyDictionary<string, object?> variables) =>
        new(false, string.Empty, "Template cards need the Idrak text tools.");

    public string Generate(PlaceholderLanguage language, PlaceholderUnit unit, int count, int? seed = null) =>
        string.Join(unit == PlaceholderUnit.Paragraphs ? "\n\n" : unit == PlaceholderUnit.Lines ? "\n" : " ",
            Enumerable.Repeat(unit == PlaceholderUnit.Words ? "lorem" : "Lorem ipsum dolor sit amet.", Math.Clamp(count, 1, 200)));

    // ---- audio ----

    public IReadOnlyList<AudioEnhancePresetInfo> Presets => AudioEnhancePresets.All;

    public AiResult<string> ValidateChain(string chain) => AiResult<string>.NotConfigured(Provider);

    public Task<AiResult<AudioLoudnessReading>> MeasureAsync(string audioPath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AudioLoudnessReading>.NotConfigured(Provider));

    public Task<AiResult<AudioEnhanceResult>> EnhanceAsync(
        string inputPath, string outputPath, AudioEnhancePreset preset, string? customChain = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AudioEnhanceResult>.NotConfigured(Provider));

    public string DefaultChain => string.Empty;

    public AiResult<IPcmBlockProcessor> Open(int sampleRate, int channels, string? chain = null) =>
        AiResult<IPcmBlockProcessor>.NotConfigured(Provider);

    public Task<AiResult<SpectrogramImage>> RenderAsync(string audioPath, SpectrogramRequest? request = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<SpectrogramImage>.NotConfigured(Provider));

    public Task<AiResult<AudioClipResult>> TrimSilenceAsync(
        string inputPath, string outputPath, double silenceDecibels = 40, double padSeconds = 0.15, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AudioClipResult>.NotConfigured(Provider));

    public Task<AiResult<AudioClipResult>> CutRangeAsync(
        string inputPath, string outputPath, TimeSpan start, TimeSpan end, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AudioClipResult>.NotConfigured(Provider));

    // ---- images and fonts ----

    public Task<AiResult<ImageInvertAnalysis>> AnalyzeAsync(string imagePath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ImageInvertAnalysis>.NotConfigured(Provider));

    public Task<AiResult<byte[]>> RenderInvertedAsync(string imagePath, int maxDimension = 2048, CancellationToken ct = default) =>
        Task.FromResult(AiResult<byte[]>.NotConfigured(Provider));

    public Task<AiResult<TextStickerImage>> RenderAsync(TextStickerRequest request, CancellationToken ct = default) =>
        Task.FromResult(AiResult<TextStickerImage>.NotConfigured(Provider));

    public bool CanPreview(string path) => false;

    public Task<AiResult<FontPreview>> InspectAsync(string fontPath, string? sampleText = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<FontPreview>.NotConfigured(Provider));

    // ---- device fit ----

    public Task<AiResult<IReadOnlyList<ModelFitAssessment>>> AssessInstalledAsync(int contextTokens = 4096, CancellationToken ct = default) =>
        Task.FromResult(AiResult<IReadOnlyList<ModelFitAssessment>>.NotConfigured(Provider));

    public Task<AiResult<ModelFitAssessment>> AssessAsync(string modelPath, int contextTokens = 4096, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ModelFitAssessment>.NotConfigured(Provider));

    public EcoModeStatus Current { get; } = new(false, false, Environment.ProcessorCount, null, false, "Eco mode needs the Idrak runtime.");

    public bool ShouldDeferBackgroundWork => false;

    public EcoModeStatus Apply(EcoModeOptions options) => Current;

    public void ReleaseCachedMemory()
    {
    }

    public event Action<EcoModeStatus>? StatusChanged
    {
        add { }
        remove { }
    }

    public Task<AiResult<AiDoctorReport>> RunAsync(bool includeSelfTest = true, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AiDoctorReport>.NotConfigured(Provider));
}

/// <summary>Registration of the extras fallbacks and of the Application-level MCP tool operations (S-G1, S-G3).</summary>
public static class IdrakExtrasFallbackRegistration
{
    public static IServiceCollection AddMaswaddaIdrakExtrasFallbacks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<NoOpIdrakExtrasServices>();
        services.TryAddSingleton<ITextSearchMatcherPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IBidiTextPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<ITextCleanerPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IJsonRepairPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<ITemplateRenderPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IPlaceholderTextPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IAudioEnhancePort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<ILiveAudioCleanupPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<ISpectrogramPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IAudioClipEditorPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IImageSmartInvertPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<ITextStickerPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IFontPreviewPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IModelFitAdvisorPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IEcoModePort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());
        services.TryAddSingleton<IAiDoctorPort>(sp => sp.GetRequiredService<NoOpIdrakExtrasServices>());

        // Typed operations of the planned MCP tools; agent E's MCP tool base wraps them.
        services.TryAddSingleton<TextUtilsTool>();
        services.TryAddSingleton<MediaProcessTool>();

        return services;
    }
}
