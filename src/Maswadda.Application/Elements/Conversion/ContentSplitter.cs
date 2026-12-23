namespace Maswadda.Application.Elements.Conversion;

/// <summary>How a card is cut into pieces.</summary>
public enum SplitMode
{
    /// <summary>One piece per line (list row, table row, paragraph line).</summary>
    Lines = 0,

    /// <summary>One piece per paragraph: a block of text, a whole list, a table or a code block; a heading titles the next piece.</summary>
    Paragraphs = 1,

    /// <summary>One piece per top-level item, with its sub-items (a heading takes its whole section).</summary>
    Items = 2
}

/// <summary>A piece of a split card: its content and a short title.</summary>
public sealed record ContentPiece(ElementContent Content, string Title);

/// <summary>Cuts neutral content into pieces for "Split into cards".</summary>
public static class ContentSplitter
{
    public const int MaxPieces = 200;

    public static IReadOnlyList<ContentPiece> Split(ElementContent content, SplitMode mode)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive || content.IsEmpty)
        {
            return [];
        }

        IReadOnlyList<ContentPiece> pieces = mode switch
        {
            SplitMode.Paragraphs => ByParagraph(content),
            SplitMode.Items => ByItem(content),
            _ => ByLine(content)
        };
        return pieces.Take(MaxPieces).ToList();
    }

    private static IReadOnlyList<ContentPiece> ByLine(ElementContent content)
    {
        var pieces = new List<ContentPiece>();
        IReadOnlyList<string>? header = null;
        foreach (ContentBlock block in content.Blocks)
        {
            switch (block)
            {
                case ListItemBlock item:
                    Add(item.Checked is null ? TextLine(item.Text) : new ListItemBlock(item.Text, 0, item.Checked, item.Marker));
                    break;
                case TableRowBlock row when row.IsHeader:
                    header = row.Cells;
                    break;
                case TableRowBlock row:
                    Add(header is null || header.Count < 2
                        ? new ParagraphBlock(ContentText.JoinCells(row.Cells))
                        : new ParagraphBlock(string.Join('\n', row.Cells.Select((c, i) => i < header.Count && header[i].Length > 0 ? $"{header[i]}: {c}" : c))));
                    break;
                case CodeBlock code when ContentShaping.TryExpandStructured(code, content.Title, out IReadOnlyList<OutlineItem>? rows):
                    foreach (OutlineItem row in rows.Where(r => r.Level == 0))
                    {
                        Add(new ParagraphBlock(row.Text));
                    }

                    break;
                case LinkBlock or MediaBlock or KeyValueBlock:
                    Add(block);
                    break;
                default:
                    foreach (string line in block.PlainLines().Where(l => !string.IsNullOrWhiteSpace(l)))
                    {
                        Add(TextLine(line.Trim()));
                    }

                    break;
            }
        }

        return pieces;

        void Add(ContentBlock piece) => pieces.Add(new ContentPiece(new ElementContent([piece]), TitleOf(piece)));
    }

    private static IReadOnlyList<ContentPiece> ByParagraph(ElementContent content)
    {
        var pieces = new List<ContentPiece>();
        string? pendingTitle = null;
        var run = new List<ContentBlock>();

        void Flush()
        {
            if (run.Count > 0)
            {
                var piece = new ElementContent(run.ToList());
                pieces.Add(new ContentPiece(piece, pendingTitle ?? TitleOf(run[0])));
                pendingTitle = null;
                run.Clear();
            }
        }

        foreach (ContentBlock block in content.Blocks)
        {
            bool continuesRun = run.Count > 0 &&
                                ((block is ListItemBlock && run[^1] is ListItemBlock) ||
                                 (block is TableRowBlock { IsHeader: false } && run[^1] is TableRowBlock) ||
                                 (block is KeyValueBlock && run[^1] is KeyValueBlock));
            if (!continuesRun)
            {
                Flush();
            }

            if (block is HeadingBlock heading)
            {
                pendingTitle = ContentText.Shorten(heading.Text, 60);
                continue;
            }

            run.Add(block);
        }

        Flush();
        return pieces;
    }

    private static IReadOnlyList<ContentPiece> ByItem(ElementContent content)
    {
        // Sections under headings, then top-level outline rows with their children.
        if (content.Blocks.OfType<HeadingBlock>().Any())
        {
            int top = content.Blocks.OfType<HeadingBlock>().Min(h => h.Level);
            var sections = new List<ContentPiece>();
            List<ContentBlock>? current = null;
            string title = string.Empty;
            foreach (ContentBlock block in content.Blocks)
            {
                if (block is HeadingBlock h && h.Level == top)
                {
                    if (current is { Count: > 0 })
                    {
                        sections.Add(new ContentPiece(new ElementContent(current, title), title));
                    }

                    title = ContentText.Shorten(h.Text, 60);
                    current = [];
                    continue;
                }

                (current ??= []).Add(block);
            }

            if (current is { Count: > 0 })
            {
                sections.Add(new ContentPiece(new ElementContent(current, title), title.Length > 0 ? title : TitleOf(current[0])));
            }

            return sections;
        }

        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, null, OutlineTableMode.RowsAsSubtrees);
        var pieces = new List<ContentPiece>();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Level != 0 && pieces.Count > 0)
            {
                continue;
            }

            int end = i + 1;
            while (end < items.Count && items[end].Level > items[i].Level)
            {
                end++;
            }

            int baseLevel = items[i].Level;
            var blocks = items.Skip(i).Take(end - i)
                .Select(row => (ContentBlock)new ListItemBlock(row.Text, row.Level - baseLevel, row.Checked, row.Marker))
                .ToList();
            ElementContent piece = blocks.Count == 1 ? new ElementContent([AsSingle((ListItemBlock)blocks[0])]) : new ElementContent(blocks, items[i].Text);
            pieces.Add(new ContentPiece(piece, ContentText.Shorten(items[i].Text, 60)));
            i = end - 1;
        }

        return pieces;
    }

    /// <summary>A single row stays a task row when ticked/unticked; a plain row becomes text (or a link when it is one).</summary>
    private static ContentBlock AsSingle(ListItemBlock item) => item.Checked is null ? TextLine(item.Text) : item with { Level = 0 };

    private static ContentBlock TextLine(string line) =>
        ContentTextParser.TryParseLinkLine(line, out LinkBlock? link) ? link : new ParagraphBlock(line);

    private static string TitleOf(ContentBlock block) => block switch
    {
        LinkBlock link => link.Title ?? (Uri.TryCreate(link.Url, UriKind.Absolute, out Uri? uri) ? uri.Host : link.Url),
        MediaBlock media => Path.GetFileName(media.Reference),
        _ => ContentText.Shorten(block.PlainLines().FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "Piece", 48)
    };
}
