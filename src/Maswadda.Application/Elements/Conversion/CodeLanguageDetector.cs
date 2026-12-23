using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Guesses the language of a piece of text for Code cards. Conservative: it only names a programming language on clear
/// signals; prose with Markdown structure is "markdown" and anything else is "text".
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
    public static string Detect(string? text)
    {
        string source = ContentText.Normalize(text).Trim();
        if (source.Length == 0)
        {
            return PlainText;
        }

        return TryDetectCode(source) ?? (LooksLikeMarkdown(source) ? Markdown : PlainText);
    }

    /// <summary>A programming or data language when the signals are strong; null for prose (Markdown or plain).</summary>
    public static string? TryDetectCode(string? text)
    {
        string source = ContentText.Normalize(text).Trim();
        if (source.Length == 0)
        {
            return null;
        }

        if (source[0] is '{' or '[' && IsJson(source))
        {
            return "json";
        }

        string firstLine = source.Split('\n')[0].Trim();
        if (MermaidStart().IsMatch(firstLine))
        {
            return "mermaid";
        }

        if (source.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            return "xml";
        }

        if (HtmlStart().IsMatch(source))
        {
            return "html";
        }

        if (source.StartsWith("#!", StringComparison.Ordinal))
        {
            return source.Contains("python", StringComparison.Ordinal) ? "python" : source.Contains("pwsh", StringComparison.Ordinal) ? "powershell" : "bash";
        }

        int score(Regex regex) => regex.Matches(source).Count;
        var scores = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["csharp"] = score(CSharpSignals()),
            ["sql"] = score(SqlSignals()),
            ["python"] = score(PythonSignals()),
            ["javascript"] = score(JavaScriptSignals()),
            ["typescript"] = score(TypeScriptSignals()),
            ["powershell"] = score(PowerShellSignals()),
            ["css"] = score(CssSignals()),
            ["latex"] = score(LatexSignals())
        };

        if (scores["typescript"] > 0)
        {
            scores["typescript"] += scores["javascript"];
        }

        KeyValuePair<string, int> best = scores.OrderByDescending(p => p.Value).First();
        if (best.Value >= 2 || (best.Value == 1 && LooksStructuredLikeCode(source)))
        {
            return best.Key;
        }

        if (YamlDocument().IsMatch(source) && !LooksLikeMarkdown(source) && LooksLikeYaml(source))
        {
            return "yaml";
        }

        return null;
    }

    /// <summary>True for text with Markdown structure: headings, lists, fences, tables or links.</summary>
    public static bool LooksLikeMarkdown(string text) => MarkdownSignals().IsMatch(text);

    private static bool IsJson(string source)
    {
        try
        {
            using JsonDocument _ = JsonDocument.Parse(source);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool LooksStructuredLikeCode(string source) =>
        source.Contains(';', StringComparison.Ordinal) || source.Contains('{', StringComparison.Ordinal) ||
        source.Contains("=>", StringComparison.Ordinal) || source.Contains("()", StringComparison.Ordinal);

    private static bool LooksLikeYaml(string source)
    {
        string[] lines = source.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int keyed = lines.Count(l => YamlKeyLine().IsMatch(l));
        bool nested = lines.Any(l => l.StartsWith("  ", StringComparison.Ordinal) || l.TrimStart().StartsWith("- ", StringComparison.Ordinal));
        return keyed >= 2 && nested && keyed * 2 >= lines.Length;
    }

    [GeneratedRegex(@"^(flowchart|graph|sequenceDiagram|classDiagram|stateDiagram(-v2)?|erDiagram|gantt|pie|mindmap|timeline|journey|gitGraph)\b")]
    private static partial Regex MermaidStart();

    [GeneratedRegex(@"^\s*<(!DOCTYPE\s+html|html|head|body|div|span|p|ul|table)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlStart();

    [GeneratedRegex(@"\b(using\s+System|namespace\s+\w|public\s+(sealed\s+|static\s+|async\s+)*(class|record|interface|void|int|string|Task)\b|private\s+(readonly\s+)?\w+|var\s+\w+\s*=|Console\.Write|async\s+Task|\bnew\s+\w+\(\)|get;\s*set;)")]
    private static partial Regex CSharpSignals();

    [GeneratedRegex(@"\b(SELECT\s+.+\s+FROM|INSERT\s+INTO|UPDATE\s+\w+\s+SET|DELETE\s+FROM|CREATE\s+TABLE|ALTER\s+TABLE|INNER\s+JOIN|LEFT\s+JOIN|WHERE\s+\w+\s*=|GROUP\s+BY|ORDER\s+BY)\b")]
    private static partial Regex SqlSignals();

    [GeneratedRegex(@"(^|\n)\s*(def\s+\w+\(.*\)\s*:|import\s+\w+|from\s+\w+(\.\w+)*\s+import|class\s+\w+(\(.*\))?\s*:|if\s+__name__\s*==|print\(|elif\s)")]
    private static partial Regex PythonSignals();

    [GeneratedRegex(@"(\bfunction\s+\w*\s*\(|\bconst\s+\w+\s*=|\blet\s+\w+\s*=|=>\s*[{(]|console\.log\(|\brequire\(|\bexport\s+(default\s+)?(function|const|class)|document\.\w+)")]
    private static partial Regex JavaScriptSignals();

    [GeneratedRegex(@"(\binterface\s+\w+\s*\{|:\s*(string|number|boolean)\b[;,)=]|\bimport\s+\{[^}]*\}\s+from\s+'|\btype\s+\w+\s*=)")]
    private static partial Regex TypeScriptSignals();

    [GeneratedRegex(@"(\$\w+\s*=|\b(Get|Set|New|Remove|Write|Invoke|Start|Stop)-[A-Z]\w+|\bparam\s*\(|-ErrorAction\b|\|\s*Where-Object|\|\s*ForEach-Object)")]
    private static partial Regex PowerShellSignals();

    [GeneratedRegex(@"(^|\n)\s*[.#]?[\w-]+(\s*[,>+~]\s*[.#]?[\w-]+)*\s*\{\s*(\n\s*)?[\w-]+\s*:\s*[^;]+;")]
    private static partial Regex CssSignals();

    [GeneratedRegex(@"(\\(frac|sqrt|sum|int|alpha|beta|pi|begin|end|left|right|mathbb|cdot|infty)\b|\^\{|_\{)")]
    private static partial Regex LatexSignals();

    [GeneratedRegex(@"^[\w-]+:\s*.*$", RegexOptions.Multiline)]
    private static partial Regex YamlDocument();

    [GeneratedRegex(@"^\s*(- )?[\w-]+:(\s|$)")]
    private static partial Regex YamlKeyLine();

    [GeneratedRegex(@"(^|\n)(#{1,6}\s+\S|\s*[-*+]\s+\S|\s*\d+\.\s+\S|```|\|.+\|\s*\n\|\s*:?-{2,}|\[[^\]]+\]\(https?://)")]
    private static partial Regex MarkdownSignals();
}
