using System.Text;

namespace Maswadda.Application.Elements;

/// <summary>
/// Markdown pieces that <see cref="MarkdownBlocks"/> does not cover: links, block quotes and escaping of multi-line
/// text whose lines must not turn into lists or headings.
/// </summary>
public static class MarkdownExtras
{
    /// <summary>Returns a Markdown link; the URL is wrapped in angle brackets when it contains spaces or parentheses.</summary>
    public static string Link(string? text, string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string label = string.IsNullOrWhiteSpace(text) ? url : ElementText.OneLine(text);
        string target = url.IndexOfAny([' ', '(', ')']) >= 0 ? $"<{url.Replace(" ", "%20", StringComparison.Ordinal)}>" : url;
        return $"[{label.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal)}]({target})";
    }

    /// <summary>Prefixes every line with "&gt; " (blank lines become "&gt;").</summary>
    public static string Blockquote(string? text)
    {
        string body = Normalize(text).TrimEnd('\n');
        return string.Join('\n', body.Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
    }

    /// <summary>
    /// <see cref="MarkdownBlocks.EscapeInline"/> for every line, plus a leading "-" or "+" so a line of free text never
    /// becomes a list item.
    /// </summary>
    public static string EscapeBlock(string? text)
    {
        var sb = new StringBuilder();
        string[] lines = Normalize(text).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            string escaped = MarkdownBlocks.EscapeInline(lines[i]);
            int indent = escaped.Length - escaped.TrimStart().Length;
            if (indent < escaped.Length && escaped[indent] is '-' or '+')
            {
                escaped = escaped.Insert(indent, "\\");
            }

            sb.Append(escaped);
        }

        return sb.ToString();
    }

    private static string Normalize(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
