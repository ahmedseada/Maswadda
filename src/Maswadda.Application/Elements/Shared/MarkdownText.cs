using System.Text;

namespace Maswadda.Application.Elements.Shared;

/// <summary>Column alignment for <see cref="MarkdownText.Table"/>.</summary>
public enum MarkdownAlign
{
    Default,
    Left,
    Center,
    Right
}

/// <summary>
/// Building blocks for the "Copy with format" Markdown of element cores: the title heading, escaping, links,
/// fenced code and tables. Every element core uses these so the output looks the same everywhere.
/// </summary>
public static class MarkdownText
{
    /// <summary>Returns "## title" followed by a blank line, or an empty string when the title is blank.</summary>
    public static string Heading(string? title)
    {
        string clean = OneLine(title);
        return clean.Length == 0 ? string.Empty : $"## {clean}\n\n";
    }

    /// <summary>Starts a document with the title heading and appends <paramref name="body"/>, without trailing blank lines.</summary>
    public static string Document(string? title, string body) =>
        (Heading(title) + (body ?? string.Empty)).TrimEnd('\n', '\r', ' ');

    /// <summary>
    /// Escapes characters that would otherwise start Markdown emphasis, code, links or HTML, plus a leading
    /// heading/quote/list marker on any line.
    /// </summary>
    public static string Escape(string? text) => EscapeCore(text, escapeLineStarts: true);

    /// <summary>Escapes emphasis, code, link and HTML characters for text placed inside a line (after other text or inside bold).</summary>
    public static string EscapeInline(string? text) => EscapeCore(text, escapeLineStarts: false);

    private static string EscapeCore(string? text, bool escapeLineStarts)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length + 8);
        bool lineStart = true;
        foreach (char ch in text)
        {
            if (ch is '\\' or '*' or '_' or '`' or '[' or ']' or '<' or '|' ||
                (escapeLineStarts && lineStart && ch is '#' or '>' or '-' or '+'))
            {
                sb.Append('\\');
            }

            sb.Append(ch);
            lineStart = ch == '\n' || (escapeLineStarts && lineStart && ch is ' ' or '\t');
        }

        return sb.ToString();
    }

    /// <summary>Escapes a value for a table cell: pipes are escaped and line breaks become &lt;br&gt;.</summary>
    public static string Cell(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim('\n');
        return EscapeCore(normalized, escapeLineStarts: false).Replace("\n", "<br>", StringComparison.Ordinal);
    }

    /// <summary>Returns a Markdown link; the URL is wrapped in angle brackets when it contains spaces or parentheses.</summary>
    public static string Link(string? text, string url)
    {
        string label = string.IsNullOrWhiteSpace(text) ? url : OneLine(text);
        string target = url.IndexOfAny([' ', '(', ')']) >= 0 ? $"<{url.Replace(" ", "%20", StringComparison.Ordinal)}>" : url;
        return $"[{label.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal)}]({target})";
    }

    /// <summary>Returns a fenced code block whose fence is longer than any backtick run inside <paramref name="code"/>.</summary>
    public static string FencedCode(string? code, string? language = null)
    {
        string body = (code ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        int longestRun = 0;
        int run = 0;
        foreach (char ch in body)
        {
            run = ch == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }

        string fence = new('`', Math.Max(3, longestRun + 1));
        return $"{fence}{language?.Trim() ?? string.Empty}\n{body}\n{fence}";
    }

    /// <summary>Prefixes every line with "&gt; ".</summary>
    public static string Blockquote(string? text)
    {
        string body = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        return string.Join('\n', body.Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
    }

    /// <summary>
    /// Renders a GitHub-flavoured Markdown table. Cell values are used as given (callers escape with <see cref="Cell"/>
    /// unless they add their own emphasis); short rows are padded.
    /// </summary>
    public static string Table(
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows,
        IReadOnlyList<MarkdownAlign>? alignments = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (headers.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append("| ").Append(string.Join(" | ", headers)).Append(" |\n");
        sb.Append('|');
        for (int i = 0; i < headers.Count; i++)
        {
            MarkdownAlign align = alignments is not null && i < alignments.Count ? alignments[i] : MarkdownAlign.Default;
            sb.Append(align switch
            {
                MarkdownAlign.Left => " :--- |",
                MarkdownAlign.Center => " :---: |",
                MarkdownAlign.Right => " ---: |",
                _ => " --- |"
            });
        }

        sb.Append('\n');
        foreach (IReadOnlyList<string> row in rows)
        {
            sb.Append("| ");
            for (int i = 0; i < headers.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(" | ");
                }

                sb.Append(i < row.Count ? row[i] : string.Empty);
            }

            sb.Append(" |\n");
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Collapses line breaks and surrounding whitespace into a single line.</summary>
    public static string OneLine(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
