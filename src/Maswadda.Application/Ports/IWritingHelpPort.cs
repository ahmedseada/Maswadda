namespace Maswadda.Application.Ports;

/// <summary>Help with a card's own text, in the text's language (Arabic or English), on the user's chat model.</summary>
public interface IWritingHelpPort
{
    /// <summary>
    /// The text with its spelling and grammar corrected, meaning and style kept (W10); the same text when nothing is wrong.
    /// A text too long to come back whole fails instead of losing its end.
    /// </summary>
    Task<AiResult<string>> CorrectAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default);

    /// <summary>A simpler explanation of the text with one example, in the text's language (L5).</summary>
    Task<AiResult<string>> ExplainSimplyAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default);
}
