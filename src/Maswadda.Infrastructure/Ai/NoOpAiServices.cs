using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// Phase 1 placeholder implementation for Idrak Phase 2 AI capabilities.
/// Reports unconfigured status cleanly without throwing.
/// </summary>
public sealed class NoOpAiServices :
    IAiCapabilities,
    IAiTextAssistant,
    IAudioTranscriptionPort,
    IVisionOcrPort,
    ISemanticSearchPort,
    IFillInTheMiddlePort,
    IBulletSuggestionPort,
    IScratchpadToCodePipeline,
    IMcpToolHubPort,
    IIdrakModelCatalogPort,
    ICardLanguagePort,
    ICardClassifierPort,
    IVaultImageCompactorPort,
    IImageEnhancementPort,
    IAudioProcessingPort,
    IModelLeaseManagerPort
{
    private const string DefaultProvider = "Idrak";

    public bool IsConfigured => false;
    public string ProviderName => "Idrak (Phase 2)";

    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> ExtractTextOrDescribeAsync(string imageOrPdfPath, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task IndexBoardAsync(Guid boardId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(
        Guid boardId,
        string query,
        int topK = 10,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint = null,
        CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(
        string title,
        int maxItems = 6,
        CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<string>>();

    public Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage = null,
        CancellationToken ct = default) =>
        NotConfiguredAsync<CodingIdeaPipelineResult>();

    public Task<AiResult<string>> SearchWebAndSummarizeAsync(string query, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<IReadOnlyList<string>>> ListConnectedToolsAsync(CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<string>>();

    public Task<AiResult<string>> InvokeToolAsync(
        string toolName,
        string argumentsJson,
        CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<IReadOnlyList<string>>> ListLocalModelsAsync(CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<string>>();

    public Task<AiResult<string>> FetchModelAsync(string modelIdOrRepo, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> TranslateAsync(
        string text,
        TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip,
        CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<CardClassificationResult>> ClassifyCardAsync(
        string title,
        string? textContent,
        CancellationToken ct = default) =>
        NotConfiguredAsync<CardClassificationResult>();

    public Task<AiResult<ImageCompactionResult>> CompactImageAsync(
        Guid boardId,
        string sourceFilePath,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default) =>
        NotConfiguredAsync<ImageCompactionResult>();

    public Task<AiResult<byte[]>> CompactImageBytesAsync(
        byte[] imageBytes,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    public Task<AiResult<byte[]>> ApplyEnhancementAsync(
        string imageFilePath,
        ImageEnhancementPreset preset,
        CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    public Task<AiResult<string>> TranscodeAsync(
        string inputAudioPath,
        string outputPath,
        AudioExportFormat format,
        CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> CleanVoiceAsync(
        string inputAudioPath,
        string outputPath,
        bool useRnNoiseIfAvailable = true,
        CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels() => [];

    public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => Task.FromResult(0);

    public Task UnloadAllModelsAsync(CancellationToken ct = default) => Task.CompletedTask;

    private static Task<AiResult<T>> NotConfiguredAsync<T>() =>
        Task.FromResult(AiResult<T>.NotConfigured(DefaultProvider));
}
