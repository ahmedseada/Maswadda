using Maswadda.Application.Models;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ports;

/// <summary>Node specification produced by Prompt-to-Spatial-Mind-Map generation (L2.01).</summary>
public sealed record MindMapNodeSpec(
    string Key,
    string Title,
    string Content,
    string? AccentColorHex = null,
    string? ItemTypeHint = null);

/// <summary>Directed labeled edge produced by Prompt-to-Spatial-Mind-Map generation (L2.01).</summary>
public sealed record MindMapEdgeSpec(
    string FromKey,
    string ToKey,
    string? Label = null);

/// <summary>Repaired graph materialization output for a mind-map prompt (L2.01).</summary>
public sealed record MindMapGraphResult(
    IReadOnlyList<MindMapNodeSpec> Nodes,
    IReadOnlyList<MindMapEdgeSpec> Edges,
    bool JsonWasRepaired);

/// <summary>Single ancestor turn extracted from a spatial CanvasConnection DAG chain (L2.03).</summary>
public sealed record ConversationTurnInput(
    string Role,
    string Content,
    string? Thinking = null);

/// <summary>Branched AI reply including optional chain-of-thought reasoning trace (L2.02, L2.03).</summary>
public sealed record BranchedReplyResult(
    string Answer,
    string? ReasoningTrace,
    double TokensPerSecond);

/// <summary>Port for Prompt-to-Mind-Map graphs, Think-mode reasoning traces, and branching DAG conversations (L2.01–L2.03).</summary>
public interface ISpatialConversationPort
{
    Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(
        string prompt,
        int maxNodes = 8,
        CancellationToken ct = default);

    Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking = true,
        CancellationToken ct = default);

    /// <summary>The same reply; <paramref name="preview"/> gets the answer so far (never the reasoning) while it is written.</summary>
    Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
        IReadOnlyList<ConversationTurnInput> ancestorHistory,
        string prompt,
        bool enableThinking,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        GenerateBranchedReplyAsync(ancestorHistory, prompt, enableThinking, ct);
}

/// <summary>Single clickable OCR text line detected in an image (L2.04).</summary>
public sealed record DetectedOcrLine(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    string Text,
    double Confidence,
    bool IsRightToLeft);

/// <summary>Line-by-line interactive OCR result over an image (L2.04).</summary>
public sealed record OcrLineOverlayResult(
    int ImageWidth,
    int ImageHeight,
    double SkewDegrees,
    IReadOnlyList<DetectedOcrLine> Lines,
    string FullText);

/// <summary>Cropped UI region / object detected inside a screenshot image (L2.07).</summary>
public sealed record CroppedRegionResult(
    string Label,
    double Score,
    int X,
    int Y,
    int Width,
    int Height,
    byte[] PngBytes);

/// <summary>Single classified symbol or checkbox inside a handwritten grid image (L2.09).</summary>
public sealed record ClassifiedGridSymbol(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    string Label,
    double Confidence,
    bool IsCheckbox,
    bool IsChecked);

/// <summary>Contrast-safe color palette sampled from an image (L2.10).</summary>
public sealed record BoardPaletteHarmony(
    string AccentColorHex,
    string BorderColorHex,
    string BackgroundColorHex,
    string? SecondaryHex,
    double ContrastRatio);

/// <summary>Port for interactive OCR lines, perspective rectification, cutouts, UI region splitting, grid classification, palette harmony, and scan normalization (L2.04–L2.11).</summary>
public interface ISpatialVisionWorkflowPort
{
    Task<AiResult<OcrLineOverlayResult>> ExtractInteractiveOcrLinesAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<byte[]>> RectifyPerspectiveAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<byte[]>> IsolateForegroundInkAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<IReadOnlyList<CroppedRegionResult>>> DetectAndCropUiRegionsAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<byte[]>> CutoutSubjectMaskAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<IReadOnlyList<ClassifiedGridSymbol>>> ClassifyGridAndSymbolsAsync(
        string imagePath,
        CancellationToken ct = default);

    Task<AiResult<BoardPaletteHarmony>> SamplePaletteHarmonyAsync(
        string imagePath,
        bool darkSurface = false,
        CancellationToken ct = default);

    Task<AiResult<byte[]>> NormalizeScanLightingAsync(
        string imagePath,
        bool darkModeTarget = false,
        CancellationToken ct = default);
}

/// <summary>Card payload for headless Arabic/Bidi high-DPI rasterization and study sheet exports (L2.12, L2.13).</summary>
public sealed record BoardRasterCard(
    string Title,
    string Body,
    double X,
    double Y,
    double Width,
    double Height,
    string? AccentHex = null,
    string? BorderHex = null,
    string? BackgroundHex = null,
    bool IsRtl = false);

/// <summary>Edge payload for headless board rasterization (L2.12, L2.13).</summary>
public sealed record BoardRasterEdge(
    double X1,
    double Y1,
    double X2,
    double Y2,
    string? Label = null,
    bool IsDashed = false);

/// <summary>Options controlling high-DPI Arabic/Bidi rasterization and skeuomorphic paper styling (L2.12, L2.13).</summary>
public sealed record BoardRasterExportOptions(
    int Width = 1600,
    int Height = 1200,
    int Dpi = 150,
    StudySheetPaperStyle PaperStyle = StudySheetPaperStyle.Clean,
    bool DarkTheme = false,
    int Seed = 42,
    string? HeaderTitle = null);

/// <summary>Port for pure-C# Arabic/Bidi high-DPI board rasterization and skeuomorphic study-sheet export (L2.12, L2.13).</summary>
public interface IBoardRasterExportPort
{
    Task<AiResult<byte[]>> RasterizeBoardAsync(
        IReadOnlyList<BoardRasterCard> cards,
        IReadOnlyList<BoardRasterEdge> edges,
        BoardRasterExportOptions options,
        CancellationToken ct = default);
}

/// <summary>
/// Live dictation update while speaking (L2.14): tentative text for the phrase being spoken, then the ended segment.
/// Produced from the shared voice input pipeline by VoiceSessionStreams.ToLiveDictationUpdates.
/// </summary>
public sealed record LiveDictationUpdate(
    string CommittedText,
    string TentativeText,
    bool SegmentEnded,
    string? FullSegment,
    double StartSeconds,
    double EndSeconds);

/// <summary>Single split audio clip stored in the board vault (L2.15).</summary>
public sealed record SplitAudioSegmentResult(
    int Index,
    double StartSeconds,
    double DurationSeconds,
    string VaultRelativePath,
    long FileSizeBytes);

/// <summary>Timestamped transcription segment synced to media seek positions (L2.16, L2.17).</summary>
public sealed record TimestampedTranscriptSegment(
    int Index,
    double StartSeconds,
    double EndSeconds,
    string Text);

/// <summary>Formatted subtitle export payload (L2.17).</summary>
public sealed record SubtitleExportResult(
    string Format,
    string Content,
    string SuggestedExtension);

/// <summary>Result of neural Text-to-Speech synthesis saved into the board vault (L2.18).</summary>
public sealed record SpeechSynthesisResult(
    string VaultRelativePath,
    long DurationMs,
    long FileSizeBytes,
    int SampleRate);

/// <summary>Word-level forced alignment timing for live script highlighting (L2.19).</summary>
public sealed record AlignedScriptWord(
    int WordIndex,
    string Word,
    double StartSeconds,
    double EndSeconds,
    double Confidence);

/// <summary>
/// Port for silence audio splitting, timestamped scrubbing, subtitles, VITS TTS, and forced word alignment (L2.15–L2.19).
/// L2.14 live dictation runs on the shared voice input pipeline (IVoiceInputService), not here.
/// </summary>
public interface ISpatialAudioWorkflowPort
{
    Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(
        Guid boardId,
        string audioFilePath,
        double minSilenceSeconds = 0.6,
        double maxSegmentSeconds = 45.0,
        CancellationToken ct = default);

    Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(
        string audioFilePath,
        CancellationToken ct = default);

    Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(
        string mediaFilePath,
        IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null,
        bool vtt = false,
        CancellationToken ct = default);

    Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(
        Guid boardId,
        string text,
        string? languageHint = null,
        float rate = 1.0f,
        CancellationToken ct = default);

    Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(
        string audioFilePath,
        string scriptText,
        CancellationToken ct = default);
}

/// <summary>Work item enqueued when bulk files are dropped onto the canvas (L2.21).</summary>
public sealed record BatchEnrichItemRequest(
    Guid BoardId,
    Guid ItemId,
    CanvasItemType ItemType,
    string? FilePath,
    string? TextContent,
    string Title);

/// <summary>Progress snapshot of the multimodal background enrichment queue (L2.21).</summary>
public sealed record BatchEnrichProgressSnapshot(
    int Queued,
    int Completed,
    int Failed,
    bool IsRunning)
{
    /// <summary>Whether the user paused the queue (or eco mode is holding it on battery).</summary>
    public bool IsPaused { get; init; }

    /// <summary>Why it is paused, for the queue's status line; null when running.</summary>
    public string? PauseReason { get; init; }
}

/// <summary>Text extracted for a queued card: OCR of an image, or an audio transcript (L2.21).</summary>
public sealed record BatchItemEnrichedEvent(
    Guid BoardId,
    Guid ItemId,
    string ExtractedText);

/// <summary>Coalesced background queue for bulk dropped multimodal items (L2.21).</summary>
public interface IBatchEnrichmentQueuePort
{
    BatchEnrichProgressSnapshot CurrentProgress { get; }
    event Action<BatchEnrichProgressSnapshot>? ProgressChanged;
    event Action<BatchItemEnrichedEvent>? ItemEnriched;
    void EnqueueItems(IEnumerable<BatchEnrichItemRequest> items);
    Task FlushAsync(CancellationToken ct = default);

    /// <summary>The items waiting, in order (for the visible queue).</summary>
    IReadOnlyList<BatchEnrichItemRequest> PendingItems => [];

    /// <summary>Holds the queue after the current item until <see cref="Resume"/>.</summary>
    void Pause()
    {
    }

    void Resume()
    {
    }

    /// <summary>Drops one waiting item.</summary>
    void Cancel(Guid itemId)
    {
    }

    /// <summary>Drops every waiting item.</summary>
    void CancelAll()
    {
    }
}
