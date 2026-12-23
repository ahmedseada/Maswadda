using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Ports;

namespace Maswadda.Application.CodeCheck;

/// <summary>Result of a snippet syntax check. <see cref="IsSupported"/> is false when no checker exists for the language.</summary>
public sealed record SnippetSyntaxResult(
    string Language,
    bool IsSupported,
    bool IsValid,
    string Summary,
    IReadOnlyList<CodeDiagnostic> Diagnostics);

/// <summary>
/// Syntax check for generated snippets: C# through the existing <see cref="ICodeSyntaxVerifierPort"/> (Roslyn in the app),
/// JSON through System.Text.Json, and light, model-free checks for YAML, Python and JavaScript/TypeScript (brackets,
/// strings, comments, Python indentation and colons, YAML tabs/quotes/indentation).
/// </summary>
public sealed partial class SnippetSyntaxChecker
{
    private readonly ICodeSyntaxVerifierPort? _csharp;

    public SnippetSyntaxChecker(ICodeSyntaxVerifierPort? csharp = null)
    {
        _csharp = csharp;
    }

    /// <summary>Checks <paramref name="code"/> as <paramref name="language"/> (any alias: cs, py, js, yml...).</summary>
    public SnippetSyntaxResult Check(string code, string? language)
    {
        string lang = CodeLanguageDetector.Normalize(language);
        if (string.IsNullOrWhiteSpace(code))
        {
            return new SnippetSyntaxResult(lang, true, false, "✖ Empty snippet", []);
        }

        return lang switch
        {
            "csharp" => CheckCSharp(code),
            "json" => CheckJson(code),
            "yaml" => Summarize(lang, "YAML (light check)", CheckYaml(code)),
            "python" => Summarize(lang, "Python (light check)", CheckPython(code)),
            "javascript" or "typescript" => Summarize(lang, (lang == "typescript" ? "TypeScript" : "JavaScript") + " (light check)", CheckCLike(code, jsStrings: true)),
            _ => new SnippetSyntaxResult(lang, false, true, $"No syntax checker for '{lang}'; not checked.", [])
        };
    }

    private SnippetSyntaxResult CheckCSharp(string code)
    {
        if (_csharp is null)
        {
            return Summarize("csharp", "C# (brackets only)", CheckCLike(code, jsStrings: false));
        }

        CodeSyntaxCheckResult r = _csharp.VerifyCSharpSyntax(code);
        return new SnippetSyntaxResult("csharp", true, r.IsValid, r.Summary.Replace("⚠", "✖", StringComparison.Ordinal), r.Diagnostics);
    }

    private static SnippetSyntaxResult CheckJson(string code)
    {
        try
        {
            using JsonDocument _ = JsonDocument.Parse(code, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            return new SnippetSyntaxResult("json", true, true, "✓ JSON syntax OK", []);
        }
        catch (JsonException ex)
        {
            int line = (int)(ex.LineNumber ?? 0) + 1;
            int col = (int)(ex.BytePositionInLine ?? 0) + 1;
            string message = ex.Message.Split(" Path:", 2)[0].Split(" LineNumber:", 2)[0].Trim();
            return new SnippetSyntaxResult("json", true, false, $"✖ JSON error at L{line}: {message}",
                [new CodeDiagnostic(line, col, "Error", "JSON", message)]);
        }
    }

    private static SnippetSyntaxResult Summarize(string language, string name, List<CodeDiagnostic> diagnostics)
    {
        CodeDiagnostic? firstError = diagnostics.FirstOrDefault(d => d.Severity == "Error");
        int errors = diagnostics.Count(d => d.Severity == "Error");
        string summary = firstError is null
            ? diagnostics.Count == 0 ? $"✓ {name}: no problems found" : $"✓ {name}: {diagnostics.Count} warning(s), first at L{diagnostics[0].Line}: {diagnostics[0].Message}"
            : $"✖ {name}: {errors} error(s), first at L{firstError.Line}: {firstError.Message}";
        return new SnippetSyntaxResult(language, true, firstError is null, summary, diagnostics.Take(20).ToList());
    }

    /// <summary>Brackets, strings and comments for C-like languages (JS/TS template literals and regex literals included).</summary>
    internal static List<CodeDiagnostic> CheckCLike(string code, bool jsStrings)
    {
        var diagnostics = new List<CodeDiagnostic>();
        var stack = new Stack<(char Open, int Line, int Col)>();
        string text = code.Replace("\r\n", "\n", StringComparison.Ordinal);
        int line = 1;
        int lineStart = 0;
        int i = 0;
        char prevSignificant = '\0';

        int Col(int index) => index - lineStart + 1;

        void NewLinesIn(int from, int to)
        {
            for (int k = from; k < to && k < text.Length; k++)
            {
                if (text[k] == '\n')
                {
                    line++;
                    lineStart = k + 1;
                }
            }
        }

        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++;
                lineStart = i + 1;
                i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    diagnostics.Add(new CodeDiagnostic(line, Col(i), "Error", "SYN001", "Unterminated /* comment."));
                    break;
                }

                NewLinesIn(i, end);
                i = end + 2;
                continue;
            }

            if (c is '"' or '\'' || (jsStrings && c == '`'))
            {
                int startLine = line;
                int startCol = Col(i);
                if (!jsStrings && c == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
                {
                    int close = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        diagnostics.Add(new CodeDiagnostic(startLine, startCol, "Error", "SYN002", "Unterminated raw string literal."));
                        break;
                    }

                    NewLinesIn(i, close);
                    i = close + 3;
                    prevSignificant = '"';
                    continue;
                }

                bool verbatim = !jsStrings && c == '"' && i > 0 && text[i - 1] == '@';
                bool multiline = verbatim || c == '`';
                i++;
                bool closed = false;
                while (i < text.Length)
                {
                    char s = text[i];
                    if (s == '\\' && !verbatim)
                    {
                        i += 2;
                        continue;
                    }

                    if (verbatim && s == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }

                    if (c == '`' && s == '$' && i + 1 < text.Length && text[i + 1] == '{')
                    {
                        int depth = 1;
                        int exprStart = i;
                        i += 2;
                        while (i < text.Length && depth > 0)
                        {
                            depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
                            i++;
                        }

                        NewLinesIn(exprStart, i);
                        continue;
                    }

                    if (s == c)
                    {
                        closed = true;
                        i++;
                        break;
                    }

                    if (s == '\n')
                    {
                        if (!multiline)
                        {
                            break;
                        }

                        line++;
                        lineStart = i + 1;
                    }

                    i++;
                }

                if (!closed)
                {
                    diagnostics.Add(new CodeDiagnostic(startLine, startCol, "Error", "SYN003", $"Unterminated string starting with {c}."));
                }

                prevSignificant = 'a';
                continue;
            }

            if (jsStrings && c == '/' && IsRegexStart(prevSignificant))
            {
                i++;
                bool inClass = false;
                while (i < text.Length && text[i] != '\n')
                {
                    char r = text[i];
                    if (r == '\\')
                    {
                        i += 2;
                        continue;
                    }

                    if (r == '[')
                    {
                        inClass = true;
                    }
                    else if (r == ']')
                    {
                        inClass = false;
                    }
                    else if (r == '/' && !inClass)
                    {
                        break;
                    }

                    i++;
                }

                i++;
                prevSignificant = 'a';
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                stack.Push((c, line, Col(i)));
            }
            else if (c is ')' or ']' or '}')
            {
                char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                if (stack.Count == 0)
                {
                    diagnostics.Add(new CodeDiagnostic(line, Col(i), "Error", "SYN004", $"Unexpected '{c}' with no matching opener."));
                }
                else if (stack.Peek().Open != expected)
                {
                    (char open, int openLine, _) = stack.Pop();
                    diagnostics.Add(new CodeDiagnostic(line, Col(i), "Error", "SYN005", $"'{c}' closes '{open}' opened at L{openLine}."));
                }
                else
                {
                    stack.Pop();
                }
            }

            if (!char.IsWhiteSpace(c))
            {
                prevSignificant = char.IsLetterOrDigit(c) || c is '_' or ')' or ']' or '$' ? 'a' : c;
            }

            i++;
        }

        foreach ((char open, int openLine, int openCol) in stack.Reverse())
        {
            diagnostics.Add(new CodeDiagnostic(openLine, openCol, "Error", "SYN006", $"'{open}' opened here is never closed."));
        }

        return diagnostics.OrderBy(d => d.Line).ToList();
    }

    private static bool IsRegexStart(char prev) =>
        prev is '\0' or '(' or ',' or '=' or ':' or '[' or '!' or '&' or '|' or '?' or '{' or '}' or ';' or '+' or '-' or '*' or '%' or '<' or '>' or '~' or '^';

    /// <summary>Python: brackets, strings (incl. triple quotes), missing ':' on block statements and indentation rules.</summary>
    internal static List<CodeDiagnostic> CheckPython(string code)
    {
        var diagnostics = new List<CodeDiagnostic>();
        string[] lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var brackets = new Stack<(char Open, int Line)>();
        var indents = new Stack<int>();
        indents.Push(0);
        bool expectIndent = false;
        int expectIndentFrom = 0;
        string? tripleQuote = null;
        int tripleStart = 0;
        bool continuation = false;
        bool sawTabs = false;
        bool sawSpaces = false;

        for (int n = 0; n < lines.Length; n++)
        {
            string raw = lines[n];
            int lineNo = n + 1;

            if (tripleQuote is not null)
            {
                int close = raw.IndexOf(tripleQuote, StringComparison.Ordinal);
                if (close < 0)
                {
                    continue;
                }

                tripleQuote = null;
                raw = new string(' ', close + 3) + raw[(close + 3)..];
                if (raw.Trim().Length == 0)
                {
                    continue;
                }
            }
            else if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#'))
            {
                continue;
            }

            bool logicalStart = brackets.Count == 0 && !continuation;
            if (logicalStart)
            {
                int indent = 0;
                foreach (char ch in raw)
                {
                    if (ch == ' ')
                    {
                        indent++;
                        sawSpaces = true;
                    }
                    else if (ch == '\t')
                    {
                        indent += 8 - (indent % 8);
                        sawTabs = true;
                    }
                    else
                    {
                        break;
                    }
                }

                if (expectIndent)
                {
                    if (indent <= indents.Peek())
                    {
                        diagnostics.Add(new CodeDiagnostic(lineNo, 1, "Error", "PY001", $"Expected an indented block after L{expectIndentFrom}."));
                    }
                    else
                    {
                        indents.Push(indent);
                    }

                    expectIndent = false;
                }
                else if (indent > indents.Peek())
                {
                    diagnostics.Add(new CodeDiagnostic(lineNo, 1, "Error", "PY002", "Unexpected indent."));
                    indents.Push(indent);
                }
                else
                {
                    while (indent < indents.Peek())
                    {
                        indents.Pop();
                    }

                    if (indent != indents.Peek())
                    {
                        diagnostics.Add(new CodeDiagnostic(lineNo, 1, "Error", "PY003", "Unindent does not match any outer indentation level."));
                        indents.Push(indent);
                    }
                }
            }

            // Scan strings, comments and brackets; keep a copy with strings blanked out.
            var sb = new StringBuilder();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '#')
                {
                    break;
                }

                if (c is '"' or '\'')
                {
                    string triple = new(c, 3);
                    if (i + 2 < raw.Length && string.CompareOrdinal(raw, i, triple, 0, 3) == 0)
                    {
                        int close = raw.IndexOf(triple, i + 3, StringComparison.Ordinal);
                        sb.Append("\"\"");
                        if (close < 0)
                        {
                            tripleQuote = triple;
                            tripleStart = lineNo;
                            break;
                        }

                        i = close + 2;
                        continue;
                    }

                    int j = i + 1;
                    bool closed = false;
                    while (j < raw.Length)
                    {
                        if (raw[j] == '\\')
                        {
                            j += 2;
                            continue;
                        }

                        if (raw[j] == c)
                        {
                            closed = true;
                            break;
                        }

                        j++;
                    }

                    if (!closed)
                    {
                        diagnostics.Add(new CodeDiagnostic(lineNo, i + 1, "Error", "PY004", "Unterminated string literal."));
                    }

                    sb.Append("\"\"");
                    i = closed ? j : raw.Length;
                    continue;
                }

                if (c is '(' or '[' or '{')
                {
                    brackets.Push((c, lineNo));
                }
                else if (c is ')' or ']' or '}')
                {
                    char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                    if (brackets.Count == 0)
                    {
                        diagnostics.Add(new CodeDiagnostic(lineNo, i + 1, "Error", "PY005", $"Unmatched '{c}'."));
                    }
                    else if (brackets.Peek().Open != expected)
                    {
                        (char open, int openLine) = brackets.Pop();
                        diagnostics.Add(new CodeDiagnostic(lineNo, i + 1, "Error", "PY006", $"'{c}' does not match '{open}' opened at L{openLine}."));
                    }
                    else
                    {
                        brackets.Pop();
                    }
                }

                sb.Append(c);
            }

            string scanned = sb.ToString().TrimEnd();
            continuation = scanned.EndsWith('\\');

            if (logicalStart && brackets.Count == 0 && !continuation && tripleQuote is null)
            {
                string statement = scanned.Trim();
                Match block = PythonBlockRegex().Match(statement);
                if (block.Success)
                {
                    if (statement.EndsWith(':'))
                    {
                        expectIndent = true;
                        expectIndentFrom = lineNo;
                    }
                    else if (!PythonInlineBodyRegex().IsMatch(statement))
                    {
                        diagnostics.Add(new CodeDiagnostic(lineNo, statement.Length, "Error", "PY007", $"Expected ':' at the end of the '{block.Groups["kw"].Value}' line."));
                    }
                }
            }
        }

        if (tripleQuote is not null)
        {
            diagnostics.Add(new CodeDiagnostic(tripleStart, 1, "Error", "PY008", "Unterminated triple-quoted string."));
        }

        foreach ((char open, int openLine) in brackets.Reverse())
        {
            diagnostics.Add(new CodeDiagnostic(openLine, 1, "Error", "PY009", $"'{open}' was never closed."));
        }

        if (expectIndent)
        {
            diagnostics.Add(new CodeDiagnostic(expectIndentFrom, 1, "Error", "PY001", $"Expected an indented block after L{expectIndentFrom}."));
        }

        if (sawTabs && sawSpaces)
        {
            diagnostics.Add(new CodeDiagnostic(1, 1, "Warning", "PY010", "Mixes tabs and spaces for indentation."));
        }

        return diagnostics.OrderBy(d => d.Line).ToList();
    }

    /// <summary>YAML: tabs in indentation, unclosed quotes, unbalanced flow brackets and dedents to an unknown level.</summary>
    internal static List<CodeDiagnostic> CheckYaml(string code)
    {
        var diagnostics = new List<CodeDiagnostic>();
        string[] lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var indents = new List<int> { 0 };
        int? blockScalarIndent = null;

        for (int n = 0; n < lines.Length; n++)
        {
            string raw = lines[n];
            int lineNo = n + 1;
            string trimmed = raw.Trim();
            int indent = raw.Length - raw.TrimStart(' ').Length;

            if (blockScalarIndent is int scalar)
            {
                if (trimmed.Length == 0 || indent > scalar)
                {
                    continue;
                }

                blockScalarIndent = null;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed is "---" or "...")
            {
                continue;
            }

            if (raw.TrimStart(' ').StartsWith('\t'))
            {
                diagnostics.Add(new CodeDiagnostic(lineNo, indent + 1, "Error", "YAML001", "Tabs are not allowed for indentation in YAML."));
                continue;
            }

            if (indent < indents[^1])
            {
                while (indents.Count > 1 && indent < indents[^1])
                {
                    indents.RemoveAt(indents.Count - 1);
                }

                if (indent != indents[^1])
                {
                    diagnostics.Add(new CodeDiagnostic(lineNo, indent + 1, "Error", "YAML002", "Bad indentation: this line does not line up with any parent level."));
                    indents.Add(indent);
                }
            }
            else if (indent > indents[^1])
            {
                indents.Add(indent);
            }

            string content = StripYamlComment(trimmed);
            bool inSingle = false;
            bool inDouble = false;
            int flow = 0;
            for (int i = 0; i < content.Length; i++)
            {
                char c = content[i];
                if (c == '\\' && inDouble)
                {
                    i++;
                    continue;
                }

                if (c == '"' && !inSingle)
                {
                    inDouble = !inDouble;
                }
                else if (c == '\'' && !inDouble)
                {
                    if (inSingle && i + 1 < content.Length && content[i + 1] == '\'')
                    {
                        i++;
                        continue;
                    }

                    // An apostrophe inside a plain scalar (it's, don't) is not a quote.
                    if (!inSingle && i > 0 && char.IsLetterOrDigit(content[i - 1]))
                    {
                        continue;
                    }

                    inSingle = !inSingle;
                }
                else if (!inSingle && !inDouble)
                {
                    flow += c is '[' or '{' ? 1 : c is ']' or '}' ? -1 : 0;
                }
            }

            if (inSingle || inDouble)
            {
                diagnostics.Add(new CodeDiagnostic(lineNo, 1, "Error", "YAML003", "Unclosed quote on this line."));
            }
            else if (flow != 0 && (content.StartsWith('[') || content.StartsWith('{')
                                   || content.Contains(": [", StringComparison.Ordinal) || content.Contains(": {", StringComparison.Ordinal)))
            {
                diagnostics.Add(new CodeDiagnostic(lineNo, 1, "Error", "YAML004", "Unbalanced [ ] or { } in a flow collection."));
            }

            if (YamlBlockScalarRegex().IsMatch(content))
            {
                blockScalarIndent = indent;
            }
        }

        return diagnostics;
    }

    private static string StripYamlComment(string line)
    {
        bool inSingle = false;
        bool inDouble = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (c == '\'' && !inDouble && (inSingle || i == 0 || !char.IsLetterOrDigit(line[i - 1])))
            {
                inSingle = !inSingle;
            }
            else if (c == '#' && !inSingle && !inDouble && (i == 0 || line[i - 1] == ' '))
            {
                return line[..i].TrimEnd();
            }
        }

        return line;
    }

    [GeneratedRegex(@"^(?<kw>(?:async\s+)?def|class|if|elif|else|(?:async\s+)?for|while|try|except|finally|(?:async\s+)?with|match(?=\s+[^=\s])|case(?=\s+[^=\s]))\b")]
    private static partial Regex PythonBlockRegex();

    [GeneratedRegex(@"^(?:(?:async\s+)?def|class|if|elif|else|for|while|try|except|finally|with)\b[^#]*:\s*\S")]
    private static partial Regex PythonInlineBodyRegex();

    [GeneratedRegex(@":\s*[|>][+-]?\d*\s*$|^-\s*[|>][+-]?\d*\s*$")]
    private static partial Regex YamlBlockScalarRegex();
}
