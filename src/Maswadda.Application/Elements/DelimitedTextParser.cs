using System.Text;

namespace Maswadda.Application.Elements;

/// <summary>
/// Parses pasted tabular text into rows of cells: TSV (Excel/Sheets copy), CSV or semicolon CSV with RFC 4180 quoting
/// (quoted fields, doubled quotes, line breaks inside quotes), and Markdown pipe tables. Writes CSV/TSV back out.
/// </summary>
public static class DelimitedTextParser
{
    /// <summary>Parses <paramref name="text"/>; the delimiter is detected when not given. Rows may be ragged.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Parse(string? text, char? delimiter = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (delimiter is null && LooksLikeMarkdownTable(normalized))
        {
            return ParseMarkdownTable(normalized);
        }

        return ParseDelimited(normalized, delimiter ?? DetectDelimiter(normalized));
    }

    /// <summary>Tab when the first line has a tab outside quotes; otherwise the more frequent of comma and semicolon; comma by default.</summary>
    public static char DetectDelimiter(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return ',';
        }

        int tabs = 0;
        int commas = 0;
        int semicolons = 0;
        bool inQuotes = false;
        foreach (char ch in text)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                if (ch is '\n' or '\r')
                {
                    break;
                }

                switch (ch)
                {
                    case '\t': tabs++; break;
                    case ',': commas++; break;
                    case ';': semicolons++; break;
                }
            }
        }

        if (tabs > 0)
        {
            return '\t';
        }

        return semicolons > commas ? ';' : ',';
    }

    /// <summary>Writes rows as delimited text, quoting cells that contain the delimiter, quotes or line breaks.</summary>
    public static string Write(IEnumerable<IReadOnlyList<string>> rows, char delimiter = ',')
    {
        ArgumentNullException.ThrowIfNull(rows);
        StringBuilder sb = new();
        bool first = true;
        foreach (IReadOnlyList<string> row in rows)
        {
            if (!first)
            {
                sb.Append("\r\n");
            }

            first = false;
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append(delimiter);
                }

                sb.Append(QuoteIfNeeded(row[c] ?? string.Empty, delimiter));
            }
        }

        return sb.ToString();
    }

    private static string QuoteIfNeeded(string cell, char delimiter)
    {
        bool needsQuotes = cell.Contains(delimiter) || cell.Contains('"') || cell.Contains('\n') || cell.Contains('\r') ||
                           (cell.Length > 0 && (char.IsWhiteSpace(cell[0]) || char.IsWhiteSpace(cell[^1])) && delimiter != '\t');
        return needsQuotes ? $"\"{cell.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : cell;
    }

    private static List<IReadOnlyList<string>> ParseDelimited(string text, char delimiter)
    {
        List<IReadOnlyList<string>> rows = [];
        List<string> row = [];
        StringBuilder cell = new();
        bool inQuotes = false;
        bool cellWasQuoted = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }

                continue;
            }

            if (ch == '"' && cell.Length == 0 && !cellWasQuoted)
            {
                inQuotes = true;
                cellWasQuoted = true;
            }
            else if (ch == delimiter)
            {
                row.Add(cell.ToString());
                cell.Clear();
                cellWasQuoted = false;
            }
            else if (ch == '\n')
            {
                row.Add(cell.ToString());
                rows.Add(row);
                row = [];
                cell.Clear();
                cellWasQuoted = false;
            }
            else
            {
                cell.Append(ch);
            }
        }

        // The final line counts unless the text simply ended with a line break.
        if (cell.Length > 0 || row.Count > 0 || cellWasQuoted)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static bool LooksLikeMarkdownTable(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length >= 2 && lines[0].StartsWith('|') && IsMarkdownAlignmentRow(lines[1]);
    }

    private static bool IsMarkdownAlignmentRow(string line)
    {
        string trimmed = line.Trim().Trim('|');
        if (trimmed.Length == 0)
        {
            return false;
        }

        return trimmed.Split('|').All(part =>
        {
            string p = part.Trim();
            return p.Length > 0 && p.Trim(':').Length > 0 && p.Trim(':').All(c => c == '-');
        });
    }

    private static List<IReadOnlyList<string>> ParseMarkdownTable(string text)
    {
        List<IReadOnlyList<string>> rows = [];
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            if (i == 1 && IsMarkdownAlignmentRow(lines[i]))
            {
                continue;
            }

            rows.Add(SplitMarkdownRow(lines[i]));
        }

        return rows;
    }

    private static List<string> SplitMarkdownRow(string line)
    {
        string inner = line.Trim();
        if (inner.StartsWith('|'))
        {
            inner = inner[1..];
        }

        if (inner.EndsWith('|') && !inner.EndsWith("\\|", StringComparison.Ordinal))
        {
            inner = inner[..^1];
        }

        List<string> cells = [];
        StringBuilder cell = new();
        for (int i = 0; i < inner.Length; i++)
        {
            char ch = inner[i];
            if (ch == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (ch == '|')
            {
                cells.Add(UnescapeMarkdownCell(cell.ToString()));
                cell.Clear();
            }
            else
            {
                cell.Append(ch);
            }
        }

        cells.Add(UnescapeMarkdownCell(cell.ToString()));
        return cells;
    }

    private static string UnescapeMarkdownCell(string cell) =>
        cell.Trim().Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase).Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase);
}
