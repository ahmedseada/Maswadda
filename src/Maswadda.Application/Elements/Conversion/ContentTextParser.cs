using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Reads free text (a note, a Markdown code card, selected lines) into neutral content. It understands light Markdown:
/// <c>#</c> headings, <c>-</c>/<c>*</c>/<c>•</c>/<c>1.</c> lists, <c>[ ]</c>/<c>[x]</c> tasks, indentation as nesting,
/// fenced code, pipe tables, links, and outlines written with indentation only.
/// </summary>
public static partial class ContentTextParser
{
    /// <summary>Spaces that make one nesting level (a tab counts as one level).</summary>
    public const int IndentWidth = 2;

    /// <summary>Parses <paramref name="text"/> into blocks; <paramref name="title"/> is kept as context.</summary>
    public static ElementContent Parse(string? text, string? title = null)
    {
        string[] lines = ContentText.Normalize(text).Split('\n');
        var blocks = new List<ContentBlock>();
        var paragraph = new List<string>();

        void FlushParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new ParagraphBlock(string.Join('\n', paragraph)));
                paragraph.Clear();
            }
        }

        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                i++;
                continue;
            }

            Match fence = FenceOpen().Match(line);
            if (fence.Success)
            {
                FlushParagraph();
                i = ReadFence(lines, i, fence, blocks);
                continue;
            }

            if (IsTableStart(lines, i))
            {
                FlushParagraph();
                i = ReadTable(lines, i, blocks);
                continue;
            }

            Match heading = HeadingLine().Match(line);
            if (heading.Success)
            {
                FlushParagraph();
                blocks.Add(new HeadingBlock(heading.Groups[2].Value.Trim().TrimEnd('#').TrimEnd(), heading.Groups[1].Value.Length));
                i++;
                continue;
            }

            if (paragraph.Count == 0 && TryReadOutline(lines, i, blocks, out int next))
            {
                i = next;
                continue;
            }

            if (TryParseListItem(line, out ListItemBlock? item))
            {
                FlushParagraph();
                blocks.Add(item);
                i++;
                continue;
            }

            if (paragraph.Count == 0 && TryParseLinkLine(line, out LinkBlock? link) && IsStandaloneLine(lines, i))
            {
                blocks.Add(link);
                i++;
                continue;
            }

            paragraph.Add(line.TrimEnd());
            i++;
        }

        FlushParagraph();
        return new ElementContent(blocks, title) { SourceText = text };
    }

    /// <summary>
    /// Parses one list line: optional indentation, a bullet or number marker and/or a task box. Returns false for text
    /// without a marker.
    /// </summary>
    public static bool TryParseListItem(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ListItemBlock? item)
    {
        item = null;
        Match match = ListLine().Match(line);
        if (!match.Success)
        {
            return false;
        }

        int level = IndentLevel(match.Groups["indent"].Value);
        string marker = match.Groups["marker"].Value;
        string box = match.Groups["box"].Value;
        string text = match.Groups["text"].Value.Trim();
        if (marker.Length == 0 && box.Length == 0)
        {
            return false;
        }

        bool? isChecked = box.Length == 0 ? null : box.Equals("x", StringComparison.OrdinalIgnoreCase);
        string? numbered = marker.Length > 0 && char.IsDigit(marker[0]) ? "Numbered" : null;
        item = new ListItemBlock(text, level, isChecked, numbered);
        return true;
    }

    /// <summary>Recognises a line that is only a link: a bare http(s) URL or a Markdown <c>[title](url)</c>.</summary>
    public static bool TryParseLinkLine(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out LinkBlock? link)
    {
        link = null;
        string trimmed = line.Trim();
        Match markdown = MarkdownLinkLine().Match(trimmed);
        if (markdown.Success && HttpUrl.TryParse(markdown.Groups[2].Value.Trim('<', '>'), assumeHttps: false, out Uri? mdUri))
        {
            string title = markdown.Groups[1].Value.Replace("\\[", "[", StringComparison.Ordinal).Replace("\\]", "]", StringComparison.Ordinal).Trim();
            link = new LinkBlock(mdUri.OriginalString, title.Length == 0 || title == mdUri.OriginalString ? null : title);
            return true;
        }

        if (!trimmed.Contains(' ', StringComparison.Ordinal) && HttpUrl.TryParse(trimmed, assumeHttps: false, out Uri? bare))
        {
            link = new LinkBlock(bare.OriginalString);
            return true;
        }

        return false;
    }

    /// <summary>Nesting level of leading whitespace: two spaces or one tab per level.</summary>
    public static int IndentLevel(string leading)
    {
        int columns = 0;
        foreach (char ch in leading)
        {
            columns += ch == '\t' ? IndentWidth : 1;
        }

        return columns / IndentWidth;
    }

    private static bool IsStandaloneLine(string[] lines, int index) =>
        index + 1 >= lines.Length || string.IsNullOrWhiteSpace(lines[index + 1]) ||
        TryParseLinkLine(lines[index + 1], out _) || TryParseListItem(lines[index + 1], out _);

    /// <summary>
    /// A run of non-blank lines where some line is indented further than the first is an outline: every line becomes a
    /// list row whose level comes from its indentation (markers are optional).
    /// </summary>
    private static bool TryReadOutline(string[] lines, int start, List<ContentBlock> blocks, out int next)
    {
        next = start;
        int end = start;
        int baseIndent = LeadingColumns(lines[start]);
        bool indented = false;
        while (end < lines.Length && !string.IsNullOrWhiteSpace(lines[end]))
        {
            if (FenceOpen().IsMatch(lines[end]) || HeadingLine().IsMatch(lines[end]) || IsTableStart(lines, end))
            {
                break;
            }

            int columns = LeadingColumns(lines[end]);
            if (columns < baseIndent)
            {
                break;
            }

            indented |= columns >= baseIndent + IndentWidth;
            end++;
        }

        if (!indented || end - start < 2)
        {
            return false;
        }

        for (int i = start; i < end; i++)
        {
            string line = lines[i];
            int columns = LeadingColumns(line) - baseIndent;
            string relative = new string(' ', Math.Max(0, columns)) + line.TrimStart();
            if (TryParseListItem(relative, out ListItemBlock? item))
            {
                blocks.Add(item);
            }
            else
            {
                blocks.Add(new ListItemBlock(line.Trim(), Math.Max(0, columns) / IndentWidth));
            }
        }

        next = end;
        return true;
    }

    private static int LeadingColumns(string line)
    {
        int columns = 0;
        foreach (char ch in line)
        {
            if (ch == ' ')
            {
                columns++;
            }
            else if (ch == '\t')
            {
                columns += IndentWidth;
            }
            else
            {
                break;
            }
        }

        return columns;
    }

    private static int ReadFence(string[] lines, int start, Match open, List<ContentBlock> blocks)
    {
        string fence = open.Groups["fence"].Value;
        string language = open.Groups["lang"].Value.Trim();
        var body = new StringBuilder();
        int i = start + 1;
        while (i < lines.Length)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length >= fence.Length && trimmed.All(c => c == fence[0]))
            {
                i++;
                break;
            }

            if (body.Length > 0)
            {
                body.Append('\n');
            }

            body.Append(lines[i]);
            i++;
        }

        blocks.Add(new CodeBlock(body.ToString(), language.Length == 0 ? null : language.ToLowerInvariant()));
        return i;
    }

    private static bool IsTableStart(string[] lines, int index)
    {
        if (index + 1 >= lines.Length || !lines[index].TrimStart().StartsWith('|'))
        {
            return false;
        }

        return AlignmentRow().IsMatch(lines[index + 1].Trim());
    }

    private static int ReadTable(string[] lines, int start, List<ContentBlock> blocks)
    {
        int end = start;
        while (end < lines.Length && lines[end].TrimStart().StartsWith('|'))
        {
            end++;
        }

        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse(string.Join('\n', lines[start..end]));

        // A header of bare column letters (A | B | C) is how header-less tables are written: read it back as no header.
        bool letterHeader = rows.Count > 0 && rows[0].Select((cell, c) => cell == MarkdownBlocks.ColumnLetter(c)).All(x => x);
        for (int r = letterHeader ? 1 : 0; r < rows.Count; r++)
        {
            blocks.Add(new TableRowBlock(rows[r].ToList(), IsHeader: r == 0));
        }

        return end;
    }

    [GeneratedRegex(@"^\s*(?<fence>`{3,}|~{3,})\s*(?<lang>[\w#+.\-]*)\s*$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:(?<marker>[-*+•◦▪▸–—✓]|\d{1,3}[.)])[ \t]+)?(?:\[(?<box>[ xX])\][ \t]+)?(?<text>.*)$")]
    private static partial Regex ListLine();

    [GeneratedRegex(@"^\[((?:[^\]\\]|\\.)*)\]\(([^)\s]+|<[^>]+>)\)$")]
    private static partial Regex MarkdownLinkLine();

    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$")]
    private static partial Regex AlignmentRow();
}
