using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// What card conversion needs of <see cref="CodeCheck.CodeLanguageDetector"/>, the app's one language detector: prose with
/// Markdown structure is "markdown" and anything else that is no code is "text".
/// </summary>
public static partial class CodeLanguageDetector
{
    public const string PlainText = "text";
    public const string Markdown = "markdown";

    /// <summary>Languages that mean "no syntax colouring", so dropping them loses nothing.</summary>
    public static bool IsPlain(string? language) =>
        string.IsNullOrWhiteSpace(language) ||
        language.Trim().ToLowerInvariant() is "text" or "plaintext" or "plain" or "txt" or "markdown" or "md" or "none";

    /// <summary>The canonical lower-case id for a language name ("C#" → "csharp", "yml" → "yaml", "js" → "javascript").</summary>
    public static string? Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        string id = language.Trim().ToLowerInvariant();
        return id switch
        {
            "c#" or "cs" => "csharp",
            "yml" => "yaml",
            "js" => "javascript",
            "ts" => "typescript",
            "py" => "python",
            "ps1" or "ps" or "pwsh" => "powershell",
            "sh" or "shell" or "zsh" => "bash",
            "md" => Markdown,
            "tex" => "latex",
            "txt" or "plaintext" or "plain" => PlainText,
            _ => id
        };
    }

    /// <summary>The detected language, or <see cref="PlainText"/> when nothing stands out.</summary>
    public static string Detect(string? text) =>
        CodeCheck.CodeLanguageDetector.DetectCard(text) is not PlainText and var found ? found
        : LooksLikeMarkdown(ContentText.Normalize(text).Trim()) ? Markdown : PlainText;

    /// <summary>A programming or data language when the signals are strong; null for prose (Markdown or plain).</summary>
    public static string? TryDetectCode(string? text) =>
        CodeCheck.CodeLanguageDetector.Detect(text) is not PlainText and var found ? found : null;

    /// <summary>True for text with Markdown structure: headings, lists, fences, tables or links.</summary>
    public static bool LooksLikeMarkdown(string text) => MarkdownSignals().IsMatch(text);

    [GeneratedRegex(@"(^|\n)(#{1,6}\s+\S|\s*[-*+]\s+\S|\s*\d+\.\s+\S|```|\|.+\|\s*\n\|\s*:?-{2,}|\[[^\]]+\]\(https?://)")]
    private static partial Regex MarkdownSignals();
}
