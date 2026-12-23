using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>One row of an outline (the shape every list-like element reads): text, depth and optional tick state.</summary>
public sealed record OutlineItem(string Text, int Level, bool? Checked = null, string? Marker = null, bool IsHeading = false);

/// <summary>How table rows enter an outline.</summary>
public enum OutlineTableMode
{
    /// <summary>One row per table row ("a: b" for two cells, "a | b | c" for more); the header row is dropped.</summary>
    RowsAsItems = 0,

    /// <summary>One node per row (its first cell) with a child "Header: value" for every other cell.</summary>
    RowsAsSubtrees = 1
}

/// <summary>
/// Shared reshaping of neutral content: the outline view list-like elements read (headings nest what follows them,
/// JSON/YAML/Mermaid mind maps/Markdown inside code blocks expand into rows), table extraction, links and "key: value"
/// recognition. Every element uses these instead of re-implementing them.
/// </summary>
public static partial class ContentShaping
{
    /// <summary>
    /// Flattens content into outline rows. Headings become rows and nest the blocks after them; paragraphs give one row
    /// per line; structured code expands into rows; table rows follow <paramref name="tableMode"/>.
    /// </summary>
    public static IReadOnlyList<OutlineItem> ToOutline(
        ElementContent content,
        ConversionLosses? losses = null,
        OutlineTableMode tableMode = OutlineTableMode.RowsAsItems)
    {
        ArgumentNullException.ThrowIfNull(content);
        var items = new List<OutlineItem>();
        var headingLevels = new List<int>();
        IReadOnlyList<string>? tableHeader = null;

        foreach (ContentBlock block in content.Blocks)
        {
            int offset = headingLevels.Count;
            switch (block)
            {
                case HeadingBlock heading:
                    while (headingLevels.Count > 0 && headingLevels[^1] >= heading.Level)
                    {
                        headingLevels.RemoveAt(headingLevels.Count - 1);
                    }

                    items.Add(new OutlineItem(ElementText.OneLine(heading.Text), headingLevels.Count, IsHeading: true));
                    headingLevels.Add(heading.Level);
                    break;

                case ParagraphBlock paragraph:
                    items.AddRange(paragraph.PlainLines()
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .Select(l => new OutlineItem(l.Trim(), offset)));
                    break;

                case ListItemBlock item:
                    items.Add(new OutlineItem(ElementText.OneLine(item.Text), item.Level + offset, item.Checked, item.Marker));
                    break;

                case TableRowBlock row when row.IsHeader:
                    tableHeader = row.Cells;
                    if (tableMode == OutlineTableMode.RowsAsItems)
                    {
                        losses?.Add(ConversionMessages.HeaderRowDropped);
                    }

                    break;

                case TableRowBlock row when tableMode == OutlineTableMode.RowsAsSubtrees && row.Cells.Count > 1:
                    items.Add(new OutlineItem(ElementText.OneLine(row.Cells[0]), offset));
                    for (int c = 1; c < row.Cells.Count; c++)
                    {
                        string value = ElementText.OneLine(row.Cells[c]);
                        string header = tableHeader is not null && c < tableHeader.Count ? ElementText.OneLine(tableHeader[c]) : string.Empty;
                        if (value.Length > 0 || header.Length > 0)
                        {
                            items.Add(new OutlineItem(header.Length > 0 ? $"{header}: {value}" : value, offset + 1));
                        }
                    }

                    break;

                case TableRowBlock row:
                    items.Add(new OutlineItem(ContentText.JoinCells(row.Cells), offset));
                    break;

                case CodeBlock code:
                    items.AddRange(ExpandCode(code, content.Title, losses).Select(i => i with { Level = i.Level + offset }));
                    break;

                case LinkBlock link:
                    items.Add(new OutlineItem(ContentTextWriter.WriteLink(link), offset));
                    break;

                case KeyValueBlock kv:
                    items.Add(new OutlineItem($"{ElementText.OneLine(kv.Key)}: {ElementText.OneLine(kv.Value)}", offset));
                    break;

                case MediaBlock:
                    losses?.Add(ConversionMessages.MediaDropped);
                    break;
            }
        }

        return NestAnswers(items.Where(i => i.Text.Length > 0 || i.IsHeading).ToList());
    }

    /// <summary>
    /// Question/answer pairs written as "Q: … A: …" (one line) or a "Q:" line followed by an "A:" line ("Question:" and
    /// "Answer:" work too). True when most of the content is such pairs (flashcard material).
    /// </summary>
    public static bool TryGetQuestionAnswerPairs(ElementContent content, out List<(string Question, string Answer)> pairs)
    {
        ArgumentNullException.ThrowIfNull(content);
        pairs = [];
        IReadOnlyList<string> lines = content.PlainLines().Select(l => l.Trim()).ToList();
        int others = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            Match inline = QuestionAnswerLine().Match(lines[i]);
            if (inline.Success)
            {
                pairs.Add((inline.Groups["q"].Value.Trim(), inline.Groups["a"].Value.Trim()));
                continue;
            }

            Match question = QuestionLine().Match(lines[i]);
            Match answer = i + 1 < lines.Count ? AnswerLine().Match(lines[i + 1]) : Match.Empty;
            if (question.Success && answer.Success)
            {
                pairs.Add((question.Groups["t"].Value.Trim(), answer.Groups["t"].Value.Trim()));
                i++;
                continue;
            }

            others++;
        }

        return pairs.Count > 0 && pairs.Count >= others;
    }

    /// <summary>An "A: …" row right after a "Q: …" row nests under it; a one-line "Q: … A: …" becomes a question with its answer as child.</summary>
    private static List<OutlineItem> NestAnswers(List<OutlineItem> items)
    {
        var result = new List<OutlineItem>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            OutlineItem item = items[i];
            Match inline = QuestionAnswerLine().Match(item.Text);
            if (inline.Success)
            {
                result.Add(item with { Text = "Q: " + inline.Groups["q"].Value.Trim() });
                result.Add(new OutlineItem("A: " + inline.Groups["a"].Value.Trim(), item.Level + 1));
                continue;
            }

            result.Add(item);
            if (QuestionLine().IsMatch(item.Text) && i + 1 < items.Count && items[i + 1].Level == item.Level && AnswerLine().IsMatch(items[i + 1].Text))
            {
                result.Add(items[i + 1] with { Level = item.Level + 1 });
                i++;
            }
        }

        return result;
    }

    /// <summary>
    /// Rows for a code block: JSON/YAML documents become their key/value tree, a Mermaid mind map its branches, Markdown
    /// its parsed blocks; other code gives one row per non-blank line (and the language is reported as dropped).
    /// </summary>
    public static IReadOnlyList<OutlineItem> ExpandCode(CodeBlock code, string? title = null, ConversionLosses? losses = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (TryExpandStructured(code, title, out IReadOnlyList<OutlineItem>? structured))
        {
            return structured;
        }

        if (!CodeLanguageDetector.IsPlain(code.Language))
        {
            losses?.Add(ConversionMessages.CodeLanguageDropped);
        }

        if (string.Equals(CodeLanguageDetector.Normalize(code.Language), CodeLanguageDetector.Markdown, StringComparison.Ordinal))
        {
            return ToOutline(ContentTextParser.Parse(code.Text, title), losses);
        }

        return code.PlainLines().Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => new OutlineItem(l.Trim(), 0)).ToList();
    }

    /// <summary>JSON/YAML data or a Mermaid mind map inside a code block, as outline rows.</summary>
    public static bool TryExpandStructured(CodeBlock code, string? title, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IReadOnlyList<OutlineItem>? items)
    {
        items = null;
        string? language = CodeLanguageDetector.Normalize(code.Language);
        if (TryParseData(code, out DataNode? root))
        {
            items = OutlineData.ToOutline(root);
            return true;
        }

        if ((language is "mermaid" or null) && MermaidMindmap.IsMindmap(code.Text))
        {
            items = MermaidMindmap.ToOutline(code.Text, title);
            return true;
        }

        return false;
    }

    /// <summary>Parses a JSON or YAML code block (an object or array) into a data tree.</summary>
    public static bool TryParseData(CodeBlock code, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DataNode? root)
    {
        root = null;
        string? language = CodeLanguageDetector.Normalize(code.Language);
        DataFormat? format = language switch
        {
            "json" => DataFormat.Json,
            "yaml" => DataFormat.Yaml,
            null => code.Text.TrimStart().StartsWith('{') || code.Text.TrimStart().StartsWith('[') ? DataFormat.Json : null,
            _ => null
        };
        if (format is null)
        {
            return false;
        }

        DataParseResult parsed = DataDocumentParser.Parse(code.Text, format.Value);
        if (parsed.IsValid && parsed.Root!.IsContainer)
        {
            root = parsed.Root;
            return true;
        }

        return false;
    }

    /// <summary>The table rows in the content (header first when there is one), or false when it has no table.</summary>
    public static bool TryGetTable(ElementContent content, out List<List<string>> rows, out bool hasHeader, out bool hasOtherContent)
    {
        ArgumentNullException.ThrowIfNull(content);
        rows = [];
        hasHeader = false;
        hasOtherContent = false;
        foreach (ContentBlock block in content.Blocks)
        {
            if (block is TableRowBlock row)
            {
                if (row.IsHeader && rows.Count == 0)
                {
                    hasHeader = true;
                }
                else if (row.IsHeader)
                {
                    continue;
                }

                rows.Add(row.Cells.Select(c => c ?? string.Empty).ToList());
            }
            else if (block.PlainLines().Any(l => !string.IsNullOrWhiteSpace(l)))
            {
                hasOtherContent = true;
            }
        }

        return rows.Count > 0;
    }

    /// <summary>
    /// Every web address in the content, in order and without duplicates: link blocks, Markdown links and bare URLs
    /// inside text.
    /// </summary>
    public static IReadOnlyList<LinkBlock> ExtractLinks(ElementContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var links = new List<LinkBlock>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string url, string? title)
        {
            string clean = url.Trim().TrimEnd('.', ',', ';', ':', '!', '?', ')', '\'', '"');
            if (HttpUrl.TryParse(clean, assumeHttps: false, out Uri? uri) && seen.Add(uri.OriginalString))
            {
                links.Add(new LinkBlock(uri.OriginalString, string.IsNullOrWhiteSpace(title) ? null : title.Trim()));
            }
        }

        foreach (ContentBlock block in content.Blocks)
        {
            if (block is LinkBlock link)
            {
                Add(link.Url, link.Title);
                continue;
            }

            if (block is MediaBlock)
            {
                continue;
            }

            foreach (string line in block.PlainLines())
            {
                foreach (Match markdown in MarkdownLink().Matches(line))
                {
                    Add(markdown.Groups[2].Value, markdown.Groups[1].Value);
                }

                string rest = MarkdownLink().Replace(line, " ");
                foreach (Match bare in BareUrl().Matches(rest))
                {
                    Add(bare.Value, null);
                }
            }
        }

        return links;
    }

    /// <summary>The content's text with every link removed, trimmed (used to tell "only links" from "links in prose").</summary>
    public static string TextWithoutLinks(ElementContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        IEnumerable<string> lines = content.Blocks
            .Where(b => b is not LinkBlock and not MediaBlock)
            .SelectMany(b => b.PlainLines())
            .Select(l => BareUrl().Replace(MarkdownLink().Replace(l, " "), " "));
        return string.Join(' ', lines.Select(l => l.Trim()).Where(l => l.Length > 0 && l != "-" && l != "•")).Trim();
    }

    /// <summary>
    /// Splits "Key: value" (a short key of at most five words, then a colon and a space). URLs ("https://…") and prose
    /// with a late colon are not split.
    /// </summary>
    public static bool TrySplitKeyValue(string? text, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match match = KeyValueLine().Match(text.Trim());
        if (!match.Success)
        {
            return false;
        }

        string candidate = match.Groups["k"].Value.Trim();
        if (candidate.Length == 0 || candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5)
        {
            return false;
        }

        key = candidate;
        value = match.Groups["v"].Value.Trim();
        return true;
    }

    /// <summary>Plain text of the content for text-shaped targets: its verbatim source when known, otherwise plain lines.</summary>
    public static string SingleText(ElementContent content) =>
        content.SourceText is { } source && !string.IsNullOrWhiteSpace(source)
            ? ContentText.Normalize(source).Trim()
            : string.Join('\n', content.PlainLines()).Trim();

    /// <summary>True when the content is one block of text (a paragraph, a code block or a single row).</summary>
    public static bool IsSingleText(ElementContent content) =>
        content.Blocks.Count == 1 && content.Blocks[0] is ParagraphBlock or CodeBlock or ListItemBlock or HeadingBlock or KeyValueBlock;

    [GeneratedRegex(@"^(?:Q|Question)\s*[:.)]\s*(?<q>.+?\S)\s+(?:A|Answer)\s*[:.)]\s*(?<a>.+)$")]
    private static partial Regex QuestionAnswerLine();

    [GeneratedRegex(@"^(?:Q|Question)\s*[:.)]\s*(?<t>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLine();

    [GeneratedRegex(@"^(?:A|Answer)\s*[:.)]\s*(?<t>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerLine();

    [GeneratedRegex(@"\[([^\]]*)\]\((https?://[^)\s]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://[^\s<>()\[\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"^(?<k>[^:|\[\]]{1,60}?)\s*:\s+(?<v>.+)$")]
    private static partial Regex KeyValueLine();
}
