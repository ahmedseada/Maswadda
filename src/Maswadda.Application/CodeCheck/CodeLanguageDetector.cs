using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>Model-free language identification for snippets, plus a per-line "looks like code" test.</summary>
public static partial class CodeLanguageDetector
{
    public const string PlainText = "text";

    private static readonly (string Language, Regex Pattern, int Weight)[] Features =
    [
        ("csharp", CSharpUsingRegex(), 4),
        ("csharp", new Regex(@"\b(?:public|private|protected|internal)\s+(?:static\s+|async\s+|override\s+|virtual\s+|sealed\s+)*(?:class|record|struct|interface|void|Task|string|int|bool|var)\b", RegexOptions.Compiled), 3),
        ("csharp", new Regex(@"\b(?:var\s+\w+\s*=|Console\.Write|namespace\s+[\w.]+|\bnew\s+List<|=>\s*[^;]*;|\basync\s+Task\b|\bawait\s+\w)", RegexOptions.Compiled), 2),
        ("csharp", new Regex(@"\b(?:string\??|int|bool|decimal|double|IEnumerable<\w+>|List<\w+>)\s+\w+\s*[=;,)]", RegexOptions.Compiled), 1),
        ("java", new Regex(@"\b(?:System\.out\.print|import\s+java\.|package\s+[a-z][\w.]*;|public\s+static\s+void\s+main\s*\(\s*String)", RegexOptions.Compiled), 5),
        ("java", new Regex(@"@Override\b|\bextends\s+\w+\s*\{|\bthrows\s+\w+", RegexOptions.Compiled), 2),
        ("python", new Regex(@"^\s*(?:def\s+\w+\s*\(.*\)\s*(?:->\s*[\w\[\], .]+)?:|class\s+\w+(?:\(.*\))?:|elif\s+.*:|from\s+[\w.]+\s+import\s+\w|import\s+[a-z_][\w.]*\s*$)", RegexOptions.Compiled | RegexOptions.Multiline), 4),
        ("python", new Regex(@"\bself\.\w+|\bprint\(|\bNone\b|\bTrue\b|\bFalse\b|^\s*#(?!include|region|endregion|if|pragma)", RegexOptions.Compiled | RegexOptions.Multiline), 1),
        ("javascript", new Regex(@"\b(?:function\s+\w*\s*\(|const\s+\w+\s*=|let\s+\w+\s*=|console\.log\(|require\(|module\.exports|document\.|addEventListener\()", RegexOptions.Compiled), 3),
        ("javascript", new Regex(@"=>\s*\{|\bexport\s+(?:default\s+)?(?:function|const|class)\b|\bimport\s+.+\s+from\s+['""]", RegexOptions.Compiled), 2),
        ("typescript", new Regex(@"\binterface\s+\w+\s*\{|\btype\s+\w+\s*=|:\s*(?:string|number|boolean|void|any|unknown)\b|\bas\s+(?:string|number|const)\b|<\w+>\(|\bimplements\s+\w+", RegexOptions.Compiled), 3),
        ("rust", new Regex(@"\bfn\s+\w+\s*(?:<[^>]*>)?\s*\(|\blet\s+mut\b|\bimpl\b|\bpub\s+(?:fn|struct|enum)\b|\bprintln!|\bOption<|\bResult<|\bmatch\s+\w+\s*\{|\buse\s+(?:std|crate)::", RegexOptions.Compiled), 4),
        ("rust", new Regex(@"&mut\s|\.unwrap\(\)|::new\(|->\s*\w", RegexOptions.Compiled), 1),
        ("go", new Regex(@"^package\s+\w+\s*$|\bfunc\s+(?:\([^)\n]*\)\s*)?\w+\s*\(|\bfmt\.(?:Print|Sprint|Errorf)", RegexOptions.Compiled | RegexOptions.Multiline), 4),
        ("go", new Regex(@"\w\s*:=\s|\bchan\s+\w|\bdefer\s+\w|\berr\s*!=\s*nil\b", RegexOptions.Compiled), 2),
        ("sql", new Regex(@"^\s*(?:SELECT\s.+\sFROM|INSERT\s+INTO|UPDATE\s+\w+\s+SET|DELETE\s+FROM|CREATE\s+TABLE)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline), 5),
        ("yaml", new Regex(@"^[\w\-]+:\s*$|^\s+[\w\-]+:\s+\S|^\s*-\s+[\w\-]+:\s", RegexOptions.Compiled | RegexOptions.Multiline), 1)
    ];

    /// <summary>Canonical language id for a code-card language, fence tag or alias ("cs" -> "csharp", "yml" -> "yaml").</summary>
    public static string Normalize(string? language)
    {
        string l = (language ?? string.Empty).Trim().ToLowerInvariant().TrimStart('.');
        return l switch
        {
            "" or "txt" or "plaintext" or "plain" or "log" or "output" or "console" => PlainText,
            "c#" or "cs" or "csharp" or "c-sharp" or "dotnet" => "csharp",
            "py" or "python3" or "python" => "python",
            "js" or "jsx" or "node" or "nodejs" or "mjs" or "cjs" or "javascript" => "javascript",
            "ts" or "tsx" or "typescript" => "typescript",
            "yml" or "yaml" => "yaml",
            "rs" or "rust" => "rust",
            "kt" or "kts" or "kotlin" => "kotlin",
            "sh" or "bash" or "shell" or "zsh" => "bash",
            "ps1" or "pwsh" or "powershell" => "powershell",
            "md" or "markdown" => "markdown",
            "jsonc" or "json" => "json",
            "xaml" or "xml" or "html" or "htm" => l == "htm" ? "html" : l,
            _ => l
        };
    }

    /// <summary>Language id for a file path by its extension (text when unknown).</summary>
    public static string FromExtension(string? path)
    {
        string ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".csx" => "csharp",
            ".py" => "python",
            ".js" or ".mjs" or ".cjs" or ".jsx" => "javascript",
            ".ts" or ".tsx" or ".mts" or ".cts" => "typescript",
            ".java" => "java",
            ".kt" or ".kts" => "kotlin",
            ".rs" => "rust",
            ".json" => "json",
            ".yml" or ".yaml" => "yaml",
            ".xml" or ".csproj" or ".props" or ".targets" => "xml",
            ".xaml" => "xaml",
            ".sql" => "sql",
            ".md" => "markdown",
            ".ps1" => "powershell",
            ".sh" => "bash",
            ".go" => "go",
            ".cpp" or ".cc" or ".hpp" or ".h" or ".c" => "cpp",
            ".razor" or ".cshtml" => "razor",
            ".html" or ".htm" => "html",
            ".css" => "css",
            _ => PlainText
        };
    }

    /// <summary>Best-guess language of <paramref name="code"/>; <see cref="PlainText"/> when nothing matches.</summary>
    public static string Detect(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return PlainText;
        }

        string trimmed = code.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using JsonDocument _ = JsonDocument.Parse(trimmed);
                return "json";
            }
            catch (JsonException)
            {
                // Not JSON: keep scoring.
            }
        }

        Dictionary<string, int> scores = Score(code);

        // YAML features are weak; only accept YAML when nothing looks like a programming language.
        if (scores.Count > 1)
        {
            scores.Remove("yaml");
        }

        if (scores.Count == 0)
        {
            return PlainText;
        }

        KeyValuePair<string, int> best = scores.OrderByDescending(kv => kv.Value).First();
        return best.Value >= 2 ? best.Key : PlainText;
    }

    /// <summary>
    /// The language of a card's code. A card is made with the default language (C#), so a declared programming language is
    /// kept unless the code clearly is another one; then that one is returned.
    /// </summary>
    public static string Resolve(string? declared, string? code)
    {
        string language = Normalize(declared);
        if (language is not ("csharp" or "java" or "python" or "javascript" or "rust" or "go") || string.IsNullOrWhiteSpace(code))
        {
            return language;
        }

        Dictionary<string, int> scores = Score(code);
        string detected = Detect(code);
        bool sameFamily = language == "javascript" && detected == "typescript";
        return !sameFamily && detected != language && scores.GetValueOrDefault(detected) >= 3 && scores[detected] > scores.GetValueOrDefault(language)
            ? detected
            : language;
    }

    private static Dictionary<string, int> Score(string code)
    {
        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string language, Regex pattern, int weight) in Features)
        {
            int hits = Math.Min(pattern.Matches(code).Count, 4);
            if (hits > 0)
            {
                scores[language] = scores.GetValueOrDefault(language) + (hits * weight);
            }
        }

        // TypeScript is JavaScript plus types: only call it TypeScript when type syntax shows up.
        if (scores.TryGetValue("typescript", out int ts))
        {
            scores["typescript"] = ts + scores.GetValueOrDefault("javascript");
        }

        return scores;
    }

    /// <summary>True when a single line looks like source code rather than prose.</summary>
    public static bool LooksLikeCodeLine(string line)
    {
        string t = line.Trim();
        if (t.Length == 0)
        {
            return false;
        }

        if (t is "{" or "}" or "};" or "});" or ")" or "]" or "end")
        {
            return true;
        }

        if (CodeLineStartRegex().IsMatch(t))
        {
            return true;
        }

        bool endsLikeCode = t.EndsWith(';') || t.EndsWith('{') || t.EndsWith('}') || t.EndsWith("):", StringComparison.Ordinal)
                            || t.EndsWith("=>", StringComparison.Ordinal) || t.EndsWith(',') && t.Contains('(');
        bool hasCodeTokens = CodeTokenRegex().IsMatch(t);
        int words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        bool prose = words >= 6 && (t.EndsWith('.') || t.EndsWith('?') || t.EndsWith('!')) && !t.EndsWith(");", StringComparison.Ordinal);
        return !prose && (endsLikeCode || (hasCodeTokens && words <= 12));
    }

    /// <summary>Fraction (0..1) of non-blank lines of <paramref name="text"/> that look like code.</summary>
    public static double CodeLikelihood(string text)
    {
        string[] lines = text.Split('\n').Where(l => l.Trim().Length > 0).ToArray();
        return lines.Length == 0 ? 0 : lines.Count(LooksLikeCodeLine) / (double)lines.Length;
    }

    [GeneratedRegex(@"^using\s+[A-Z][\w.]*;|^using\s+\w+\s*=", RegexOptions.Multiline)]
    private static partial Regex CSharpUsingRegex();

    [GeneratedRegex(@"^(?:public|private|protected|internal|static|async|def|class|function|const|let|var|import|from\s+\S+\s+import|using|return|if\s*\(|for\s*\(|foreach\s*\(|while\s*\(|switch\s*\(|fn|pub|impl|struct|enum|interface|namespace|package|#include|@\w+|try\s*[:{]|catch\s*\(|except\b|elif\b|else\s*[:{]|await|yield|throw|raise)\b")]
    private static partial Regex CodeLineStartRegex();

    [GeneratedRegex(@"[=!<>]=|=>|->|::|\+\+|&&|\|\||\w\(\)|\w\([^)]*\)\s*;|\w+\.\w+\(|\[\d+\]|^\s*//|/\*")]
    private static partial Regex CodeTokenRegex();
}
