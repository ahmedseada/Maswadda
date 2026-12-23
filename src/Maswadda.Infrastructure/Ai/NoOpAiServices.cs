using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// The AI ports' defaults when the Idrak AI module is not registered: every call reports, without throwing, that the
/// feature isn't available in this build (<see cref="AiGuidance.Unavailable"/>).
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
    IModelLeaseManagerPort,
    ISpatialConversationPort,
    ISpatialVisionWorkflowPort,
    IBoardRasterExportPort,
    ISpatialAudioWorkflowPort,
    IBatchEnrichmentQueuePort,
    IAiFeatureReadinessPort,
    IAiModelSetupPort
{
    public bool IsConfigured => false;
    public string ProviderName => "Idrak (not installed)";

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

    // Level 2 Spatial Conversation (L2.01-L2.03)
    public Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(string prompt, int maxNodes = 8, CancellationToken ct = default) =>
        NotConfiguredAsync<MindMapGraphResult>();

    public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking = true,
        CancellationToken ct = default) =>
        NotConfiguredAsync<BranchedReplyResult>();

    // Level 2 Spatial Vision & Imaging (L2.04-L2.11)
    public Task<AiResult<OcrLineOverlayResult>> ExtractInteractiveOcrLinesAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<OcrLineOverlayResult>();

    public Task<AiResult<byte[]>> RectifyPerspectiveAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    public Task<AiResult<byte[]>> IsolateForegroundInkAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    public Task<AiResult<IReadOnlyList<CroppedRegionResult>>> DetectAndCropUiRegionsAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<CroppedRegionResult>>();

    public Task<AiResult<byte[]>> CutoutSubjectMaskAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    public Task<AiResult<IReadOnlyList<ClassifiedGridSymbol>>> ClassifyGridAndSymbolsAsync(string imagePath, CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<ClassifiedGridSymbol>>();

    public Task<AiResult<BoardPaletteHarmony>> SamplePaletteHarmonyAsync(string imagePath, bool darkSurface = false, CancellationToken ct = default) =>
        NotConfiguredAsync<BoardPaletteHarmony>();

    public Task<AiResult<byte[]>> NormalizeScanLightingAsync(string imagePath, bool darkModeTarget = false, CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    // Level 2 Board Rasterizer & Paper Export (L2.12-L2.13)
    public Task<AiResult<byte[]>> RasterizeBoardAsync(
        IReadOnlyList<BoardRasterCard> cards,
        IReadOnlyList<BoardRasterEdge> edges,
        BoardRasterExportOptions options,
        CancellationToken ct = default) =>
        NotConfiguredAsync<byte[]>();

    // Level 2 Audio Workflows (L2.14-L2.19)
    public async IAsyncEnumerable<LiveDictationUpdate> StreamLiveDictationAsync(
        IAsyncEnumerable<LiveAudioChunk> audioChunks,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public async IAsyncEnumerable<LiveDictationUpdate> StreamMicrophoneDictationAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(
        Guid boardId,
        string audioFilePath,
        double minSilenceSeconds = 0.6,
        double maxSegmentSeconds = 45.0,
        CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<SplitAudioSegmentResult>>();

    public Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(
        string audioFilePath,
        CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<TimestampedTranscriptSegment>>();

    public Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(
        string mediaFilePath,
        IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null,
        bool vtt = false,
        CancellationToken ct = default) =>
        NotConfiguredAsync<SubtitleExportResult>();

    public Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(
        Guid boardId,
        string text,
        string? languageHint = null,
        float rate = 1.0f,
        CancellationToken ct = default) =>
        NotConfiguredAsync<SpeechSynthesisResult>();

    public Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(
        string audioFilePath,
        string scriptText,
        CancellationToken ct = default) =>
        NotConfiguredAsync<IReadOnlyList<AlignedScriptWord>>();

    // Level 2 Batch Enrichment Queue (L2.21)
    public BatchEnrichProgressSnapshot CurrentProgress => new(0, 0, 0, false);

    public event Action<BatchEnrichProgressSnapshot>? ProgressChanged
    {
        add { }
        remove { }
    }

    public event Action<BatchItemEnrichedEvent>? ItemEnriched
    {
        add { }
        remove { }
    }

    public void EnqueueItems(IEnumerable<BatchEnrichItemRequest> items)
    {
    }

    public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;

    // Readiness and the AI models setup control
    public event Action? ReadinessChanged
    {
        add { }
        remove { }
    }

    public event Action? ModelsChanged
    {
        add { }
        remove { }
    }

    public AiFeatureReadiness Check(AiFeatureId feature) =>
        new(feature, AiFeatureCatalog.Get(feature).DisplayName, AiReadinessState.Unavailable, AiGuidance.Unavailable);

    public IReadOnlyList<AiFeatureReadiness> CheckAll() => [.. AiFeatureCatalog.All.Select(f => Check(f.Id))];

    public AiModelTier CurrentTier => AiModelTier.Tiny;

    public MachineProfileInfo GetMachineProfile() =>
        new(Environment.ProcessorCount, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, 0, null, null, "CPU", Environment.ProcessorCount);

    public IReadOnlyList<string> GetSearchFolders() => [];

    public IReadOnlyList<AiFeatureReadiness> GetFeatureReadiness() => CheckAll();

    public IReadOnlyList<RecommendedModelInfo> GetRecommendedModels() => [];

    public IReadOnlyList<InstalledModelInfo> GetInstalledModels() => [];

    public Task<AiResult<string>> DownloadAsync(string key, IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> DownloadRecommendedAsync(IProgress<ModelDownloadProgress>? progress = null, CancellationToken ct = default) =>
        NotConfiguredAsync<string>();

    public Task<AiResult<string>> RemoveAsync(string path, CancellationToken ct = default) => NotConfiguredAsync<string>();

    public Task<AiResult<string>> LinkFolderAsync(string folder, CancellationToken ct = default) => NotConfiguredAsync<string>();

    public Task SetTierAsync(AiModelTier tier, CancellationToken ct = default) => Task.CompletedTask;

    public IReadOnlyList<DetectedComputeDevice> GetDevices() =>
        [new DetectedComputeDevice("cpu", "cpu", "CPU", $"CPU ({Environment.ProcessorCount} logical cores)", null, true)];

    public string GetDeviceSetting(AiModelSlot? slot) => slot is null ? "auto" : "global";

    public Task SetDeviceSettingAsync(AiModelSlot? slot, string setting, CancellationToken ct = default) => Task.CompletedTask;

    public string DescribeDevice(AiModelSlot slot) => "CPU";

    public void Refresh()
    {
    }

    private static Task<AiResult<T>> NotConfiguredAsync<T>() =>
        Task.FromResult(AiResult<T>.NotConfigured());
}
