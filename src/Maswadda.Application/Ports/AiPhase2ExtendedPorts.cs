namespace Maswadda.Application.Ports;

/// <summary>Connected neighbor card context passed to <see cref="IFillInTheMiddlePort"/> (L1.01).</summary>
public sealed record FimContextSnippet(string Title, string Content, string? LanguageHint = null);

/// <summary>Phase 2 Idrak port for Fill-in-the-Middle (FIM) code/scratch autocomplete using tiny models.</summary>
public interface IFillInTheMiddlePort
{
    Task<AiResult<string>> CompleteMiddleAsync(string prefix, string suffix, string? languageHint = null, CancellationToken ct = default);

    Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint,
        IReadOnlyList<FimContextSnippet>? neighborSnippets,
        bool useKeepCache = false,
        CancellationToken ct = default) =>
        CompleteMiddleAsync(prefix, suffix, languageHint, ct);

    /// <summary>The same completion; <paramref name="preview"/> gets the text so far while it is written.</summary>
    Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint,
        IReadOnlyList<FimContextSnippet>? neighborSnippets,
        bool useKeepCache,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        CompleteMiddleAsync(prefix, suffix, languageHint, neighborSnippets, useKeepCache, ct);
}

/// <summary>Phase 2 Idrak port for generating bullet-list suggestions from a card title.</summary>
public interface IBulletSuggestionPort
{
    Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(string title, int maxItems = 6, CancellationToken ct = default);

    /// <summary>The same bullets; <paramref name="preview"/> gets the text so far while it is written.</summary>
    Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(string title, int maxItems, IProgress<string>? preview, CancellationToken ct = default) =>
        SuggestBulletsAsync(title, maxItems, ct);
}

/// <summary>Output format for the Scratchpad-to-Coding-Idea pipeline.</summary>
public enum CodingIdeaOutputKind
{
    CopyableCode = 0,
    AgentPrompt = 1
}

/// <summary>Result produced by converting mixed board items (images, audio, text) into code or an agent prompt.</summary>
public sealed record CodingIdeaPipelineResult(
    IReadOnlyList<string> ExtractedImageTexts,
    IReadOnlyList<string> TranscribedAudioTexts,
    IReadOnlyList<string> SummaryBullets,
    string GeneratedOutput,
    CodingIdeaOutputKind OutputKind);

/// <summary>
/// Phase 2 Idrak orchestration port: Image OCR (Gemma3/Qwen2.5-VL) + Arabic Whisper transcription
/// + Summarization into a bullet list + Qwen Coder / LLM coding output or agent prompt.
/// </summary>
public interface IScratchpadToCodePipeline
{
    Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage = null,
        CancellationToken ct = default);

    /// <summary>The same; <paramref name="preview"/> gets the summary and then the code or prompt while they are written.</summary>
    Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        ConvertBoardSelectionAsync(boardId, selectedItemIds, outputKind, targetStackOrLanguage, ct);
}

/// <summary>Phase 2 Idrak.Mcp port for MCP web search/filter/summarize and external MCP server tools.</summary>
public interface IMcpToolHubPort
{
    Task<AiResult<string>> SearchWebAndSummarizeAsync(string query, CancellationToken ct = default);
    Task<AiResult<IReadOnlyList<string>>> ListConnectedToolsAsync(CancellationToken ct = default);
    Task<AiResult<string>> InvokeToolAsync(string toolName, string argumentsJson, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak.Data port for fetching local chat/coding/VLM/Whisper models.</summary>
public interface IIdrakModelCatalogPort
{
    Task<AiResult<IReadOnlyList<string>>> ListLocalModelsAsync(CancellationToken ct = default);
    Task<AiResult<string>> FetchModelAsync(string modelIdOrRepo, CancellationToken ct = default, IProgress<ModelDownloadProgress>? progress = null);
}
