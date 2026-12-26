using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Variables;

namespace Maswadda.Application.Elements;

/// <summary>A tidied text. <paramref name="Text"/> is null when nothing could be done; <paramref name="Note"/> then says why.</summary>
public sealed record TidyResult(string? Text, string? Note = null)
{
    public static TidyResult Broken(string why) => new(null, why);
}

/// <summary>
/// The rules of "Format" for a card's content. They only move, add and remove spaces and line breaks where those mean
/// nothing: every word, number, text in quotes and {{variable}} stays as it was typed, and tidying twice changes nothing more.
/// </summary>
public static partial class ContentTidy
{
    /// <summary>Indents add up in deep documents, so a small one could grow to hundreds of megabytes.</summary>
    private const int MaxGrowth = 8;

    private static readonly HashSet<string> HtmlInline = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "b", "bdi", "bdo", "br", "button", "cite", "code", "del", "em", "i", "img", "input", "ins", "kbd", "label", "mark", "pre", "q",
        "s", "samp", "select", "small", "span", "strong", "sub", "sup", "svg", "textarea", "time", "u", "var"
    };

    /// <summary>Indentation is part of these diagrams, and other new types are left alone as well.</summary>
    private static readonly HashSet<string> MermaidWithFreeIndent = new(StringComparer.Ordinal)
    {
        "graph", "flowchart", "sequenceDiagram", "classDiagram", "classDiagram-v2", "stateDiagram", "stateDiagram-v2", "erDiagram", "gantt", "pie", "journey"
    };

    /// <summary>Notes: no spaces at line ends and at most one empty line in a row. Blocks between ``` stay as they are.</summary>
    /// <param name="text">The note.</param>
    /// <param name="keepHardBreaks">Markdown: two spaces at a line's end are a line break there.</param>
    public static string Note(string text, bool keepHardBreaks = false)
    {
        string[] lines = Lines(text);
        var kept = new List<string>(lines.Length);
        bool inBlock = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            bool isFence = line.TrimStart().StartsWith("```", StringComparison.Ordinal);
            if (!inBlock && !isFence)
            {
                string trimmed = line.TrimEnd(' ', '\t');
                bool isBreak = keepHardBreaks && trimmed.Length > 0 && line.EndsWith("  ", StringComparison.Ordinal) && i + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[i + 1]);
                line = isBreak ? trimmed + "  " : trimmed;
                if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0))
                {
                    continue;
                }
            }

            inBlock ^= isFence;
            kept.Add(line);
        }

        if (!inBlock)
        {
            RemoveEmptyEnd(kept);
        }

        return Join(kept, text);
    }

    /// <summary>
    /// Code of any language: no spaces at line ends, no empty lines before and after. When a text in quotes may run over a
    /// line's end, the spaces there may belong to it, so only the empty lines around the code go.
    /// </summary>
    public static string LineEnds(string text)
    {
        List<string> lines = [.. Lines(text)];
        if (!lines.Exists(MayEndInsideText))
        {
            // A backslash before the spaces would join the next line without them.
            lines = lines.ConvertAll(l => l.TrimEnd(' ', '\t') is var t && t.EndsWith('\\') ? l : t);
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
        {
            lines.RemoveAt(0);
        }

        RemoveEmptyEnd(lines);
        return Join(lines, text);
    }

    /// <summary>JSON with line breaks and indents. Texts and numbers are copied as typed, and {{variables}} may stand for values.</summary>
    public static TidyResult Json(string text)
    {
        string checkedText = MaskValues(text);
        if (LightSyntaxChecker.CheckJson(checkedText) is { IsValid: false } check)
        {
            return TidyResult.Broken($"This is not valid JSON. {LightSyntaxChecker.FormatDiagnostics(check.Diagnostics, 1).TrimStart('✖', ' ')}");
        }

        var result = new StringBuilder(text.Length * 2);
        long limit = (text.Length + 1_000L) * MaxGrowth;
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (result.Length > limit)
            {
                return new TidyResult(text, "The JSON is nested too deep to be laid out.");
            }

            if (c == '"' || IsVariableAt(text, i))
            {
                int end = c == '"' ? EndOfString(text, i) : text.IndexOf("}}", i, StringComparison.Ordinal) + 2;
                result.Append(text, i, end - i);
                i = end - 1;
            }
            else if (c is '{' or '[')
            {
                int next = i + 1;
                while (next < text.Length && char.IsWhiteSpace(text[next]))
                {
                    next++;
                }

                result.Append(c);
                if (text[next] is '}' or ']')
                {
                    result.Append(text[next]);
                    i = next;
                }
                else
                {
                    NewLine(++depth);
                }
            }
            else if (c is '}' or ']')
            {
                NewLine(--depth);
                result.Append(c);
            }
            else
            {
                result.Append(c);
                if (c == ',')
                {
                    NewLine(depth);
                }
                else if (c == ':')
                {
                    result.Append(' ');
                }
            }
        }

        return new TidyResult(WithBreaksOf(result.ToString(), text));

        void NewLine(int level) => result.Append('\n').Append(' ', level * 2);
    }

    /// <summary>XML, and HTML that is also XML, with indents. Elements that mix text and tags stay as they are.</summary>
    public static TidyResult Xml(string text, bool isHtml)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.Trim()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            return TidyResult.Broken(isHtml
                ? $"Only HTML with every tag closed can be formatted here. {ex.Message}"
                : $"This is not well-formed XML. {ex.Message}");
        }

        document.Nodes().OfType<XText>().ToList().ForEach(space => space.Remove());
        foreach (XElement element in document.Descendants().Where(e => e.HasElements).ToList())
        {
            if (KeepsSpaces(element, isHtml))
            {
                // An empty text tells the writer that this element holds text, so it adds no line breaks inside.
                element.AddFirst(new XText(string.Empty));
            }
            else
            {
                element.Nodes().OfType<XText>().ToList().ForEach(space => space.Remove());
            }
        }

        var result = new StringBuilder(text.Length * 2);
        using (var writer = XmlWriter.Create(result, new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n", NewLineHandling = NewLineHandling.None, OmitXmlDeclaration = true }))
        {
            document.Save(writer);
        }

        if (result.Length > (text.Length + 1_000L) * MaxGrowth)
        {
            return new TidyResult(text, "The document is nested too deep to be laid out.");
        }

        string head = document.Declaration is { } declaration ? declaration + "\n" : string.Empty;
        return new TidyResult(WithBreaksOf(head + result, text));
    }

    /// <summary>Mermaid: indents by block. Only spaces at the line ends go when the indentation has a meaning or may be in a text.</summary>
    public static string Mermaid(string text)
    {
        List<string> lines = [.. Lines(LineEnds(text))];
        int head = lines.FindIndex(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("%%", StringComparison.Ordinal));
        if (head < 0 || !MermaidWithFreeIndent.Contains(lines[head].Trim().Split(' ', ';')[0]) || lines.Exists(MayEndInsideText))
        {
            return Join(lines, text);
        }

        bool isSequence = lines[head].TrimStart().StartsWith("sequence", StringComparison.Ordinal);
        int depth = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (i <= head || line.Length == 0)
            {
                lines[i] = line;
                continue;
            }

            string first = line.Split(' ', ';')[0];
            bool closes = first is "end" or "}";
            bool splits = isSequence && first is "else" or "and" or "option";
            depth = Math.Max(0, depth - (closes ? 1 : 0));
            lines[i] = new string(' ', 4 * Math.Max(1, 1 + depth - (splits ? 1 : 0))) + line;
            bool opens = line.EndsWith('{') || first == "subgraph" ||
                (isSequence && first is "loop" or "alt" or "opt" or "par" or "critical" or "break" or "rect" or "box");
            depth += opens ? 1 : 0;
        }

        return Join(lines, text);
    }

    /// <summary>LaTeX: single spaces, none at the ends. Text in \text and the like, and formulas with comments or \verb, keep theirs.</summary>
    public static string Latex(string text)
    {
        if (text.Contains('%') || text.Contains(@"\verb", StringComparison.Ordinal) || text.Contains(@"\begin{verbatim", StringComparison.Ordinal))
        {
            return LineEnds(text);
        }

        string original = text;
        text = text.TrimStart();
        var result = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (LatexText().Match(text, i) is { Success: true } start && start.Index == i)
            {
                int end = EndOfGroup(text, i + start.Length - 1);
                result.Append(text, i, end - i);
                i = end;
            }
            else if (text[i] == '\\' && i + 1 < text.Length)
            {
                result.Append(text, i, 2); // "\ " is a space that shows
                i += 2;
            }
            else if (IsVariableAt(text, i))
            {
                int end = text.IndexOf("}}", i, StringComparison.Ordinal) + 2;
                result.Append(text, i, end - i);
                i = end;
            }
            else if (text[i] is ' ' or '\t')
            {
                int end = i;
                while (end < text.Length && text[end] is ' ' or '\t')
                {
                    end++;
                }

                bool atLineEnd = end == text.Length || text[end] is '\r' or '\n';
                bool atLineStart = i == 0 || text[i - 1] == '\n';
                bool shows = result.Length > 0 && result[^1] == ' ' && !atLineStart; // after "\ "
                result.Append(atLineEnd && !shows ? string.Empty : atLineStart ? text[i..end] : shows ? string.Empty : " ");
                i = end;
            }
            else
            {
                result.Append(text[i++]);
            }
        }

        return result.ToString().Trim('\r', '\n') is var tidy && tidy.EndsWith(@"\", StringComparison.Ordinal) ? original : tidy;
    }

    /// <summary>YAML can only be written anew, which would lose comments, anchors and the look of text blocks.</summary>
    public static bool CanRewriteYaml(string text) =>
        text.AsSpan().IndexOfAny("#&*!|>") < 0 && !text.Contains("---", StringComparison.Ordinal) && !text.Contains("{{", StringComparison.Ordinal);

    /// <summary>Puts names in the place of {{variables}}, which programs that know the language can read.</summary>
    internal static string HideVariables(string text, List<string> hidden, string prefix) => VariableUse().Replace(text, m =>
    {
        hidden.Add(m.Value);
        return $"{prefix}{hidden.Count - 1}_";
    });

    private static bool KeepsSpaces(XElement element, bool isHtml) =>
        element.Nodes().OfType<XText>().Any(t => t is XCData || !string.IsNullOrWhiteSpace(t.Value)) ||
        element.AncestorsAndSelf().Any(e => (string?)e.Attribute(XNamespace.Xml + "space") == "preserve") ||
        (isHtml && element.AncestorsAndSelf().Any(e => HtmlInline.Contains(e.Name.LocalName))) ||
        (isHtml && element.Elements().Any(e => HtmlInline.Contains(e.Name.LocalName)));

    /// <summary>A text in quotes may go on in the next line. Rather too often: then the spaces stay.</summary>
    private static bool MayEndInsideText(string line) =>
        line.Count(c => c == '"') % 2 != 0 || line.Count(c => c == '\'') % 2 != 0 || line.Contains('`') || line.Contains("\"\"\"", StringComparison.Ordinal) ||
        line.Contains("'''", StringComparison.Ordinal) || line.Contains("<<", StringComparison.Ordinal) || YamlTextBlock().IsMatch(line);

    private static string MaskValues(string text)
    {
        if (!text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        // The same length, so that a mistake is named at its place.
        char[] masked = text.ToCharArray();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                i = EndOfString(text, i) - 1;
            }
            else if (IsVariableAt(text, i))
            {
                int end = text.IndexOf("}}", i, StringComparison.Ordinal) + 2;
                masked.AsSpan(i, end - i).Fill('1');
                i = end - 1;
            }
        }

        return new string(masked);
    }

    private static bool IsVariableAt(string text, int index) => text[index] == '{' && VariableUse().Match(text, index) is { Success: true } m && m.Index == index;

    private static int EndOfString(string text, int start)
    {
        int i = start + 1;
        while (i < text.Length && text[i] != '"')
        {
            i += text[i] == '\\' ? 2 : 1;
        }

        return Math.Min(i + 1, text.Length);
    }

    private static int EndOfGroup(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static void RemoveEmptyEnd(List<string> lines)
    {
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }
    }

    private static string Join(List<string> lines, string original) => string.Join(BreakOf(original), lines);

    /// <summary>Keeps the kind of line break the text had: a box on the card types \r\n, other programs \n.</summary>
    internal static string WithBreaksOf(string text, string original) =>
        BreakOf(original) == "\n" ? text : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static string BreakOf(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>As <see cref="VariableSyntax"/> reads them.</summary>
    [GeneratedRegex(@"\{\{[ \t]*[\p{L}_][\p{L}\p{M}\p{Nd}_.\-]{0,63}[ \t]*\}\}")]
    private static partial Regex VariableUse();

    [GeneratedRegex(@"\G\\(?:text[a-z]*|mbox|hbox|fbox|operatorname\*?|mathrm|label|tag)\s*\{")]
    private static partial Regex LatexText();

    [GeneratedRegex(@"(?:^|[:\-]\s+)[|>][+\-0-9]*\s*$")]
    private static partial Regex YamlTextBlock();
}
