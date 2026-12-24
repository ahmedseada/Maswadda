using System.Text.RegularExpressions;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>Shared defaults for adapters over the stored formats of the types that have no element core yet.</summary>
public abstract class StoredFormatAdapter : IElementContentAdapter
{
    protected StoredFormatAdapter(CanvasItemType type, string displayName, (double Width, double Height) defaultSize, ContentShape shape, bool growsWithRows = false)
    {
        Type = type;
        DisplayName = displayName;
        DefaultSize = defaultSize;
        Shape = shape;
        GrowsWithRows = growsWithRows;
    }

    public CanvasItemType Type { get; }

    public string DisplayName { get; }

    public (double Width, double Height) DefaultSize { get; }

    public ContentShape Shape { get; }

    public bool GrowsWithRows { get; }

    public virtual string? SourceBlockReason => null;

    public virtual string? TargetBlockReason => null;

    public abstract ElementContent ToContent(CanvasItem card, ElementConversionContext context);

    public ContentImportResult FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.IsSensitive)
        {
            return ContentImportResult.Reject(ConversionMessages.SecretRefused);
        }

        if (TargetBlockReason is { } blocked)
        {
            return ContentImportResult.Reject(blocked);
        }

        return Import(content, context);
    }

    protected abstract ContentImportResult Import(ElementContent content, ElementConversionContext context);

    /// <summary>Non-blank stored lines (line breaks normalised).</summary>
    protected static IEnumerable<string> StoredLines(string? text) =>
        ContentText.Lines(text).Where(l => !string.IsNullOrWhiteSpace(l));

    /// <summary>Leading whitespace of a stored line as a nesting level (two spaces or a tab per level).</summary>
    protected static (int Level, string Text) SplitIndent(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] is ' ' or '\t')
        {
            i++;
        }

        return (ContentTextParser.IndentLevel(line[..i]), line[i..].Trim());
    }
}

/// <summary>Note (Text card): free text read as light Markdown; text that is clearly code stays one code block.</summary>
public sealed class TextContentAdapter : StoredFormatAdapter
{
    public TextContentAdapter(CanvasItemType type = CanvasItemType.Text, string displayName = "Note")
        : base(type, displayName, (280, 170), ContentShape.Text)
    {
    }

    public override string? TargetBlockReason => Type == CanvasItemType.Text ? null : "Old card type: it becomes a Note when the pad opens.";

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        string text = card.TextContent ?? string.Empty;
        if (CodeLanguageDetector.TryDetectCode(text) is not null)
        {
            // Language stays unset: the note never had syntax colouring, so nothing is "lost" if a list drops it.
            return new ElementContent([new CodeBlock(ContentText.Normalize(text).Trim('\n'))], card.Title) { SourceText = text };
        }

        return ContentTextParser.Parse(text, card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        var losses = new ConversionLosses();
        string text;
        if (content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock code)
        {
            text = code.Text;
            if (!CodeLanguageDetector.IsPlain(code.Language))
            {
                losses.Add(ConversionMessages.CodeLanguageDropped);
            }
        }
        else if (content.Blocks.Count == 1 && content.Blocks[0] is LinkBlock link)
        {
            text = link.Url;
        }
        else
        {
            text = ContentTextWriter.Write(content, losses);
        }

        return ContentImportResult.Accept(new ConvertedCardData(text, SuggestedTitle: SuggestTitle(content)), losses);
    }

    internal static string? SuggestTitle(ElementContent content) =>
        content.Blocks.OfType<HeadingBlock>().FirstOrDefault()?.Text is { Length: > 0 } heading
            ? ContentText.Shorten(heading, 60)
            : content.PlainLines().FirstOrDefault() is { } first ? ContentText.Shorten(first, 48) : null;
}

/// <summary>Code card: one code block with its language; Markdown content stays Markdown.</summary>
public sealed class CodeContentAdapter : StoredFormatAdapter
{
    private readonly string? _fixedLanguage;

    public CodeContentAdapter(CanvasItemType type = CanvasItemType.Code, string displayName = "Code", string? fixedLanguage = null)
        : base(type, displayName, (380, 240), ContentShape.Text)
    {
        _fixedLanguage = fixedLanguage;
    }

    public override string? TargetBlockReason => Type == CanvasItemType.Code ? null : "Old card type: it becomes a Code card when the pad opens.";

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        string text = card.TextContent ?? string.Empty;
        string language = CodeLanguageDetector.Normalize(_fixedLanguage ?? card.CodeLanguage) ?? CodeLanguageDetector.Detect(text);
        return new ElementContent([new CodeBlock(ContentText.Normalize(text), language)], card.Title) { SourceText = text };
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        var losses = new ConversionLosses();
        string text;
        string language;
        if (content.Blocks.Count == 1 && content.Blocks[0] is CodeBlock code)
        {
            text = code.Text;
            language = CodeLanguageDetector.Normalize(code.Language) ?? CodeLanguageDetector.Detect(text);
        }
        else if (content.SourceText is { } source && !string.IsNullOrWhiteSpace(source))
        {
            text = ContentText.Normalize(source);
            language = CodeLanguageDetector.Detect(text);
        }
        else
        {
            text = ContentTextWriter.Write(content, losses);
            language = CodeLanguageDetector.TryDetectCode(text) ??
                       (content.Blocks.Any(b => b is not ParagraphBlock) ? CodeLanguageDetector.Markdown : CodeLanguageDetector.PlainText);
        }

        return ContentImportResult.Accept(new ConvertedCardData(text, CodeLanguage: language, SuggestedTitle: TextContentAdapter.SuggestTitle(content)), losses);
    }
}

/// <summary>Bullet list: one row per line, two leading spaces per nesting level, "Numbered" marker for ordered content.</summary>
public sealed partial class BulletListContentAdapter : StoredFormatAdapter
{
    public BulletListContentAdapter()
        : base(CanvasItemType.BulletList, "Bullet list", (300, 210), ContentShape.Outline, growsWithRows: true)
    {
    }

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        string? marker = string.Equals(card.BulletMarkerStyle, "Numbered", StringComparison.OrdinalIgnoreCase) ? "Numbered" : null;
        var blocks = new List<ContentBlock>();
        foreach (string line in StoredLines(card.TextContent))
        {
            (int level, string rowText) = SplitIndent(line);
            blocks.Add(new ListItemBlock(StripMarker(rowText), level, null, marker));
        }

        return new ElementContent(blocks, card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        var losses = new ConversionLosses();
        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses);
        if (items.Count == 0 && !content.IsEmpty)
        {
            return ContentImportResult.Reject(ConversionMessages.NoTextRefused);
        }

        if (items.Any(i => i.Checked is not null))
        {
            losses.Add(ConversionMessages.CheckboxesDropped);
        }

        // WAVE2-MERGE: C is adding bullet indentation; two leading spaces per level is the stored form read here.
        string text = string.Join('\n', items.Select(i => new string(' ', i.Level * ContentTextParser.IndentWidth) + i.Text));
        bool numbered = items.Count > 0 && items.All(i => i.Marker == "Numbered");
        return ContentImportResult.Accept(new ConvertedCardData(text, BulletMarkerStyle: numbered ? "Numbered" : null, SuggestedTitle: content.Title), losses);
    }

    /// <summary>Removes a typed bullet or number marker ("• ", "- ", "1. ") from a stored row.</summary>
    internal static string StripMarker(string text) => LeadingMarker().Replace(text, string.Empty);

    [GeneratedRegex(@"^(?:[-*+•◦▪▸✓–—]|\d{1,3}[.)])\s+")]
    private static partial Regex LeadingMarker();
}

/// <summary>Tree: one node per line, two leading spaces per level (up to six levels).</summary>
public sealed class TreeViewContentAdapter : StoredFormatAdapter
{
    /// <summary>Deepest level the tree card shows (0-based).</summary>
    public const int MaxLevel = 5;

    public TreeViewContentAdapter()
        : base(CanvasItemType.TreeView, "Tree", (320, 240), ContentShape.Outline, growsWithRows: true)
    {
    }

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        var blocks = StoredLines(card.TextContent)
            .Select(SplitIndent)
            .Select(p => (ContentBlock)new ListItemBlock(p.Text, Math.Min(p.Level, MaxLevel)))
            .ToList();
        return new ElementContent(blocks, card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        var losses = new ConversionLosses();
        IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses, OutlineTableMode.RowsAsSubtrees);
        if (items.Count == 0 && !content.IsEmpty)
        {
            return ContentImportResult.Reject(ConversionMessages.NoTextRefused);
        }

        if (items.Any(i => i.Checked is not null))
        {
            losses.Add(ConversionMessages.CheckboxesDropped);
        }

        if (items.Any(i => i.Level > MaxLevel))
        {
            losses.Add($"Levels deeper than {MaxLevel + 1} are moved up to level {MaxLevel + 1}.");
        }

        string text = string.Join('\n', items.Select(i => new string(' ', Math.Min(i.Level, MaxLevel) * ContentTextParser.IndentWidth) + i.Text));
        return ContentImportResult.Accept(new ConvertedCardData(text, SuggestedTitle: content.Title), losses);
    }
}

/// <summary>Task list: one "[ ] text" / "[x] text" line per task (flat).</summary>
public sealed class TaskListContentAdapter : StoredFormatAdapter
{
    private static readonly string[] DoneHeaders = ["done", "✓", "✔", "status", "complete", "completed", "checked", "x"];
    private static readonly string[] DoneValues = ["✓", "✔", "x", "yes", "true", "done", "1", "y", "☑", "completed", "complete"];

    public TaskListContentAdapter()
        : base(CanvasItemType.TaskList, "Task list", (310, 230), ContentShape.Outline, growsWithRows: true)
    {
    }

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        var blocks = new List<ContentBlock>();
        foreach (string line in StoredLines(card.TextContent))
        {
            string trimmed = line.Trim();
            bool done = trimmed.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            string label = done || trimmed.StartsWith("[ ]", StringComparison.Ordinal)
                ? trimmed[3..].TrimStart()
                : BulletListContentAdapter.StripMarker(trimmed);
            blocks.Add(new ListItemBlock(label, 0, done));
        }

        return new ElementContent(blocks, card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        var losses = new ConversionLosses();
        List<(string Text, bool Done)> tasks;
        if (ContentShaping.TryGetTable(content, out List<List<string>> rows, out bool hasHeader, out bool other) && hasHeader &&
            FindDoneColumn(rows[0]) is int doneColumn)
        {
            if (other)
            {
                losses.Add(ConversionMessages.TextOutsideTableDropped);
            }

            tasks = rows.Skip(1)
                .Select(r => (Text: ContentText.JoinCells(r.Where((_, c) => c != doneColumn).ToList()),
                              Done: doneColumn < r.Count && DoneValues.Contains(r[doneColumn].Trim().ToLowerInvariant())))
                .Where(t => t.Text.Length > 0)
                .ToList();
        }
        else
        {
            IReadOnlyList<OutlineItem> items = ContentShaping.ToOutline(content, losses);
            if (items.Any(i => i.Level > 0))
            {
                losses.Add(ConversionMessages.NestingFlattened);
            }

            if (items.Any(i => i.IsHeading))
            {
                losses.Add("Headings become tasks too.");
            }

            tasks = items.Select(i => (i.Text, i.Checked ?? false)).ToList();
        }

        if (tasks.Count == 0 && !content.IsEmpty)
        {
            return ContentImportResult.Reject(ConversionMessages.NoTextRefused);
        }

        string text = string.Join('\n', tasks.Select(t => $"{(t.Done ? "[x]" : "[ ]")} {t.Text}"));
        return ContentImportResult.Accept(new ConvertedCardData(text, SuggestedTitle: content.Title), losses);
    }

    private static int? FindDoneColumn(IReadOnlyList<string> header)
    {
        for (int c = 0; c < header.Count; c++)
        {
            if (DoneHeaders.Contains(header[c].Trim().ToLowerInvariant()))
            {
                return c;
            }
        }

        return null;
    }
}

/// <summary>Link card: the stored text is the URL; the card title is the page title.</summary>
public sealed class LinkContentAdapter : StoredFormatAdapter
{
    public LinkContentAdapter(CanvasItemType type = CanvasItemType.Link, string displayName = "Link")
        : base(type, displayName, (300, 130), ContentShape.Single)
    {
    }

    public override string? TargetBlockReason => Type == CanvasItemType.Link ? null : "Old card type: it becomes a Link when the pad opens.";

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        // WAVE2-MERGE: C is adding page fetching (title/description/image) to Link cards; if the stored form becomes JSON,
        // read the URL (and description as a paragraph) from it here.
        string url = (card.TextContent ?? string.Empty).Trim();
        if (url.Length == 0)
        {
            return new ElementContent(null, card.Title);
        }

        return new ElementContent([new LinkBlock(url, card.Title)], card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context)
    {
        IReadOnlyList<LinkBlock> links = ContentShaping.ExtractLinks(content);
        if (links.Count == 0)
        {
            return ContentImportResult.Reject("No web address (http or https) found.");
        }

        var losses = new ConversionLosses();
        if (links.Count > 1)
        {
            losses.Add($"Only the first of {links.Count} links is kept. Use Split to make one Link card per link.");
        }

        string rest = ContentShaping.TextWithoutLinks(content);
        LinkBlock first = links[0];
        if (rest.Length > 0 && !string.Equals(rest, first.Title, StringComparison.Ordinal) && links.Count == 1)
        {
            losses.Add("Text other than the link is dropped.");
        }

        string title = first.Title ?? (Uri.TryCreate(first.Url, UriKind.Absolute, out Uri? uri) ? uri.Host : first.Url);
        return ContentImportResult.Accept(new ConvertedCardData(first.Url, SuggestedTitle: title), losses);
    }
}

/// <summary>Files, media, shortcuts and pad portals: they hold a file or a reference, not text, so they don't convert.</summary>
public sealed class MediaContentAdapter : StoredFormatAdapter
{
    public MediaContentAdapter(CanvasItemType type, string displayName, (double Width, double Height) defaultSize)
        : base(type, displayName, defaultSize, ContentShape.Single)
    {
    }

    public override string? SourceBlockReason => Type switch
    {
        CanvasItemType.BoardPortal => "A pad portal points to another pad; it has no content to convert.",
        CanvasItemType.Pdf => "Files and media keep their file.",
        _ => "Files and media keep their file. Use OCR or Transcribe to get their text."
    };

    public override string? TargetBlockReason => Type == CanvasItemType.BoardPortal
        ? "Pad portals are made from the elements bar."
        : "Needs a file: drop or import one instead.";

    public override ElementContent ToContent(CanvasItem card, ElementConversionContext context)
    {
        string reference = card.FilePath ?? card.OriginalFileName ?? card.TextContent ?? card.Title;
        string? caption = Type == CanvasItemType.BoardPortal ? card.Title : card.TextContent;
        return new ElementContent([new MediaBlock(reference, Type, caption)], card.Title);
    }

    protected override ContentImportResult Import(ElementContent content, ElementConversionContext context) =>
        ContentImportResult.Reject(TargetBlockReason ?? "Not a conversion target.");
}

/// <summary>A legacy type read like its replacement (Markdown → Code, Callout → Note, Browser → Link, Section → Frame); never a target.</summary>
public sealed class LegacyAliasAdapter : IElementContentAdapter
{
    private readonly IElementContentAdapter _inner;

    public LegacyAliasAdapter(CanvasItemType legacyType, IElementContentAdapter inner)
    {
        Type = legacyType;
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public CanvasItemType Type { get; }

    public string DisplayName => _inner.DisplayName;

    public (double Width, double Height) DefaultSize => _inner.DefaultSize;

    public string? SourceBlockReason => _inner.SourceBlockReason;

    public string? TargetBlockReason => "Old card type: it is replaced when the pad opens.";

    public bool GrowsWithRows => _inner.GrowsWithRows;

    public ContentShape Shape => _inner.Shape;

    public ElementContent ToContent(CanvasItem card, ElementConversionContext context) => _inner.ToContent(card, context);

    public ContentImportResult FromContent(ElementContent content, ElementConversionContext context) =>
        ContentImportResult.Reject(TargetBlockReason!);
}
