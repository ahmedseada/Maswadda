using System.Globalization;
using System.Text;
using System.Text.Json;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Maswadda.Application.Elements;

/// <summary>The syntax check a Code card's language gets (none for Markdown, Jinja, plain text and unknown languages).</summary>
public enum CodeCheckLanguage
{
    None = 0,

    /// <summary>The Roslyn-based C# verifier (<see cref="ICodeSyntaxVerifierPort"/>).</summary>
    CSharp = 1,

    Json = 2,
    Yaml = 3,
    Python = 4,
    JavaScript = 5
}

/// <summary>Languages of Code cards: the ones to choose from, their names, and which check applies.</summary>
public static class CodeLanguages
{
    /// <summary>What a card stored without a language is.</summary>
    public const string Default = "csharp";

    /// <summary>Not a language: the card finds its own (<see cref="AutoCodeLanguage"/>). Only a choice and a setting, never stored as a card's language.</summary>
    public const string Auto = "auto";

    public const string PlainText = "plaintext";
    public const string Markdown = "markdown";

    /// <summary>The languages to choose from: the stored id and the name people write. "Java" comes before "JavaScript", so typing it finds it.</summary>
    public static IReadOnlyList<(string Id, string Name)> All { get; } =
    [
        (Markdown, "Markdown"),
        (PlainText, "Plain text"),
        ("csharp", "C#"),
        ("java", "Java"),
        ("javascript", "JavaScript"),
        ("typescript", "TypeScript"),
        ("python", "Python"),
        ("go", "Go"),
        ("rust", "Rust"),
        ("cpp", "C/C++"),
        ("sql", "SQL"),
        ("json", "JSON"),
        ("yaml", "YAML"),
        ("html", "HTML"),
        ("xml", "XML"),
        ("css", "CSS"),
        ("powershell", "PowerShell"),
        ("bash", "Bash"),
        ("jinja", "Jinja")
    ];

    private static readonly Dictionary<string, string> Names = new (string Id, string Name)[]
        {
            ("mermaid", "Mermaid"), ("latex", "LaTeX"), ("php", "PHP"), ("c", "C"), ("kotlin", "Kotlin"), ("swift", "Swift"), ("ruby", "Ruby"), ("xaml", "XAML"),
            ("razor", "Razor"), ("tsx", "TSX"), ("scss", "SCSS"), ("less", "Less")
        }
        .Concat(All)
        .ToDictionary(l => l.Id, l => l.Name, StringComparer.Ordinal);

    /// <summary>The name people write ("C#"); a language that is not listed keeps its own.</summary>
    public static string NameOf(string? language) => Names.GetValueOrDefault(IdOf(Normalize(language)), language?.Trim() ?? string.Empty);

    /// <summary>
    /// The id to store for a chosen or typed language, file type or file name ("C#", "py", ".kt", "app.csproj"). One that is not
    /// known stays as it was typed ("Terraform", ".proto", "Dockerfile"); the card is then plain code without a check.
    /// </summary>
    public static string IdOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string typed = name.Trim();
        return Known(typed) ?? (typed.Contains('.') ? Known(Path.GetExtension(typed)) ?? FileType(typed) : null) ?? typed;
    }

    private static string? Known(string name)
    {
        string plain = name.ToLowerInvariant().TrimStart('.');
        if (plain.Length == 0 || Names.ContainsKey(plain))
        {
            return plain.Length == 0 ? null : plain;
        }

        string id = CodeLanguageDetector.Normalize(plain);
        return id == CodeLanguageDetector.PlainText ? PlainText : Names.ContainsKey(id) ? id : null;
    }

    private static string? FileType(string file) =>
        CodeLanguageDetector.FromExtension(file) is not CodeLanguageDetector.PlainText and var id ? id : null;

    public static string Normalize(string? language) =>
        string.IsNullOrWhiteSpace(language) ? Default : language.Trim().ToLowerInvariant();

    public static CodeCheckLanguage CheckerFor(string? language) => Normalize(language) switch
    {
        "csharp" or "cs" or "c#" => CodeCheckLanguage.CSharp,
        "json" or "jsonc" or "json5" => CodeCheckLanguage.Json,
        "yaml" or "yml" => CodeCheckLanguage.Yaml,
        "python" or "py" or "python3" => CodeCheckLanguage.Python,
        "javascript" or "js" or "jsx" or "mjs" or "cjs" or "typescript" or "ts" or "tsx" => CodeCheckLanguage.JavaScript,
        _ => CodeCheckLanguage.None
    };

    public static bool IsMarkdown(string? language) => Normalize(language) is Markdown or "md";

    public static bool IsJson(string? language) => CheckerFor(language) == CodeCheckLanguage.Json;

    public static bool IsJinja(string? language) => Normalize(language) is "jinja" or "jinja2" or "j2";
}

/// <summary>
/// Model-free syntax checks for the Code card's languages other than C#: JSON (System.Text.Json) and YAML (YamlDotNet)
/// are full parsers; Python and JavaScript/TypeScript are light checks (brackets, strings, comments; for Python also
/// block colons and indentation). Line and column numbers are 1-based.
/// </summary>
public static class LightSyntaxChecker
{
    private const int MaxListedProblems = 50;

    private static readonly HashSet<string> PythonBlockKeywords =
        ["if", "elif", "else", "for", "while", "try", "except", "finally", "with", "def", "class", "async"];

    /// <summary>The check for <paramref name="language"/>, or null for C# (use the verifier port) and unchecked languages.</summary>
    public static CodeSyntaxCheckResult? Check(string? language, string? code) => CodeLanguages.CheckerFor(language) switch
    {
        CodeCheckLanguage.Json => CheckJson(code),
        CodeCheckLanguage.Yaml => CheckYaml(code),
        CodeCheckLanguage.Python => CheckPython(code),
        CodeCheckLanguage.JavaScript => CheckJavaScript(code, CodeLanguages.NameOf(language)),
        _ => null
    };

    public static CodeSyntaxCheckResult CheckJson(string? code)
    {
        string text = code ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Result("JSON", [new CodeDiagnostic(1, 1, "Error", "JSON", "The card is empty: JSON needs a value such as {} or [].")]);
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            return Result("JSON", []);
        }
        catch (JsonException ex)
        {
            int line = (int)(ex.LineNumber ?? 0) + 1;
            int column = (int)(ex.BytePositionInLine ?? 0) + 1;
            return Result("JSON", [new CodeDiagnostic(line, column, "Error", "JSON", CleanJsonMessage(ex.Message))]);
        }
    }

    public static CodeSyntaxCheckResult CheckYaml(string? code)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(code ?? string.Empty));
            return Result("YAML", []);
        }
        catch (YamlException ex)
        {
            string message = ex.InnerException is YamlException inner ? inner.Message : ex.Message;
            return Result("YAML", [new CodeDiagnostic((int)Math.Max(1, ex.Start.Line), (int)Math.Max(1, ex.Start.Column), "Error", "YAML", message)]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
        {
            // The YAML scanner gives up on some malformed input without a position (e.g. an unclosed [ or {).
            return Result("YAML", [new CodeDiagnostic(1, 1, "Error", "YAML", $"The YAML could not be parsed ({ex.Message.TrimEnd('.')}). Look for an unclosed [ or {{ or a stray quote.")]);
        }
    }

    public static CodeSyntaxCheckResult CheckPython(string? code)
    {
        var problems = new List<CodeDiagnostic>();
        var scanner = new BracketScanner(Dedent(code ?? string.Empty), problems);
        var indents = new Stack<int>();
        indents.Push(0);
        bool expectIndent = false;
        bool sawTabs = false;
        bool sawSpaces = false;
        int blockLine = 0;
        string blockKeyword = string.Empty;

        foreach (LogicalLine line in scanner.PythonLines())
        {
            if (line.IndentHasTabs)
            {
                sawTabs = true;
            }

            if (line.IndentHasSpaces)
            {
                sawSpaces = true;
            }

            int indent = line.IndentWidth;
            if (expectIndent)
            {
                if (indent <= indents.Peek())
                {
                    problems.Add(new CodeDiagnostic(line.Line, 1, "Error", "PY-INDENT", $"Expected an indented block after '{blockKeyword}' on line {blockLine}."));
                }
                else
                {
                    indents.Push(indent);
                }
            }
            else if (indent > indents.Peek())
            {
                problems.Add(new CodeDiagnostic(line.Line, 1, "Error", "PY-INDENT", "Unexpected indent (the line above does not open a block)."));
            }
            else if (indent < indents.Peek())
            {
                while (indents.Count > 1 && indent < indents.Peek())
                {
                    indents.Pop();
                }

                if (indent != indents.Peek())
                {
                    problems.Add(new CodeDiagnostic(line.Line, 1, "Error", "PY-INDENT", "Unindent does not match any outer indentation level."));
                }
            }

            string keyword = FirstWord(line.Text);
            if (PythonBlockKeywords.Contains(keyword) && !line.HasTopLevelColon && !(keyword == "async" && !IsAsyncBlock(line.Text)))
            {
                problems.Add(new CodeDiagnostic(line.Line, line.IndentWidth + 1, "Error", "PY-COLON", $"Missing ':' at the end of the '{keyword}' line."));
            }

            expectIndent = line.EndsWithColon;
            if (expectIndent)
            {
                blockLine = line.Line;
                blockKeyword = keyword.Length > 0 ? keyword : "block";
            }
        }

        if (expectIndent)
        {
            problems.Add(new CodeDiagnostic(blockLine, 1, "Error", "PY-INDENT", $"Expected an indented block after '{blockKeyword}' on line {blockLine}."));
        }

        if (sawTabs && sawSpaces)
        {
            problems.Add(new CodeDiagnostic(1, 1, "Warning", "PY-TABS", "Indentation mixes tabs and spaces; Python rejects inconsistent use."));
        }

        return Result("Python", problems, "brackets, strings, block colons and indentation");
    }

    public static CodeSyntaxCheckResult CheckJavaScript(string? code, string name = "JavaScript")
    {
        var problems = new List<CodeDiagnostic>();
        new BracketScanner(code ?? string.Empty, problems).ScanJavaScript();
        return Result(name, problems, "brackets, strings and comments");
    }

    /// <summary>Removes the indentation every non-blank line shares (a method body pasted on its own is still checkable).</summary>
    private static string Dedent(string code)
    {
        string[] lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string? common = null;
        foreach (string line in lines)
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            string indent = line[..(line.Length - line.TrimStart(' ', '\t').Length)];
            if (common is null)
            {
                common = indent;
                continue;
            }

            int shared = 0;
            while (shared < common.Length && shared < indent.Length && common[shared] == indent[shared])
            {
                shared++;
            }

            common = common[..shared];
        }

        if (string.IsNullOrEmpty(common))
        {
            return code;
        }

        return string.Join('\n', lines.Select(l => l.StartsWith(common, StringComparison.Ordinal) ? l[common.Length..] : l.TrimStart(' ', '\t')));
    }

    private static bool IsAsyncBlock(string text)
    {
        string rest = text.TrimStart()[5..].TrimStart();
        return rest.StartsWith("def ", StringComparison.Ordinal) || rest.StartsWith("for ", StringComparison.Ordinal) || rest.StartsWith("with ", StringComparison.Ordinal);
    }

    private static string FirstWord(string text)
    {
        string trimmed = text.TrimStart();
        int end = 0;
        while (end < trimmed.Length && (char.IsLetterOrDigit(trimmed[end]) || trimmed[end] == '_'))
        {
            end++;
        }

        return trimmed[..end];
    }

    private static string CleanJsonMessage(string message)
    {
        // "'x' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 0." -> the first sentence.
        int cut = message.IndexOf(" Path:", StringComparison.Ordinal);
        if (cut < 0)
        {
            cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        }

        string text = (cut > 0 ? message[..cut] : message).Trim();
        foreach (string advice in new[] { " Change the reader options.", " which is not supported in this mode." })
        {
            text = text.Replace(advice, advice.StartsWith(" which", StringComparison.Ordinal) ? "." : string.Empty, StringComparison.Ordinal);
        }

        return text.TrimEnd('.') + ".";
    }

    /// <param name="lookedAt">What a light check looked at; null when a real parser read the whole text.</param>
    private static CodeSyntaxCheckResult Result(string language, IReadOnlyList<CodeDiagnostic> problems, string? lookedAt = null)
    {
        List<CodeDiagnostic> ordered = problems.OrderBy(p => p.Line).ThenBy(p => p.Column).Take(MaxListedProblems).ToList();
        int errors = ordered.Count(p => p.Severity == "Error");
        int warnings = ordered.Count - errors;
        string kind = lookedAt is not null ? $"{language} light check" : $"{language} parser";
        string summary = ordered.Count == 0
            ? lookedAt is null ? $"No syntax errors ({kind})." : $"Nothing wrong with the {lookedAt} ({kind}, the rest is not checked)."
            : errors > 0
                ? $"{errors} syntax error{(errors == 1 ? string.Empty : "s")}{(warnings > 0 ? $", {warnings} warning{(warnings == 1 ? string.Empty : "s")}" : string.Empty)} ({kind}). First: line {ordered[0].Line}: {ordered[0].Message}"
                : $"{warnings} warning{(warnings == 1 ? string.Empty : "s")} ({kind}). First: line {ordered[0].Line}: {ordered[0].Message}";
        return new CodeSyntaxCheckResult(errors == 0, errors, warnings, summary, ordered, []);
    }

    /// <summary>One logical Python line (physical lines joined inside brackets or after a backslash).</summary>
    private readonly record struct LogicalLine(int Line, string Text, int IndentWidth, bool IndentHasTabs, bool IndentHasSpaces, bool HasTopLevelColon, bool EndsWithColon);

    /// <summary>Character scanner that tracks strings, comments and brackets for the light checks.</summary>
    private sealed class BracketScanner(string text, List<CodeDiagnostic> problems)
    {
        private readonly Stack<(char Open, int Line, int Column, bool Template)> _brackets = new();
        private int _line = 1;
        private int _column = 1;

        public IEnumerable<LogicalLine> PythonLines()
        {
            int i = 0;
            while (i < text.Length)
            {
                // Start of a physical line that begins a logical line.
                int startLine = _line;
                int indentWidth = 0;
                bool tabs = false;
                bool spaces = false;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
                {
                    if (text[i] == '\t')
                    {
                        tabs = true;
                        indentWidth += 8 - (indentWidth % 8);
                    }
                    else
                    {
                        spaces = true;
                        indentWidth++;
                    }

                    Advance(text[i]);
                    i++;
                }

                var content = new StringBuilder();
                bool topColon = false;
                bool lastSignificantColon = false;
                bool continued;
                do
                {
                    continued = false;
                    while (i < text.Length && text[i] != '\n')
                    {
                        char c = text[i];
                        if (c == '#')
                        {
                            while (i < text.Length && text[i] != '\n')
                            {
                                Advance(text[i]);
                                i++;
                            }

                            break;
                        }

                        if (c is '"' or '\'')
                        {
                            int startColumn = _column;
                            int stringLine = _line;
                            bool triple = i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c;
                            int j = SkipPythonString(i, c, triple);
                            if (j < 0)
                            {
                                problems.Add(new CodeDiagnostic(stringLine, startColumn, "Error", "PY-STRING", triple ? "Unterminated triple-quoted string." : "Unterminated string (missing closing quote)."));
                                for (; i < text.Length && (triple || text[i] != '\n'); i++)
                                {
                                    Advance(text[i]);
                                }

                                content.Append(c);
                                lastSignificantColon = false;
                                continue;
                            }

                            for (; i < j; i++)
                            {
                                Advance(text[i]);
                            }

                            content.Append('s');
                            lastSignificantColon = false;
                            continue;
                        }

                        if (c == '\\' && i + 1 < text.Length && (text[i + 1] == '\n' || (text[i + 1] == '\r' && i + 2 < text.Length && text[i + 2] == '\n')))
                        {
                            continued = true;
                            Advance(c);
                            i++;
                            if (text[i] == '\r')
                            {
                                Advance(text[i]);
                                i++;
                            }

                            break;
                        }

                        TrackBracket(c, template: false);
                        if (c == ':' && _brackets.Count == 0)
                        {
                            topColon = true;
                        }

                        if (!char.IsWhiteSpace(c))
                        {
                            lastSignificantColon = c == ':' && _brackets.Count == 0;
                        }

                        content.Append(c);
                        Advance(c);
                        i++;
                    }

                    if (i < text.Length && text[i] == '\n' && (continued || _brackets.Count > 0))
                    {
                        continued = true;
                        Advance('\n');
                        i++;
                        content.Append(' ');
                    }
                }
                while (continued && i < text.Length);

                if (i < text.Length && text[i] == '\n')
                {
                    Advance('\n');
                    i++;
                }

                string logical = content.ToString();
                if (logical.Trim().Length > 0)
                {
                    yield return new LogicalLine(startLine, logical, indentWidth, tabs, spaces, topColon, lastSignificantColon);
                }
            }

            ReportUnclosed();
        }

        public void ScanJavaScript()
        {
            char previousSignificant = '\0';
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';

                // Inside a template literal (top of the stack is a template marker): read text until ` or ${.
                if (_brackets.Count > 0 && _brackets.Peek().Open == '`')
                {
                    if (c == '\\')
                    {
                        Advance(c);
                        i++;
                        if (i < text.Length)
                        {
                            Advance(text[i]);
                            i++;
                        }

                        continue;
                    }

                    if (c == '`')
                    {
                        _brackets.Pop();
                        previousSignificant = 's';
                    }
                    else if (c == '$' && next == '{')
                    {
                        Advance(c);
                        i++;
                        _brackets.Push(('{', _line, _column, true));
                    }

                    Advance(text[i]);
                    i++;
                    continue;
                }

                if (c == '/' && next == '/')
                {
                    while (i < text.Length && text[i] != '\n')
                    {
                        Advance(text[i]);
                        i++;
                    }

                    continue;
                }

                if (c == '/' && next == '*')
                {
                    int line = _line;
                    int column = _column;
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    int stop = end < 0 ? text.Length : end + 2;
                    if (end < 0)
                    {
                        problems.Add(new CodeDiagnostic(line, column, "Error", "JS-COMMENT", "Unterminated /* comment */."));
                    }

                    for (; i < stop; i++)
                    {
                        Advance(text[i]);
                    }

                    continue;
                }

                if (c is '"' or '\'')
                {
                    int line = _line;
                    int column = _column;
                    Advance(c);
                    i++;
                    bool closed = false;
                    while (i < text.Length && text[i] != '\n')
                    {
                        if (text[i] == '\\')
                        {
                            Advance(text[i]);
                            i++;
                            if (i < text.Length)
                            {
                                Advance(text[i]);
                                i++;
                            }

                            continue;
                        }

                        if (text[i] == c)
                        {
                            Advance(text[i]);
                            i++;
                            closed = true;
                            break;
                        }

                        Advance(text[i]);
                        i++;
                    }

                    if (!closed)
                    {
                        problems.Add(new CodeDiagnostic(line, column, "Error", "JS-STRING", "Unterminated string (missing closing quote on this line)."));
                    }

                    previousSignificant = 's';
                    continue;
                }

                if (c == '`')
                {
                    _brackets.Push(('`', _line, _column, false));
                    Advance(c);
                    i++;
                    continue;
                }

                if (c == '/' && StartsRegex(previousSignificant))
                {
                    int line = _line;
                    int column = _column;
                    Advance(c);
                    i++;
                    bool inClass = false;
                    bool closed = false;
                    while (i < text.Length && text[i] != '\n')
                    {
                        char r = text[i];
                        Advance(r);
                        i++;
                        if (r == '\\' && i < text.Length)
                        {
                            Advance(text[i]);
                            i++;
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
                            closed = true;
                            break;
                        }
                    }

                    if (!closed)
                    {
                        problems.Add(new CodeDiagnostic(line, column, "Error", "JS-REGEX", "Unterminated regular expression."));
                    }

                    previousSignificant = 's';
                    continue;
                }

                if (c == '}' && _brackets.Count > 0 && _brackets.Peek() is { Open: '{', Template: true })
                {
                    _brackets.Pop();
                    Advance(c);
                    i++;
                    continue;
                }

                TrackBracket(c, template: false);
                if (!char.IsWhiteSpace(c))
                {
                    previousSignificant = char.IsLetterOrDigit(c) || c is '_' or '$' ? WordKind(i) : c;
                }

                Advance(c);
                i++;
            }

            ReportUnclosed();
        }

        /// <summary>Words like return/typeof are followed by a regex; other identifiers by division.</summary>
        private char WordKind(int index)
        {
            int start = index;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '$'))
            {
                start--;
            }

            int end = index + 1;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '$'))
            {
                end++;
            }

            string word = text[start..end];
            return word is "return" or "typeof" or "case" or "in" or "of" or "delete" or "void" or "throw" or "new" or "yield" or "await" ? '(' : 'a';
        }

        private static bool StartsRegex(char previous) => previous is '\0' or '(' or ',' or '=' or ':' or '[' or '!' or '&' or '|' or '?' or '{' or '}' or ';' or '+' or '-' or '*' or '%' or '<' or '>' or '~' or '^';

        private int SkipPythonString(int start, char quote, bool triple)
        {
            int i = start + (triple ? 3 : 1);
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }

                if (!triple && c == '\n')
                {
                    return -1;
                }

                if (c == quote && (!triple || (i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote)))
                {
                    return i + (triple ? 3 : 1);
                }

                i++;
            }

            return -1;
        }

        private void TrackBracket(char c, bool template)
        {
            switch (c)
            {
                case '(' or '[' or '{':
                    _brackets.Push((c, _line, _column, template));
                    break;
                case ')' or ']' or '}':
                    char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                    if (_brackets.Count == 0)
                    {
                        problems.Add(new CodeDiagnostic(_line, _column, "Error", "BRACKET", $"'{c}' has no matching opening bracket."));
                    }
                    else if (_brackets.Peek().Open != expected)
                    {
                        (char open, int line, int column, _) = _brackets.Pop();
                        problems.Add(new CodeDiagnostic(_line, _column, "Error", "BRACKET",
                            $"'{c}' does not match '{(open == '`' ? "`" : open.ToString())}' opened on line {line}, column {column}."));
                    }
                    else
                    {
                        _brackets.Pop();
                    }

                    break;
            }
        }

        private void ReportUnclosed()
        {
            foreach ((char open, int line, int column, bool template) in _brackets.Reverse())
            {
                string what = open == '`' ? "Template literal (`) is never closed." : template ? "'${' in a template literal is never closed." : $"'{open}' is never closed.";
                problems.Add(new CodeDiagnostic(line, column, "Error", open == '`' ? "JS-TEMPLATE" : "BRACKET", what));
            }

            _brackets.Clear();
        }

        private void Advance(char c)
        {
            if (c == '\n')
            {
                _line++;
                _column = 1;
            }
            else if (c != '\r')
            {
                _column++;
            }
        }
    }

    /// <summary>Formats diagnostics one per line ("Line 3, col 7: message") for the card, at most <paramref name="max"/>.</summary>
    public static string FormatDiagnostics(IReadOnlyList<CodeDiagnostic> diagnostics, int max = 6)
    {
        if (diagnostics.Count == 0)
        {
            return string.Empty;
        }

        IEnumerable<string> lines = diagnostics.Take(max).Select(d =>
            string.Create(CultureInfo.InvariantCulture, $"{(d.Severity == "Warning" ? "⚠" : "✖")} Line {d.Line}, col {d.Column}: {d.Message}"));
        string more = diagnostics.Count > max ? $"\n… and {diagnostics.Count - max} more" : string.Empty;
        return string.Join('\n', lines) + more;
    }
}
