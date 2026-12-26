using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>Model-free language identification for snippets, plus a per-line "looks like code" test.</summary>
public static partial class CodeLanguageDetector
{
    public const string PlainText = "text";

    /// <summary>What a card holds besides programs; only <see cref="DetectCard"/> names it.</summary>
    public const string Markdown = "markdown";

    // Longer texts are judged by their beginning.
    private const int Judged = 30_000;

    private const RegexOptions Lines = RegexOptions.Compiled | RegexOptions.Multiline;

    private static readonly (string Language, Regex Pattern, int Weight)[] Features =
    [
        ("csharp", CSharpUsingRegex(), 4),
        ("csharp", new Regex(@"\b(?:public|private|protected|internal)\s+(?:static\s+|async\s+|override\s+|virtual\s+|sealed\s+|readonly\s+)*(?:class|record|struct|interface|void|Task|string|int|bool|var)\b", RegexOptions.Compiled), 3),
        ("csharp", new Regex(@"\bget;\s*(?:(?:private|protected|internal)\s+)?(?:set|init);|\bforeach\s*\(\s*var\b|\busing\s+var\b|^\s*///\s*<", Lines), 3),
        ("csharp", new Regex(@"\b(?:Console\.Write|namespace\s+[\w.]+|\bnew\s+List<|=>\s*[^;]*;|\basync\s+Task\b|nameof\()|\$""[^""\n]*\{", RegexOptions.Compiled), 2),
        ("csharp", new Regex(@"\b(?:var\s+\w+\s*=|await\s+\w|(?:string\??|int|bool|decimal|double|IEnumerable<\w+>|List<\w+>)\s+\w+\s*[=;,)])", RegexOptions.Compiled), 1),
        ("java", new Regex(@"\b(?:System\.out\.print|import\s+java[x]?\.|package\s+[a-z][\w.]*;|public\s+static\s+void\s+main\s*\(\s*String)", RegexOptions.Compiled), 5),
        ("java", new Regex(@"\b(?:public|private|protected)\s+(?:static\s+|final\s+)*(?:String|boolean|Integer|List<\w+>|Map<[^>]+>)\s+\w+", RegexOptions.Compiled), 3),
        ("java", new Regex(@"@(?:Override|Autowired|Entity|Service)\b|\bextends\s+\w+\s*\{|\bthrows\s+\w+|\bnew\s+\w+<>\(|\bString\s+\w+\s*[=;,)]", RegexOptions.Compiled), 2),
        ("python", new Regex(@"^\s*(?:(?:async\s+)?def\s+\w+\s*\(.*\)\s*(?:->\s*[\w\[\], .]+)?:|class\s+\w+(?:\(.*\))?:|elif\s+.*:|for\s+\w+(?:\s*,\s*\w+)*\s+in\s+.+:|from\s+[\w.]+\s+import\s+\w|import\s+[a-z_][\w.]*(?:\s+as\s+\w+)?\s*$)", Lines), 4),
        ("python", new Regex(@"\bself\.\w+|\bprint\(|(?:=|\breturn)\s*(?:None|True|False)\b|\bis\s+(?:not\s+)?None\b", RegexOptions.Compiled), 2),
        ("python", new Regex(@"^\s*(?:if|while)\s+[^{}]+:\s*$", Lines), 1),
        ("javascript", new Regex(@"\b(?:function\s+\w*\s*\(|const\s+(?:\w+|\{[^}]*\}|\[[^\]]*\])\s*=|let\s+\w+\s*=|console\.log\(|require\(|module\.exports|document\.\w+\(|addEventListener\()", RegexOptions.Compiled), 3),
        ("javascript", new Regex(@"=>\s*\{|\bexport\s+(?:default\s+)?(?:function|const|class)\b|\bimport\s+.+\s+from\s+['""]", RegexOptions.Compiled), 2),
        ("javascript", new Regex(@"\bvar\s+\w+\s*=|\bawait\s+\w|===", RegexOptions.Compiled), 1),
        ("typescript", new Regex(@"\binterface\s+\w+\s*\{\s*\w+\??\s*:|\b(?:type|enum)\s+\w+\s*=|[\w)?]\s*:\s*(?:string|number|boolean|void|any|unknown|never)(?:\[\])?\s*(?:[;,)={}|]|$)|\bas\s+const\b", Lines), 3),
        ("typescript", new Regex(@"\bimplements\s+\w+|\bas\s+(?:string|number)\b", RegexOptions.Compiled), 1),
        ("rust", new Regex(@"\bfn\s+\w+\s*(?:<[^>]*>)?\s*\(|\blet\s+mut\b|\bimpl(?:<[^>]*>)?\s+\w|\bpub\s+(?:fn|struct|enum)\b|\bprintln!|\bOption<|\bResult<[^>]*,|\bmatch\s+\w+\s*\{|\buse\s+(?:std|crate)::", RegexOptions.Compiled), 4),
        ("rust", new Regex(@"&mut\s|\.unwrap\(\)|::new\(|->\s*\w", RegexOptions.Compiled), 1),
        ("go", new Regex(@"^package\s+\w+\s*$|\bfunc\s+(?:\([^)\n]*\)\s*)?\w+\s*\(|\bfmt\.(?:Print|Sprint|Errorf)", Lines), 4),
        ("go", new Regex(@"\w\s*:=\s|\bchan\s+\w|\bdefer\s+\w|\berr\s*!=\s*nil\b", RegexOptions.Compiled), 2),
        ("cpp", new Regex(@"^\s*#\s*(?:include\s*[<""]|define\s+\w|ifn?def\s+\w|pragma\s+once)|\bstd::\w|\bc(?:out\s*<<|in\s*>>)", Lines), 5),
        ("cpp", new Regex(@"\bint\s+main\s*\(|\b(?:printf|scanf|malloc|sizeof)\s*\(|\b(?:char|void|int|float|struct\s+\w+)\s*\*\s*\w+|^\s*(?:public|private|protected):\s*$|\btemplate\s*<\s*typename\b", Lines), 3),
        ("sql", new Regex(@"^\s*(?:SELECT\s[\s\S]{1,600}?\sFROM|(?i:SELECT\s+(?:TOP\s+\d+\s+)?(?:\*|[\w.]+(?:\s*,\s*[\w.]+)+)\s+FROM|SELECT\s+[^;\n]+\sFROM\s+[\w.]+\s*(?:;|WHERE|ORDER\s+BY|GROUP\s+BY|LIMIT|(?:LEFT|INNER|RIGHT)?\s*JOIN)|INSERT\s+INTO|UPDATE\s+[\w.]+\s+SET\s|DELETE\s+FROM|(?:CREATE|ALTER|DROP)\s+(?:TABLE|VIEW|INDEX|PROCEDURE|DATABASE)))\b", Lines), 5),
        ("sql", new Regex(@"\b(?:INNER\s+JOIN|LEFT\s+JOIN|GROUP\s+BY|ORDER\s+BY|WHERE\s+[\w.]+\s*(?:=|<|>|IN\b|LIKE\b))", RegexOptions.Compiled), 1),
        ("css", new Regex(@"^\s*(?:@(?:media|keyframes|font-face)\b|:root\s*\{|--[\w-]+\s*:)|^\s*(?:[.#][\w-]+|body|html|\*|a|p|h[1-6]|div|span|ul|li|button|input|table)(?:[:\s,>+~.#\[][^{};\n]*)?\{\s*(?:[\w-]+\s*:|$)", Lines), 4),
        ("css", new Regex(@"(?:^|[{;])\s*(?:color|background(?:-\w+)?|margin(?:-\w+)?|padding(?:-\w+)?|font(?:-\w+)?|display|width|height|border(?:-\w+)*|position|gap|opacity)\s*:\s*[^;{}]+;", Lines), 2),
        ("powershell", new Regex(@"\b(?:Get|Set|New|Remove|Write|Invoke|Start|Stop|Import|Test|Add|Out|Select|Where|ForEach|Sort)-[A-Z]\w+|\$(?:_\.|env:|PSScriptRoot\b)|-ErrorAction\b", RegexOptions.Compiled), 3),
        ("powershell", new Regex(@"^\s*param\s*\(|\$\w+\s+-(?:eq|ne|gt|lt|like|match)\s", Lines), 2),
        ("powershell", new Regex(@"^\s*\$\w+\s*=", Lines), 1),
        ("bash", new Regex(@"^\s*(?:if\s+\[\[?\s|fi\s*$|done\s*$|esac\s*$)|;\s*(?:then|do)\b|\|\s*(?:grep|awk|sed|xargs)\s", Lines), 3),
        ("bash", new Regex(@"^\s*(?:\$\s+)?(?:sudo|apt|apt-get|echo|export|cd|mkdir|chmod|grep|curl|npm|npx|git|docker|dotnet|pip|ls|rm|cp|mv)\s+[\w./""'$~-]|""\$\w+""|\$\(\w", Lines), 1),
        ("jinja", new Regex(@"\{%-?\s*(?:for|if|set|block|extends|include|macro|else|elif|end\w+)\b", RegexOptions.Compiled), 8),
        ("mermaid", new Regex(@"\A(?:(?:flowchart|graph)\s+(?:TB|TD|BT|RL|LR)\b|(?:sequenceDiagram|classDiagram|stateDiagram(?:-v2)?|erDiagram|gantt|pie|mindmap|timeline|journey|gitGraph)[ \t]*(?:$|title|showData))", Lines), 20),
        ("latex", new Regex(@"\\(?:frac|sqrt|sum|int|alpha|beta|pi|begin|end|left|right|mathbb|cdot|infty)\b|\^\{|_\{", RegexOptions.Compiled), 1),
        ("php", new Regex(@"\A<\?php\b", RegexOptions.Compiled), 30),
        ("yaml", new Regex(@"^(?!default:)[a-z_][\w\-]*:\s*$|^\s+(?!default:)[\w\-]+:\s+\S|^\s*-\s+[\w\-]+:\s|\A---\s*$", Lines), 1)
    ];

    private static readonly (Regex Pattern, int Weight)[] MarkdownFeatures =
    [
        (new Regex(@"^```", Lines), 4),
        (new Regex(@"^\|?.*\|.*\n\s*\|?\s*:?-{2,}:?\s*\|", Lines), 4),
        (new Regex(@"^\s*[-*+]\s+\[[ xX]\]\s", Lines), 3),
        (new Regex(@"^#{2,6}\s+\S|(?:\A|\n\n)#\s+\S.*\n\n|\*\*[^*\n]+\*\*|\[[^\]\n]+\]\((?:https?://|mailto:)[^)\s]+\)", Lines), 2),
        (new Regex(@"^#\s+\S|^\s*(?:[-*+]|\d+[.)])\s+\S|^>\s+\S", Lines), 1)
    ];

    /// <summary>Canonical language id for a code-card language, fence tag or alias ("cs" -> "csharp", "yml" -> "yaml").</summary>
    public static string Normalize(string? language)
    {
        string l = (language ?? string.Empty).Trim().ToLowerInvariant().TrimStart('.');
        return l switch
        {
            "" or "txt" or "plaintext" or "plain" or "plain text" or "log" or "output" or "console" => PlainText,
            "c#" or "cs" or "csharp" or "c-sharp" or "dotnet" => "csharp",
            "py" or "python3" or "python" => "python",
            "js" or "jsx" or "node" or "nodejs" or "mjs" or "cjs" or "javascript" => "javascript",
            "ts" or "tsx" or "typescript" => "typescript",
            "yml" or "yaml" => "yaml",
            "rs" or "rust" => "rust",
            "kt" or "kts" or "kotlin" => "kotlin",
            "sh" or "bash" or "shell" or "zsh" => "bash",
            "ps1" or "ps" or "pwsh" or "powershell" => "powershell",
            "c++" or "c/c++" or "cc" or "cxx" or "hpp" or "cpp" => "cpp",
            "golang" or "go" => "go",
            "jinja2" or "j2" or "jinja" => "jinja",
            "tex" => "latex",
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
            ".xml" or ".csproj" or ".fsproj" or ".vbproj" or ".props" or ".targets" or ".slnx" or ".resx" or ".svg" => "xml",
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
    public static string Detect(string? code) => Best(Score(code), current: null);

    /// <summary>
    /// Like <see cref="Detect"/> for a whole card, which can also be Markdown. While somebody types,
    /// <paramref name="current"/> is what was found before: it stays until another language is clearly the better one.
    /// </summary>
    public static string DetectCard(string? text, string? current = null)
    {
        Dictionary<string, int> scores = Score(text);
        int markdown = string.IsNullOrWhiteSpace(text) ? 0 : MarkdownFeatures.Sum(f => Math.Min(f.Pattern.Matches(Beginning(text)).Count, 4) * f.Weight);
        if (markdown > 0)
        {
            scores[Markdown] = markdown;
        }

        return Best(scores, Normalize(current));
    }

    private static string Best(Dictionary<string, int> scores, string? current)
    {
        if (scores.Count == 0)
        {
            return PlainText;
        }

        KeyValuePair<string, int> best = scores.OrderByDescending(kv => kv.Value).First();
        if (current is not null && scores.TryGetValue(current, out int now) && best.Value < now + 2)
        {
            return current;
        }

        return best.Value >= 2 ? best.Key : PlainText;
    }

    /// <summary>
    /// The language of a card's code. Older cards were made as C# whatever they hold, so a declared programming language is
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

    private static string Beginning(string text)
    {
        string all = (text.Length > Judged * 2 ? text[..(Judged * 2)] : text).ReplaceLineEndings("\n").Trim();
        return all.Length > Judged ? all[..Judged] : all;
    }

    private static Dictionary<string, int> Score(string? code)
    {
        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(code))
        {
            return scores;
        }

        if (IsJson(code.Trim()))
        {
            scores["json"] = 30;
            return scores;
        }

        // Code quoted in a Markdown text says nothing about the text.
        string text = FencedCodeRegex().Replace(Beginning(code), string.Empty);
        foreach ((string language, Regex pattern, int weight) in Features)
        {
            int hits = Math.Min(pattern.Matches(text).Count, 4);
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

        if (text.StartsWith("#!", StringComparison.Ordinal))
        {
            string first = text.Split('\n')[0];
            scores[first.Contains("python", StringComparison.Ordinal) ? "python" : first.Contains("pwsh", StringComparison.Ordinal) ? "powershell" : first.Contains("node", StringComparison.Ordinal) ? "javascript" : "bash"] = 30;
        }
        else if (text[0] == '<' && !scores.ContainsKey("jinja") && TagRegex().Count(text) is > 0 and var tags)
        {
            scores[HtmlStartRegex().IsMatch(text) ? "html" : "xml"] = text.StartsWith("<?xml", StringComparison.Ordinal) || text.EndsWith('>') ? 30 : Math.Min(tags, 4) * 2;
        }
        else if (text[0] is '{' or '[' && JsonKeyRegex().Count(text) is > 0 and var keys)
        {
            // JSON with a mistake in it, or not finished yet.
            scores["json"] = Math.Min(keys, 4) * 3;
        }

        // Single YAML lines also occur in other languages; a whole YAML document does not.
        if (IsYamlDocument(text))
        {
            scores["yaml"] = 15;
        }
        else if (scores.Any(kv => kv.Key != "yaml" && kv.Value >= 2))
        {
            scores.Remove("yaml");
        }

        return scores;
    }

    private static bool IsJson(string text)
    {
        if (!(text.StartsWith('{') && text.EndsWith('}')) && !(text.StartsWith('[') && text.EndsWith(']')))
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>At least half of the lines are "key:" or "- key:", some are nested, and none ends as code or Markdown does.</summary>
    private static bool IsYamlDocument(string text)
    {
        string[] lines = [.. text.Split('\n').Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#'))];
        int keyed = lines.Count(l => YamlKeyRegex().IsMatch(l));
        return keyed >= 2 && keyed * 2 >= lines.Length
               && lines.Any(l => l[0] is ' ' or '-')
               && !lines.Any(l => l.TrimEnd() is [.., ';' or '{' or ','])
               && !text.Contains("\n## ", StringComparison.Ordinal);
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

    [GeneratedRegex(@"^(```+|~~~+)[^\n]*\n[\s\S]*?(?:^\1|\z)", RegexOptions.Multiline)]
    private static partial Regex FencedCodeRegex();

    [GeneratedRegex(@"</?[A-Za-z][\w:.-]*(?:\s[^<>]*)?/?>|<\?xml\b|<!DOCTYPE\b", RegexOptions.IgnoreCase)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\A<(?:!DOCTYPE\s+html|html|head|body|div|span|p|a|ul|ol|table|form|section|header|main|nav|button|input|script|style|h[1-6])\b", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlStartRegex();

    [GeneratedRegex(@"""[^""\n]*""\s*:")]
    private static partial Regex JsonKeyRegex();

    [GeneratedRegex(@"^\s*(?:- )?(?!(?:try|else|finally|except|default|public|private|protected|https?):)[\w.-]+:(?:\s|$)")]
    private static partial Regex YamlKeyRegex();

    [GeneratedRegex(@"^using\s+[A-Z][\w.]*;|^using\s+\w+\s*=", RegexOptions.Multiline)]
    private static partial Regex CSharpUsingRegex();

    [GeneratedRegex(@"^(?:public|private|protected|internal|static|async|def|class|function|const|let|var|import|from\s+\S+\s+import|using|return|if\s*\(|for\s*\(|foreach\s*\(|while\s*\(|switch\s*\(|fn|pub|impl|struct|enum|interface|namespace|package|#include|@\w+|try\s*[:{]|catch\s*\(|except\b|elif\b|else\s*[:{]|await|yield|throw|raise)\b")]
    private static partial Regex CodeLineStartRegex();

    [GeneratedRegex(@"[=!<>]=|=>|->|::|\+\+|&&|\|\||\w\(\)|\w\([^)]*\)\s*;|\w+\.\w+\(|\[\d+\]|^\s*//|/\*")]
    private static partial Regex CodeTokenRegex();
}
