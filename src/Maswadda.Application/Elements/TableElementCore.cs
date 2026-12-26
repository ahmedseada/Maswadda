namespace Maswadda.Application.Elements;

/// <summary>Persisted data of a Table element: a rectangular grid of cells, optionally with a header row.</summary>
public sealed class TableElementData
{
    public bool HasHeaderRow { get; set; } = true;

    /// <summary>Row-major cells. <see cref="TableElementCore"/> keeps this rectangular.</summary>
    public List<List<string>> Cells { get; set; } = [];
}

/// <summary>A cell coordinate (0-based row and column).</summary>
public readonly record struct TableCellPosition(int Row, int Column);

/// <summary>Keyboard moves inside the grid editor.</summary>
public enum TableNavigation
{
    /// <summary>Tab: next cell, wrapping to the next row.</summary>
    Next = 0,

    /// <summary>Shift+Tab: previous cell, wrapping to the previous row.</summary>
    Previous = 1,

    /// <summary>Enter: the cell below.</summary>
    Down = 2,

    /// <summary>Shift+Enter: the cell above.</summary>
    Up = 3
}

/// <summary>Outcome of pasting tabular text into the grid.</summary>
public readonly record struct TablePasteResult(int RowsPasted, int ColumnsPasted, bool TableGrew);

/// <summary>
/// Table element core: an editable grid with header row, row/column insert and delete, Tab/Enter navigation that grows
/// the table at the end, and TSV/CSV/Markdown paste. Copy plain = TSV; Copy with format = a Markdown table.
/// </summary>
public sealed partial class TableElementCore : ElementCoreBase<TableElementData>
{
    public const int DefaultRows = 3;
    public const int DefaultColumns = 3;
    public const int MaxRows = 1000;
    public const int MaxColumns = 64;

    public TableElementCore(TableElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Normalize();
    }

    /// <summary>Loads stored content; non-JSON text (CSV, TSV or a Markdown table) is parsed into a grid.</summary>
    public static TableElementCore Load(string? stored) =>
        new(LoadData(stored, CreateDefaultData, legacy => FromDelimited(legacy, firstRowIsHeader: true).Data));

    /// <summary>A grid of the default size without a text in it.</summary>
    public static TableElementCore CreateEmpty() => new(new TableElementData
    {
        HasHeaderRow = true,
        Cells = Enumerable.Range(0, DefaultRows).Select(_ => NewRow(DefaultColumns)).ToList()
    });

    /// <summary>Builds a table from pasted or imported tabular text.</summary>
    public static TableElementCore FromDelimited(string? text, bool firstRowIsHeader, char? delimiter = null)
    {
        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse(text, delimiter);
        if (rows.Count == 0)
        {
            return new TableElementCore();
        }

        TableElementData data = new()
        {
            HasHeaderRow = firstRowIsHeader,
            Cells = rows.Take(MaxRows).Select(r => r.Take(MaxColumns).ToList()).ToList()
        };
        return new TableElementCore(data);
    }

    /// <summary>True when clipboard text holds more than one cell (tab, line break or a Markdown table), so it should fill the grid instead of one cell.</summary>
    public static bool IsMultiCellText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string trimmed = text.TrimEnd('\r', '\n');
        return trimmed.Contains('\t') || trimmed.Contains('\n') || trimmed.Contains('\r');
    }

    public int RowCount => Data.Cells.Count;

    public int ColumnCount => Data.Cells.Count == 0 ? 0 : Data.Cells[0].Count;

    public bool HasHeaderRow => Data.HasHeaderRow;

    public string GetCell(int row, int column)
    {
        EnsureInRange(row, column);
        return Data.Cells[row][column];
    }

    public void SetCell(int row, int column, string? value)
    {
        EnsureInRange(row, column);
        Data.Cells[row][column] = value ?? string.Empty;
    }

    public void SetHasHeaderRow(bool hasHeaderRow) => Data.HasHeaderRow = hasHeaderRow;

    /// <summary>Inserts an empty row at <paramref name="index"/> (0..RowCount). Returns false at the row limit.</summary>
    public bool InsertRow(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, RowCount);
        if (RowCount >= MaxRows)
        {
            return false;
        }

        Data.Cells.Insert(index, NewRow(ColumnCount));
        return true;
    }

    public bool AddRow() => InsertRow(RowCount);

    /// <summary>Removes a row; the last remaining row is cleared instead so the table never becomes empty.</summary>
    public void RemoveRow(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, RowCount);
        if (RowCount == 1)
        {
            Data.Cells[0] = NewRow(ColumnCount);
            return;
        }

        Data.Cells.RemoveAt(index);
    }

    /// <summary>Inserts an empty column at <paramref name="index"/> (0..ColumnCount). Returns false at the column limit.</summary>
    public bool InsertColumn(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, ColumnCount);
        if (ColumnCount >= MaxColumns)
        {
            return false;
        }

        foreach (List<string> row in Data.Cells)
        {
            row.Insert(index, string.Empty);
        }

        return true;
    }

    public bool AddColumn() => InsertColumn(ColumnCount);

    /// <summary>Removes a column; the last remaining column is cleared instead.</summary>
    public void RemoveColumn(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ColumnCount);
        foreach (List<string> row in Data.Cells)
        {
            if (ColumnCount == 1)
            {
                row[0] = string.Empty;
            }
            else
            {
                row.RemoveAt(index);
            }
        }
    }

    /// <summary>Trims the cells and drops the empty rows and columns at the ends. A table without any text keeps its size.</summary>
    public void Tidy()
    {
        foreach (List<string> row in Data.Cells)
        {
            for (int column = 0; column < row.Count; column++)
            {
                row[column] = row[column].Trim();
            }
        }

        if (Data.Cells.TrueForAll(r => r.TrueForAll(c => c.Length == 0)))
        {
            return;
        }

        int fewest = HasHeaderRow ? 2 : 1;
        while (RowCount > fewest && Data.Cells[^1].TrueForAll(c => c.Length == 0))
        {
            RemoveRow(RowCount - 1);
        }

        while (ColumnCount > 1 && Data.Cells.TrueForAll(r => r[^1].Length == 0))
        {
            RemoveColumn(ColumnCount - 1);
        }
    }

    /// <summary>
    /// Moves from <paramref name="current"/>. Moving past the last cell (Tab) or the last row (Enter) appends a row when
    /// <paramref name="growAtEnd"/> is set; otherwise the position stays put. Moving before the first cell stays put.
    /// </summary>
    public TableCellPosition Navigate(TableCellPosition current, TableNavigation move, bool growAtEnd = true)
    {
        EnsureInRange(current.Row, current.Column);
        int lastRow = RowCount - 1;
        int lastColumn = ColumnCount - 1;
        switch (move)
        {
            case TableNavigation.Next:
                if (current.Column < lastColumn)
                {
                    return current with { Column = current.Column + 1 };
                }

                if (current.Row < lastRow || (growAtEnd && AddRow()))
                {
                    return new TableCellPosition(current.Row + 1, 0);
                }

                return current;

            case TableNavigation.Previous:
                if (current.Column > 0)
                {
                    return current with { Column = current.Column - 1 };
                }

                return current.Row > 0 ? new TableCellPosition(current.Row - 1, lastColumn) : current;

            case TableNavigation.Down:
                if (current.Row < lastRow || (growAtEnd && AddRow()))
                {
                    return current with { Row = current.Row + 1 };
                }

                return current;

            case TableNavigation.Up:
                return current.Row > 0 ? current with { Row = current.Row - 1 } : current;

            default:
                throw new ArgumentOutOfRangeException(nameof(move), move, null);
        }
    }

    /// <summary>Pastes tabular text with its top-left cell at <paramref name="start"/>, growing the table as needed (up to the limits).</summary>
    public TablePasteResult Paste(TableCellPosition start, string? text)
    {
        EnsureInRange(start.Row, start.Column);
        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse(text);
        if (rows.Count == 0)
        {
            return new TablePasteResult(0, 0, false);
        }

        int neededRows = Math.Min(MaxRows, start.Row + rows.Count);
        int neededColumns = Math.Min(MaxColumns, start.Column + rows.Max(r => r.Count));
        bool grew = false;
        while (RowCount < neededRows)
        {
            Data.Cells.Add(NewRow(ColumnCount));
            grew = true;
        }

        while (ColumnCount < neededColumns)
        {
            foreach (List<string> row in Data.Cells)
            {
                row.Add(string.Empty);
            }

            grew = true;
        }

        int pastedRows = 0;
        int pastedColumns = 0;
        for (int r = 0; r < rows.Count && start.Row + r < RowCount; r++)
        {
            int columnsInRow = 0;
            for (int c = 0; c < rows[r].Count && start.Column + c < ColumnCount; c++)
            {
                Data.Cells[start.Row + r][start.Column + c] = rows[r][c];
                columnsInRow++;
            }

            pastedRows++;
            pastedColumns = Math.Max(pastedColumns, columnsInRow);
        }

        return new TablePasteResult(pastedRows, pastedColumns, grew);
    }

    /// <summary>The header cells, or an empty list when the table has no header row.</summary>
    public IReadOnlyList<string> GetHeaders() => HasHeaderRow ? Data.Cells[0] : [];

    /// <summary>The body rows (all rows except the header row).</summary>
    public IReadOnlyList<IReadOnlyList<string>> GetBodyRows() =>
        Data.Cells.Skip(HasHeaderRow ? 1 : 0).Cast<IReadOnlyList<string>>().ToList();

    /// <summary>Delimited text of the whole grid (header row included).</summary>
    public string ToDelimited(char delimiter = ',') => DelimitedTextParser.Write(Data.Cells, delimiter);

    /// <summary>TSV, which pastes straight into Excel or Sheets.</summary>
    public override string ToPlainText() => ToDelimited('\t');

    /// <summary>A Markdown table; columns holding only numbers are right-aligned.</summary>
    public override string ToMarkdown(string title)
    {
        IReadOnlyList<IReadOnlyList<string>> body = GetBodyRows();
        return MarkdownBlocks.Heading(title) + MarkdownBlocks.Table(GetHeaders(), body, MarkdownBlocks.NumericRightAlignments(body, ColumnCount));
    }

    /// <summary>True when the column's non-empty body cells are all numbers (shown and exported right-aligned).</summary>
    public bool IsNumericColumn(int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, ColumnCount);
        return MarkdownBlocks.NumericRightAlignments(GetBodyRows(), ColumnCount)[column] == MarkdownAlignment.Right;
    }

    private static TableElementData CreateDefaultData()
    {
        TableElementData data = new() { HasHeaderRow = true };
        data.Cells.Add(Enumerable.Range(1, DefaultColumns).Select(i => $"Column {i}").ToList());
        for (int r = 1; r < DefaultRows; r++)
        {
            data.Cells.Add(NewRow(DefaultColumns));
        }

        return data;
    }

    private static List<string> NewRow(int columns) => Enumerable.Repeat(string.Empty, Math.Max(1, columns)).ToList();

    /// <summary>Repairs loaded data: at least 1×1, rectangular, no null cells, within the limits.</summary>
    private void Normalize()
    {
        Data.Cells ??= [];
        if (Data.Cells.Count > MaxRows)
        {
            Data.Cells.RemoveRange(MaxRows, Data.Cells.Count - MaxRows);
        }

        for (int r = 0; r < Data.Cells.Count; r++)
        {
            Data.Cells[r] ??= [];
        }

        int columns = Math.Clamp(Data.Cells.Count == 0 ? 1 : Data.Cells.Max(r => r.Count), 1, MaxColumns);
        if (Data.Cells.Count == 0)
        {
            Data.Cells.Add(NewRow(columns));
        }

        foreach (List<string> row in Data.Cells)
        {
            for (int c = 0; c < row.Count; c++)
            {
                row[c] ??= string.Empty;
            }

            if (row.Count > columns)
            {
                row.RemoveRange(columns, row.Count - columns);
            }

            while (row.Count < columns)
            {
                row.Add(string.Empty);
            }
        }
    }

    private void EnsureInRange(int row, int column)
    {
        if (row < 0 || row >= RowCount)
        {
            throw new ArgumentOutOfRangeException(nameof(row), row, $"Row must be between 0 and {RowCount - 1}.");
        }

        if (column < 0 || column >= ColumnCount)
        {
            throw new ArgumentOutOfRangeException(nameof(column), column, $"Column must be between 0 and {ColumnCount - 1}.");
        }
    }
}
