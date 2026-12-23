using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Voice;

/// <summary>A task row of a TaskList card.</summary>
public sealed record TaskRow(string Text, bool IsDone);

/// <summary>A node of a TreeView card's outline.</summary>
public sealed record OutlineNode(string Text, int Depth);

/// <summary>A Table card's grid: the header row (when it has one) and the body rows.</summary>
public sealed record TableGrid(IReadOnlyList<string>? Header, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public int ColumnCount => Math.Max(Header?.Count ?? 0, Rows.Count == 0 ? 0 : Rows.Max(r => r.Count));
}

/// <summary>
/// Reads the stored text of structured cards (bullets, tasks, tree outlines, tables, frames) the way the cards store it,
/// for the voice features. Never throws on odd or legacy content.
/// </summary>
public static partial class CardStructure
{
    /// <summary>Non-empty, trimmed-end lines.</summary>
    public static IReadOnlyList<string> Lines(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
                .Split('\n')
                .Select(l => l.TrimEnd())
                .Where(l => l.Trim().Length > 0)
                .ToList();

    /// <summary>Bullet rows with their markers ("-", "*", "•", "1.") removed.</summary>
    public static IReadOnlyList<string> BulletRows(string? text) =>
        Lines(text).Select(l => StripListMarker(l.Trim())).Where(l => l.Length > 0).ToList();

    /// <summary>Task rows ("[x] done", "[ ] open"; plain lines count as open).</summary>
    public static IReadOnlyList<TaskRow> TaskRows(string? text)
    {
        var rows = new List<TaskRow>();
        foreach (string raw in Lines(text))
        {
            string line = StripListMarker(raw.Trim());
            bool done = false;
            if (line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase))
            {
                done = true;
                line = line[3..].Trim();
            }
            else if (line.StartsWith("[ ]", StringComparison.Ordinal) || line.StartsWith("[]", StringComparison.Ordinal))
            {
                line = line[(line[1] == ']' ? 2 : 3)..].Trim();
            }

            if (line.Length > 0)
            {
                rows.Add(new TaskRow(line, done));
            }
        }

        return rows;
    }

    /// <summary>Outline nodes of a TreeView card (two spaces or one tab per level).</summary>
    public static IReadOnlyList<OutlineNode> OutlineNodes(string? text)
    {
        var nodes = new List<OutlineNode>();
        foreach (string raw in Lines(text))
        {
            int spaces = 0;
            foreach (char ch in raw)
            {
                if (ch == ' ')
                {
                    spaces++;
                }
                else if (ch == '\t')
                {
                    spaces += 2;
                }
                else
                {
                    break;
                }
            }

            string title = StripListMarker(raw.Trim());
            if (title.Length > 0)
            {
                nodes.Add(new OutlineNode(title, spaces / 2));
            }
        }

        return nodes;
    }

    /// <summary>
    /// The grid of a Table card: D1's JSON data (<c>{"hasHeaderRow":true,"cells":[[…]]}</c>), or legacy text (a Markdown
    /// table, TSV or CSV) whose first row is the header. Null when there is no grid.
    /// </summary>
    // WAVE2-MERGE: once D1's TableElementCore is on main, load with TableElementCore.Load and read its cells instead.
    public static TableGrid? Table(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                JsonElement root = doc.RootElement;
                bool hasHeader = !TryGetProperty(root, "hasHeaderRow", out JsonElement headerFlag) || headerFlag.ValueKind != JsonValueKind.False;
                if (TryGetProperty(root, "cells", out JsonElement cells) && cells.ValueKind == JsonValueKind.Array)
                {
                    List<IReadOnlyList<string>> rows = cells.EnumerateArray()
                        .Where(r => r.ValueKind == JsonValueKind.Array)
                        .Select(r => (IReadOnlyList<string>)r.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : c.ToString()).Select(c => c.Trim()).ToList())
                        .Where(r => r.Any(c => c.Length > 0))
                        .ToList();
                    return Grid(rows, hasHeader);
                }
            }
            catch (JsonException)
            {
                // Not JSON after all: read it as delimited text below.
            }
        }

        IReadOnlyList<string> lines = Lines(trimmed);
        if (lines.Count == 0)
        {
            return null;
        }

        List<IReadOnlyList<string>> parsed;
        if (lines.All(l => l.TrimStart().StartsWith('|')))
        {
            parsed = lines
                .Where(l => !MarkdownSeparatorRow().IsMatch(l))
                .Select(l => (IReadOnlyList<string>)l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList())
                .ToList();
        }
        else if (lines.Any(l => l.Contains('\t')))
        {
            parsed = lines.Select(l => (IReadOnlyList<string>)l.Split('\t').Select(c => c.Trim()).ToList()).ToList();
        }
        else if (lines.All(l => l.Contains(',')))
        {
            parsed = lines.Select(l => (IReadOnlyList<string>)SplitCsvLine(l)).ToList();
        }
        else
        {
            return null;
        }

        return Grid(parsed, hasHeader: true);
    }

    /// <summary>A Frame's description: D1's JSON data (<c>{"description":…}</c>) or a legacy SectionHeader's plain text.</summary>
    public static string? FrameDescription(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                return TryGetProperty(doc.RootElement, "description", out JsonElement d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()?.Trim()
                    : null;
            }
            catch (JsonException)
            {
                return trimmed;
            }
        }

        return trimmed;
    }

    /// <summary>Markdown to readable text: headings, emphasis, code fences, links ([t](u) → t), images and list markers removed.</summary>
    public static string StripMarkdown(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string result = CodeFence().Replace(text, string.Empty);
        result = MarkdownImage().Replace(result, "$1");
        result = MarkdownLink().Replace(result, "$1");
        result = InlineCode().Replace(result, "$1");
        result = Emphasis().Replace(result, "$2");
        var lines = new List<string>();
        foreach (string raw in Lines(result))
        {
            string line = raw.Trim();
            line = HeadingMarker().Replace(line, string.Empty);
            line = line.StartsWith('>') ? line.TrimStart('>').Trim() : line;
            line = StripListMarker(line);
            if (line.Length > 0 && !MarkdownSeparatorRow().IsMatch(line))
            {
                lines.Add(line);
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// The card's plain text, the way "Copy plain" reads it: rows as lines, a table as "a | b" lines, a frame's
    /// description. Empty for Secret cards and cards without text.
    /// </summary>
    public static string PlainText(CardContent card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.IsSecret)
        {
            return string.Empty;
        }

        // Live cards carry their element's own ToPlainText() (one rendering for Copy plain, search, AI and voice).
        if (card.PlainText is not null)
        {
            return card.PlainText.Trim();
        }

        return card.Type switch
        {
            CanvasItemType.BulletList => string.Join('\n', BulletRows(card.Text)),
            CanvasItemType.TaskList => string.Join('\n', TaskRows(card.Text).Select(r => r.Text)),
            CanvasItemType.TreeView => string.Join('\n', OutlineNodes(card.Text).Select(n => n.Text)),
            CanvasItemType.Table => Table(card.Text) is { } grid
                ? string.Join('\n', (grid.Header is null ? grid.Rows : grid.Rows.Prepend(grid.Header)).Select(r => string.Join(" | ", r)))
                : string.Empty,
            CanvasItemType.Frame or CanvasItemType.SectionHeader => FrameDescription(card.Text) ?? string.Empty,
            CanvasItemType.Markdown => StripMarkdown(card.Text),
            CanvasItemType.Code when IsMarkdownLanguage(card.CodeLanguage) => StripMarkdown(card.Text),
            CanvasItemType.Text or CanvasItemType.Callout or CanvasItemType.Code => card.Text?.Trim() ?? string.Empty,
            _ when LooksLikeJson(card.Text) => string.Empty,
            _ => card.Text?.Trim() ?? string.Empty
        };
    }

    public static bool IsMarkdownLanguage(string? language) =>
        language is not null && (language.Equals("markdown", StringComparison.OrdinalIgnoreCase) || language.Equals("md", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when stored text is element JSON data rather than readable text.</summary>
    public static bool LooksLikeJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string t = text.TrimStart();
        return (t.StartsWith('{') || t.StartsWith('[')) && text.TrimEnd().EndsWith(t[0] == '{' ? '}' : ']');
    }

    /// <summary>Removes one leading list marker ("- ", "* ", "• ", "1. ", "1) ").</summary>
    public static string StripListMarker(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        Match m = ListMarker().Match(line);
        return m.Success ? line[m.Length..].Trim() : line.Trim();
    }

    private static TableGrid? Grid(List<IReadOnlyList<string>> rows, bool hasHeader)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        return hasHeader && rows.Count > 1
            ? new TableGrid(rows[0], rows.Skip(1).ToList())
            : hasHeader
                ? new TableGrid(rows[0], [])
                : new TableGrid(null, rows);
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (ch == ',' && !quoted)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    [GeneratedRegex(@"^\s*(?:[-*+•◦▪▸—–]|\d{1,3}[.)])\s+")]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$")]
    private static partial Regex MarkdownSeparatorRow();

    [GeneratedRegex(@"```[\s\S]*?```")]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownImage();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"`([^`]*)`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"(\*\*|__|\*|_|~~)(\S(?:.*?\S)?)\1")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"^#{1,6}\s*")]
    private static partial Regex HeadingMarker();
}
