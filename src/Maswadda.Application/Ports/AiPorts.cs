namespace Maswadda.Application.Ports;

/// <summary>Availability state for Phase 2 Idrak AI integrations.</summary>
public enum AiCapabilityStatus
{
    Ready = 0,
    NotConfigured = 1,
    Failed = 2
}

/// <summary>Uniform outcome wrapper returned by AI ports.</summary>
public sealed record AiResult<T>(AiCapabilityStatus Status, T? Value, string? Message = null)
{
    public bool IsSuccess => Status == AiCapabilityStatus.Ready && Value is not null;

    public static AiResult<T> NotConfigured(string provider = "Idrak") =>
        new(AiCapabilityStatus.NotConfigured, default, $"{provider} AI integration is planned for Phase 2 and not configured yet.");

    public static AiResult<T> Ok(T value) => new(AiCapabilityStatus.Ready, value);
    public static AiResult<T> Fail(string message) => new(AiCapabilityStatus.Failed, default, message);
}

/// <summary>Reports active AI provider availability to the UI.</summary>
public interface IAiCapabilities
{
    bool IsConfigured { get; }
    string ProviderName { get; }
}

/// <summary>Phase 2 Idrak port for text summarization and rewriting across canvas notes.</summary>
public interface IAiTextAssistant
{
    Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
    Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak port for transcribing voice notes into card text.</summary>
public interface IAudioTranscriptionPort
{
    Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak port for OCR and image/PDF understanding.</summary>
public interface IVisionOcrPort
{
    Task<AiResult<string>> ExtractTextOrDescribeAsync(string imageOrPdfPath, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak port for semantic vector indexing and retrieval per board.</summary>
public interface ISemanticSearchPort
{
    Task IndexBoardAsync(Guid boardId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(Guid boardId, string query, int topK = 10, CancellationToken ct = default);
}
