using System.Text;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// One block of neutral, structured card content. Every element type converts to and from an ordered list of these
/// (<see cref="ElementContent"/>), so converting between any two types needs no pairwise converter.
/// </summary>
public abstract record ContentBlock
{
    /// <summary>The block's text as plain lines (no Markdown), used for previews, splitting and searching.</summary>
    public abstract IEnumerable<string> PlainLines();
}

/// <summary>A section heading (level 1 is the biggest).</summary>
public sealed record HeadingBlock(string Text, int Level = 1) : ContentBlock
{
    public override IEnumerable<string> PlainLines() => [Text];
}

/// <summary>A paragraph: one or more consecutive lines of free text.</summary>
public sealed record ParagraphBlock(string Text) : ContentBlock
{
    public override IEnumerable<string> PlainLines() => ContentText.Lines(Text);
}

/// <summary>A list row. <paramref name="Level"/> is the indentation (0 = top), <paramref name="Checked"/> is null for a plain bullet.</summary>
/// <param name="Text">The row text without its marker.</param>
/// <param name="Level">Indentation depth, 0 for top-level rows.</param>
/// <param name="Checked">True/false for a task row, null for a plain bullet.</param>
/// <param name="Marker">"Numbered" for ordered lists; null for bullets.</param>
public sealed record ListItemBlock(string Text, int Level = 0, bool? Checked = null, string? Marker = null) : ContentBlock
{
    public override IEnumerable<string> PlainLines() => [Text];
}

/// <summary>A table row. The first row of a table may be its header.</summary>
public sealed record TableRowBlock(IReadOnlyList<string> Cells, bool IsHeader = false) : ContentBlock
{
    public override IEnumerable<string> PlainLines() => [ContentText.JoinCells(Cells)];

    public bool Equals(TableRowBlock? other) =>
        other is not null && IsHeader == other.IsHeader && Cells.SequenceEqual(other.Cells, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsHeader);
        foreach (string cell in Cells)
        {
            hash.Add(cell, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Source code or another formal text (JSON, YAML, Mermaid, LaTeX) with its language.</summary>
public sealed record CodeBlock(string Text, string? Language = null) : ContentBlock
{
    public override IEnumerable<string> PlainLines() => ContentText.Lines(Text);
}

/// <summary>A web address with an optional title.</summary>
public sealed record LinkBlock(string Url, string? Title = null) : ContentBlock
{
    public override IEnumerable<string> PlainLines() =>
        [string.IsNullOrWhiteSpace(Title) || string.Equals(Title, Url, StringComparison.Ordinal) ? Url : $"{Title} {Url}"];
}

/// <summary>A file, image, audio or other media reference that has no text of its own.</summary>
public sealed record MediaBlock(string Reference, CanvasItemType Kind, string? Caption = null) : ContentBlock
{
    public override IEnumerable<string> PlainLines() =>
        string.IsNullOrWhiteSpace(Caption) ? [Path.GetFileName(Reference)] : [Caption];
}

/// <summary>A labelled value such as "Email: a@b.c" or "Blue: #3B82F6".</summary>
public sealed record KeyValueBlock(string Key, string Value) : ContentBlock
{
    /// <summary>"Key: first line" followed by any further lines of a multi-line value.</summary>
    public override IEnumerable<string> PlainLines()
    {
        IReadOnlyList<string> lines = ContentText.Lines(Value);
        return lines.Count <= 1 ? [$"{Key}: {Value}"] : lines.Skip(1).Prepend($"{Key}: {lines[0]}");
    }
}

/// <summary>
/// Neutral structured content of a card: an ordered list of <see cref="ContentBlock"/>s plus the card title for context.
/// Every element type implements <c>ToContent</c> and <c>FromContent</c> once (see <see cref="IConvertibleElementCore"/>
/// and <see cref="IElementContentAdapter"/>); conversion between any two types goes through this model.
/// </summary>
public sealed record ElementContent
{
    public ElementContent(IEnumerable<ContentBlock>? blocks = null, string? title = null)
    {
        Blocks = blocks?.Where(b => b is not null).ToList() ?? [];
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
    }

    /// <summary>Content with no blocks.</summary>
    public static ElementContent Empty { get; } = new();

    /// <summary>
    /// Content of a Secret: no blocks and <see cref="IsSensitive"/> set. Every adapter refuses it, so a secret's value can
    /// never travel into another card.
    /// </summary>
    public static ElementContent Sensitive { get; } = new() { IsSensitive = true };

    public IReadOnlyList<ContentBlock> Blocks { get; }

    /// <summary>The source card's title (context for headings, labels and diagram roots); not part of the content itself.</summary>
    public string? Title { get; init; }

    /// <summary>True for secret content: it must never be converted, combined, split or previewed.</summary>
    public bool IsSensitive { get; init; }

    /// <summary>What the source element holds that neutral content cannot express (reported as a loss on conversion).</summary>
    public IReadOnlyList<string> Omissions { get; init; } = [];

    /// <summary>
    /// The verbatim text the blocks were read from, when the content came from free text (a note, a code card, selected
    /// lines). Text-shaped targets (Code, Frame, QR code, LaTeX) keep it as typed instead of re-writing the blocks.
    /// Dropped by <see cref="WithBlocks"/>; never part of equality.
    /// </summary>
    public string? SourceText { get; init; }

    public bool IsEmpty => Blocks.Count == 0 || Blocks.All(b => b.PlainLines().All(string.IsNullOrWhiteSpace));

    /// <summary>Every non-blank plain line of every block, in order.</summary>
    public IReadOnlyList<string> PlainLines() =>
        Blocks.SelectMany(b => b.PlainLines()).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();

    public ElementContent WithBlocks(IEnumerable<ContentBlock> blocks) => new(blocks, Title) { IsSensitive = IsSensitive, Omissions = Omissions };

    public bool Equals(ElementContent? other) =>
        other is not null && IsSensitive == other.IsSensitive && Blocks.SequenceEqual(other.Blocks);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsSensitive);
        foreach (ContentBlock block in Blocks)
        {
            hash.Add(block);
        }

        return hash.ToHashCode();
    }

    /// <summary>A compact, canonical dump of the blocks (one per line), handy in tests and logs.</summary>
    public string Describe()
    {
        if (IsSensitive)
        {
            return "<sensitive>";
        }

        var sb = new StringBuilder();
        foreach (ContentBlock block in Blocks)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(block switch
            {
                HeadingBlock h => $"H{h.Level} {h.Text}",
                ParagraphBlock p => $"P {p.Text.Replace("\n", "⏎", StringComparison.Ordinal)}",
                ListItemBlock l => $"L{l.Level}{(l.Checked is null ? string.Empty : l.Checked.Value ? "[x]" : "[ ]")}{(l.Marker is null ? string.Empty : "#" + l.Marker)} {l.Text}",
                TableRowBlock t => $"{(t.IsHeader ? "TH" : "TR")} {string.Join(" ¦ ", t.Cells)}",
                CodeBlock c => $"C({c.Language}) {c.Text.Replace("\n", "⏎", StringComparison.Ordinal)}",
                LinkBlock k => $"A {k.Url}{(k.Title is null ? string.Empty : " \"" + k.Title + "\"")}",
                MediaBlock m => $"M {m.Kind} {m.Reference}",
                KeyValueBlock kv => $"KV {kv.Key} = {kv.Value}",
                _ => block.ToString()
            });
        }

        return sb.ToString();
    }
}

/// <summary>Small text helpers shared by the conversion pipeline.</summary>
public static class ContentText
{
    /// <summary>Splits text into lines on any line break ("\r\n", "\n" or "\r").</summary>
    public static IReadOnlyList<string> Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : Normalize(text).Split('\n');

    /// <summary>Line breaks normalised to "\n".</summary>
    public static string Normalize(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>
    /// One line for a table row: one cell as is, two cells as "key: value", more as "a | b | c" (each form is read back
    /// into cells by the table import, so the round trip keeps the columns).
    /// </summary>
    public static string JoinCells(IReadOnlyList<string> cells)
    {
        List<string> clean = cells.Select(c => ElementText.OneLine(c)).ToList();
        while (clean.Count > 1 && clean[^1].Length == 0)
        {
            clean.RemoveAt(clean.Count - 1);
        }

        return clean.Count switch
        {
            0 => string.Empty,
            1 => clean[0],
            2 when clean[0].Length > 0 && !clean[0].Contains(':') => $"{clean[0]}: {clean[1]}",
            _ => string.Join(" | ", clean)
        };
    }

    /// <summary>Shortens text to one line of at most <paramref name="max"/> characters (with an ellipsis).</summary>
    public static string Shorten(string? text, int max)
    {
        string line = ElementText.OneLine(text);
        return line.Length <= max ? line : line[..Math.Max(1, max - 1)].TrimEnd() + "…";
    }
}
