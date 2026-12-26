using Maswadda.Application.Ai;

namespace Maswadda.Application.Ports;

/// <summary>Availability state of an AI port call.</summary>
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

    /// <summary>The recommended model (its key in Settings → AI & Models) whose download fixes a NotConfigured result, or null.</summary>
    public string? MissingModelKey { get; init; }

    /// <summary>A result that cannot run here; <paramref name="message"/> says why and how to fix it (see <see cref="AiGuidance"/>).</summary>
    public static AiResult<T> NotConfigured(string? message = null) =>
        new(AiCapabilityStatus.NotConfigured, default, string.IsNullOrWhiteSpace(message) ? AiGuidance.Unavailable : message);

    public static AiResult<T> Ok(T value) => new(AiCapabilityStatus.Ready, value);
    public static AiResult<T> Fail(string message) => new(AiCapabilityStatus.Failed, default, message);
}

/// <summary>Reports active AI provider availability to the UI.</summary>
public interface IAiCapabilities
{
    /// <summary>The last known answer; it never waits, because the window reads it.</summary>
    bool IsConfigured { get; }
    string ProviderName { get; }

    /// <summary>Raised on a background thread when <see cref="IsConfigured"/> has another answer.</summary>
    event Action? Changed
    {
        add { }
        remove { }
    }
}

/// <summary>Phase 2 Idrak port for text summarization and rewriting across canvas notes.</summary>
public interface IAiTextAssistant
{
    Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default);

    /// <summary>The same summary; <paramref name="preview"/> gets the text so far while it is written (empty: starting again).</summary>
    Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, IProgress<string>? preview, CancellationToken ct = default) =>
        SummarizeAsync(texts, ct);

    Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default);

    /// <summary>The same rewrite; <paramref name="preview"/> gets the text so far while it is written.</summary>
    Task<AiResult<string>> RewriteAsync(string text, string instruction, IProgress<string>? preview, CancellationToken ct = default) =>
        RewriteAsync(text, instruction, ct);

    /// <summary>Free-form generation with the pad persona applied (L3.26); used by Ask Maswadda (S-D2).</summary>
    Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.NotConfigured("Idrak"));

    /// <summary>Can the tiny text model run on this machine right now, and if not, why and how to fix it.</summary>
    AiTextModelStatus GetTextModelStatus() =>
        AiTextModelStatus.Unavailable("No local AI text model is configured. Fix: Settings → AI, then add a tiny chat model such as Qwen3-0.6B.");
}

/// <summary>One numbered source for <see cref="ICitedAnswerPort"/>.</summary>
public sealed record AnswerSource(string Label, string Text);

/// <summary>Answers a question from given sources only, citing them as [1], [2]… in the order given.</summary>
public interface ICitedAnswerPort
{
    Task<AiResult<string>> AnswerAsync(string question, IReadOnlyList<AnswerSource> sources, CancellationToken ct = default);

    /// <summary>The same answer; <paramref name="preview"/> gets the text so far while it is written.</summary>
    Task<AiResult<string>> AnswerAsync(string question, IReadOnlyList<AnswerSource> sources, IProgress<string>? preview, CancellationToken ct = default) =>
        AnswerAsync(question, sources, ct);
}

/// <summary>Phase 2 Idrak port for transcribing voice notes into card text.</summary>
public interface IAudioTranscriptionPort
{
    Task<AiResult<string>> TranscribeAsync(string audioFilePath, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak port for OCR of images.</summary>
public interface IVisionOcrPort
{
    Task<AiResult<string>> ExtractTextOrDescribeAsync(string imagePath, CancellationToken ct = default);
}

/// <summary>Phase 2 Idrak port for semantic vector indexing and retrieval per board.</summary>
public interface ISemanticSearchPort
{
    Task IndexBoardAsync(Guid boardId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(Guid boardId, string query, int topK = 10, CancellationToken ct = default);
}
