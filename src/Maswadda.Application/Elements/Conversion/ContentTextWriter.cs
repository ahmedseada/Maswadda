using System.Text;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Writes neutral content back to text. <see cref="Write"/> produces the light Markdown that
/// <see cref="ContentTextParser"/> reads back to the same blocks; <see cref="WritePlain"/> produces readable plain text for
/// previews.
/// </summary>
public static class ContentTextWriter
{
    /// <summary>Light Markdown: headings, "- " lists with two-space nesting, "- [x]" tasks, pipe tables, fences, links.</summary>
    public static string Write(ElementContent content, ConversionLosses? losses = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var sb = new StringBuilder();
        ContentBlock? previous = null;
        IReadOnlyList<ContentBlock> blocks = content.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            ContentBlock block = blocks[i];
            if (block is TableRowBlock)
            {
                int end = i;
                while (end < blocks.Count && blocks[end] is TableRowBlock)
                {
                    end++;
                }

                AppendSeparator(sb, previous, block);
                sb.Append(WriteTable(blocks.Skip(i).Take(end - i).Cast<TableRowBlock>().ToList()));
                previous = blocks[end - 1];
                i = end - 1;
                continue;
            }

            AppendSeparator(sb, previous, block);
            sb.Append(block switch
            {
                HeadingBlock h => $"{new string('#', Math.Clamp(h.Level, 1, 6))} {ElementText.OneLine(h.Text)}",
                ParagraphBlock p => ContentText.Normalize(p.Text).Trim('\n'),
                ListItemBlock l => WriteListItem(l),
                CodeBlock c => MarkdownBlocks.Fence(c.Text, c.Language),
                LinkBlock k => WriteLink(k),
                KeyValueBlock kv => $"{ElementText.OneLine(kv.Key)}: {ElementText.OneLine(kv.Value)}",
                MediaBlock m => WriteMedia(m, losses),
                _ => string.Join('\n', block.PlainLines())
            });
            previous = block;
        }

        return sb.ToString();
    }

    /// <summary>Readable plain text: list rows get "•" or a box, table rows "a: b" / "a | b", no Markdown syntax.</summary>
    public static string WritePlain(ElementContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (ContentBlock block in content.Blocks)
        {
            string text = block switch
            {
                ListItemBlock l => new string(' ', l.Level * 2) + (l.Checked is bool done ? (done ? "☑ " : "☐ ") : "• ") + l.Text,
                _ => string.Join('\n', block.PlainLines())
            };
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(text);
        }

        return sb.ToString();
    }

    /// <summary>One list row: two spaces per level, then "- ", "1. ", "- [ ] " or "- [x] ".</summary>
    public static string WriteListItem(ListItemBlock item)
    {
        string indent = new(' ', Math.Max(0, item.Level) * ContentTextParser.IndentWidth);
        string marker = item.Marker == "Numbered" ? "1. " : "- ";
        string box = item.Checked switch
        {
            true => "[x] ",
            false => "[ ] ",
            _ => string.Empty
        };
        return indent + marker + box + ElementText.OneLine(item.Text);
    }

    /// <summary>A bare URL when the title adds nothing, otherwise a Markdown link.</summary>
    public static string WriteLink(LinkBlock link) =>
        string.IsNullOrWhiteSpace(link.Title) || string.Equals(link.Title, link.Url, StringComparison.Ordinal)
            ? link.Url
            : MarkdownExtras.Link(link.Title, link.Url);

    private static string WriteMedia(MediaBlock media, ConversionLosses? losses)
    {
        losses?.Add(ConversionMessages.MediaDropped);
        string name = Path.GetFileName(media.Reference);
        return string.IsNullOrWhiteSpace(media.Caption) ? $"📎 {name}" : $"📎 {name} — {ElementText.OneLine(media.Caption)}";
    }

    private static string WriteTable(IReadOnlyList<TableRowBlock> rows)
    {
        bool hasHeader = rows.Count > 0 && rows[0].IsHeader;
        IReadOnlyList<string>? header = hasHeader ? rows[0].Cells : null;
        IEnumerable<IReadOnlyList<string>> body = rows.Skip(hasHeader ? 1 : 0).Select(r => r.Cells);
        if (header is null)
        {
            // A Markdown table always has a header line; an empty one keeps a header-less table header-less on read-back
            // only approximately, so header-less tables are written with column letters as their header.
            int columns = rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count);
            header = Enumerable.Range(0, columns).Select(MarkdownBlocks.ColumnLetter).ToList();
        }

        return MarkdownBlocks.Table(header, body);
    }

    private static void AppendSeparator(StringBuilder sb, ContentBlock? previous, ContentBlock next)
    {
        if (previous is null)
        {
            return;
        }

        bool tight = (previous is ListItemBlock && next is ListItemBlock) ||
                     (previous is KeyValueBlock && next is KeyValueBlock) ||
                     (previous is LinkBlock && next is LinkBlock);
        sb.Append(tight ? "\n" : "\n\n");
    }
}
