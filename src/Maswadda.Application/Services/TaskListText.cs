namespace Maswadda.Application.Services;

/// <summary>One checklist row parsed from a Task List element's stored text.</summary>
/// <param name="RowIndex">Zero-based index among the non-empty rows (the same index the card shows).</param>
/// <param name="Text">Row label without its checkbox marker.</param>
/// <param name="IsDone">Whether the row is ticked.</param>
public sealed record TaskListRow(int RowIndex, string Text, bool IsDone);

/// <summary>
/// Reads and edits the checklist text a Task List element stores: one row per line, written as
/// <c>[ ] open</c> or <c>[x] done</c>, indented two spaces per nesting level. Markdown-style <c>- [ ]</c> rows and
/// plain lines are accepted when reading.
/// </summary>
public static class TaskListText
{
    /// <summary>Parses every non-empty line into a row.</summary>
    public static IReadOnlyList<TaskListRow> Parse(string? text)
    {
        var rows = new List<TaskListRow>();
        foreach (string line in SplitLines(text))
        {
            if (TryParseLine(line, out string label, out bool done))
            {
                rows.Add(new TaskListRow(rows.Count, label, done));
            }
        }

        return rows;
    }

    /// <summary>Returns the text with row <paramref name="rowIndex"/> ticked or unticked; other lines are kept as they are.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The row does not exist.</exception>
    public static string SetRowDone(string? text, int rowIndex, bool done)
    {
        string[] lines = SplitLines(text);
        int current = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!TryParseLine(lines[i], out string label, out _))
            {
                continue;
            }

            current++;
            if (current == rowIndex)
            {
                // Keep the row's indentation: nested checklist rows (two spaces per level) stay nested.
                string indent = lines[i][..(lines[i].Length - lines[i].TrimStart(' ', '\t').Length)];
                lines[i] = $"{indent}{(done ? "[x]" : "[ ]")} {label}";
                return string.Join('\n', lines);
            }
        }

        throw new ArgumentOutOfRangeException(nameof(rowIndex), rowIndex, "The task list has no row with that index.");
    }

    /// <summary>
    /// Adds open rows for <paramref name="labels"/> one level under row <paramref name="rowIndex"/>, after the rows it already has under it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The row does not exist.</exception>
    public static string InsertUnder(string? text, int rowIndex, IEnumerable<string> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        List<string> lines = [.. SplitLines(text)];
        List<int> rows = [.. Enumerable.Range(0, lines.Count).Where(i => lines[i].Trim().Length > 0)];
        ArgumentOutOfRangeException.ThrowIfNegative(rowIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(rowIndex, rows.Count);
        int parent = rows[rowIndex];
        string indent = IndentOf(lines[parent]);
        int last = rows.Skip(rowIndex + 1).TakeWhile(i => WidthOf(lines[i]) > WidthOf(lines[parent])).DefaultIfEmpty(parent).Last();
        lines.InsertRange(last + 1, labels.Select(label => $"{indent}  [ ] {label}"));
        return string.Join('\n', lines);

        static string IndentOf(string line) => line[..^line.TrimStart(' ', '\t').Length];
        static int WidthOf(string line) => IndentOf(line).Sum(c => c == '\t' ? 2 : 1);
    }

    private static string[] SplitLines(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static bool TryParseLine(string rawLine, out string label, out bool done)
    {
        string trimmed = rawLine.Trim();
        label = string.Empty;
        done = false;
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            string afterBullet = trimmed[2..].TrimStart();
            if (afterBullet.StartsWith('['))
            {
                trimmed = afterBullet;
            }
        }

        if (trimmed.Length >= 3 && trimmed[0] == '[' && trimmed[2] == ']')
        {
            char mark = trimmed[1];
            done = mark is 'x' or 'X';
            label = trimmed[3..].Trim();
            return true;
        }

        label = trimmed;
        return true;
    }
}
