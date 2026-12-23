using System.Text;

namespace Maswadda.Application.Elements;

/// <summary>Markdown building blocks shared by every element's "Copy with format" rendering.</summary>
public static class MarkdownBlocks
{
    /// <summary>The title as a level-2 heading followed by a blank line, or an empty string when the title is blank.</summary>
    public static string Heading(string? title, int level = 2)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        int safeLevel = Math.Clamp(level, 1, 6);
        string singleLine = CollapseWhitespace(title);
        return $"{new string('#', safeLevel)} {singleLine}\n\n";
    }

    /// <summary>A fenced code block whose fence is longer than any backtick run inside <paramref name="content"/>.</summary>
    public static string Fence(string? content, string? infoString = null)
    {
        string body = NormalizeNewlines(content ?? string.Empty).TrimEnd('\n');
        string fence = new('`', Math.Max(3, LongestRun(body, '`') + 1));
        string info = string.IsNullOrWhiteSpace(infoString) ? string.Empty : infoString.Trim();
        return $"{fence}{info}\n{body}\n{fence}";
    }

    /// <summary>Inline code that stays intact even when the text itself contains backticks.</summary>
    public static string InlineCode(string? text)
    {
        string value = NormalizeNewlines(text ?? string.Empty).Replace('\n', ' ');
        if (value.Length == 0)
        {
            return "``";
        }

        string ticks = new('`', LongestRun(value, '`') + 1);
        bool pad = value.StartsWith('`') || value.EndsWith('`');
        return pad ? $"{ticks} {value} {ticks}" : $"{ticks}{value}{ticks}";
    }

    /// <summary>Escapes characters that would otherwise change inline Markdown formatting.</summary>
    public static string EscapeInline(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        StringBuilder sb = new(text.Length + 8);
        foreach (char ch in text)
        {
            if (ch is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '#')
            {
                sb.Append('\\');
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>A task-list item: <c>- [ ] text</c> or <c>- [x] text</c>.</summary>
    public static string TaskItem(string? text, bool isDone) =>
        $"- [{(isDone ? 'x' : ' ')}] {CollapseWhitespace(text ?? string.Empty)}";

    /// <summary>
    /// A GitHub-flavoured Markdown table. Ragged rows are padded, pipes are escaped and line breaks inside a cell become
    /// <c>&lt;br&gt;</c>. When <paramref name="headers"/> is empty, spreadsheet-style column letters are used.
    /// <paramref name="alignments"/> sets each column's alignment marker (<c>:---</c>, <c>:---:</c>, <c>---:</c>); missing
    /// entries stay unaligned. <see cref="NumericRightAlignments"/> right-aligns the columns that hold only numbers.
    /// </summary>
    public static string Table(
        IReadOnlyList<string>? headers,
        IEnumerable<IReadOnlyList<string>> rows,
        IReadOnlyList<MarkdownColumnAlignment>? alignments = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<IReadOnlyList<string>> body = rows.ToList();
        int columns = Math.Max(headers?.Count ?? 0, body.Count == 0 ? 0 : body.Max(r => r.Count));
        if (columns == 0)
        {
            return string.Empty;
        }

        IReadOnlyList<string> head = headers is { Count: > 0 }
            ? headers
            : Enumerable.Range(0, columns).Select(ColumnLetter).ToList();

        StringBuilder sb = new();
        AppendRow(sb, head, columns);
        sb.Append('|');
        for (int c = 0; c < columns; c++)
        {
            MarkdownColumnAlignment alignment = alignments is not null && c < alignments.Count ? alignments[c] : MarkdownColumnAlignment.None;
            sb.Append(alignment switch
            {
                MarkdownColumnAlignment.Left => " :--- |",
                MarkdownColumnAlignment.Center => " :---: |",
                MarkdownColumnAlignment.Right => " ---: |",
                _ => " --- |"
            });
        }

        sb.Append('\n');
        foreach (IReadOnlyList<string> row in body)
        {
            AppendRow(sb, row, columns);
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Right alignment for every column whose non-empty body cells are all numbers (currency symbols, thousands separators,
    /// percent signs and a leading sign are allowed, e.g. "1,250", "-3.5", "$12", "40%"); other columns stay unaligned.
    /// Columns without any value stay unaligned too.
    /// </summary>
    public static IReadOnlyList<MarkdownColumnAlignment> NumericRightAlignments(IEnumerable<IReadOnlyList<string>> rows, int columns)
    {
        ArgumentNullException.ThrowIfNull(rows);
        int count = Math.Max(0, columns);
        bool[] sawNumber = new bool[count];
        bool[] sawText = new bool[count];
        foreach (IReadOnlyList<string> row in rows)
        {
            for (int c = 0; c < count && c < row.Count; c++)
            {
                string cell = row[c]?.Trim() ?? string.Empty;
                if (cell.Length == 0)
                {
                    continue;
                }

                if (IsNumericCell(cell))
                {
                    sawNumber[c] = true;
                }
                else
                {
                    sawText[c] = true;
                }
            }
        }

        MarkdownColumnAlignment[] result = new MarkdownColumnAlignment[count];
        for (int c = 0; c < count; c++)
        {
            result[c] = sawNumber[c] && !sawText[c] ? MarkdownColumnAlignment.Right : MarkdownColumnAlignment.None;
        }

        return result;
    }

    /// <summary>True for a cell that reads as one number ("12", "-3.5", "1,250.00", "$12", "40%", "€ 9").</summary>
    public static bool IsNumericCell(string? cell)
    {
        if (string.IsNullOrWhiteSpace(cell))
        {
            return false;
        }

        string value = cell.Trim().Trim('$', '€', '£', '¥', '%', ' ').Replace(",", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal);
        return value.Length > 0 &&
               value.Any(char.IsAsciiDigit) &&
               decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _);
    }

    /// <summary>Spreadsheet-style column name: 0 → A, 25 → Z, 26 → AA.</summary>
    public static string ColumnLetter(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        StringBuilder sb = new();
        int n = index + 1;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }

        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string> cells, int columns)
    {
        sb.Append('|');
        for (int c = 0; c < columns; c++)
        {
            string cell = c < cells.Count ? cells[c] ?? string.Empty : string.Empty;
            sb.Append(' ').Append(EscapeTableCell(cell)).Append(" |");
        }

        sb.Append('\n');
    }

    private static string EscapeTableCell(string cell) =>
        NormalizeNewlines(cell).Trim().Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal);

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static int LongestRun(string text, char ch)
    {
        int longest = 0;
        int current = 0;
        foreach (char c in text)
        {
            current = c == ch ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        return longest;
    }
}

/// <summary>Alignment marker of a Markdown table column.</summary>
public enum MarkdownColumnAlignment
{
    None = 0,
    Left = 1,
    Center = 2,
    Right = 3
}
