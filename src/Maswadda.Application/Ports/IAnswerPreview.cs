namespace Maswadda.Application.Ports;

/// <summary>
/// Gets an answer while it is written: <see cref="IProgress{T}.Report"/> the text so far (empty: starting again), and before it
/// what the model reasons. A preview that is only an <see cref="IProgress{T}"/> shows no reasoning.
/// </summary>
public interface IAnswerPreview : IProgress<string>
{
    /// <summary>The whole reasoning so far, from any thread.</summary>
    void ReportReasoning(string value);
}

/// <summary>For an answer nobody can read, such as JSON: passes on only the reasoning.</summary>
public sealed class ReasoningPreview(IAnswerPreview preview) : IAnswerPreview
{
    /// <summary>The same, or null when <paramref name="preview"/> shows no reasoning.</summary>
    public static ReasoningPreview? Of(IProgress<string>? preview) => preview is IAnswerPreview shown ? new ReasoningPreview(shown) : null;

    public void Report(string value)
    {
    }

    public void ReportReasoning(string value) => preview.ReportReasoning(value);
}
