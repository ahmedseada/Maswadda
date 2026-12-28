namespace Maswadda.Application.Elements;

/// <summary>
/// Rows one after the other with the one somebody is at (Steps, Phases). The place is a row, not a number: adding, moving and
/// removing others does not change it. Only the user moves it.
/// </summary>
public abstract class PlacedRowsCore<TData, TRow> : TextRowsCore<TData, TRow>
    where TData : class
    where TRow : TextRow, new()
{
    private TRow? _current;

    /// <param name="current">Index of the row somebody is at; the number of rows when all are done.</param>
    protected PlacedRowsCore(TData data, List<TRow> rows, int current)
        : base(data, rows)
    {
        _current = current < rows.Count || Filled.Count == 0 ? Rows[Math.Clamp(current, 0, Rows.Count - 1)] : null;
    }

    /// <summary>The row somebody is at; null when all are done.</summary>
    public TRow? Current => _current;

    public bool IsFinished => _current is null;

    /// <summary>The place is behind the row.</summary>
    public bool IsDone(TRow row) => _current is null || IndexOf(row) < IndexOf(_current);

    public bool CanGoNext => _current is not null && Filled.Count > 0;

    public bool CanGoBack => Before() is not null;

    /// <summary>How the place is stored: the number of rows behind it.</summary>
    protected int PassedCount => _current is null ? Filled.Count : Rows.Take(IndexOf(_current)).Count(r => !r.IsBlank);

    /// <summary>To the next row that says something; after the last one everything is done.</summary>
    public void GoNext()
    {
        if (CanGoNext)
        {
            _current = Rows.Skip(IndexOf(_current!) + 1).FirstOrDefault(r => !r.IsBlank);
        }
    }

    public void GoBack() => _current = Before() ?? _current;

    public void GoTo(TRow row)
    {
        if (IndexOf(row) >= 0)
        {
            _current = row;
        }
    }

    public void Restart() => _current = Filled.Count > 0 ? Filled[0] : Rows[0];

    /// <param name="current">As in the constructor.</param>
    protected void Replace(IReadOnlyList<TRow> rows, int current)
    {
        ReplaceRows(rows);
        _current = current < rows.Count || Filled.Count == 0 ? Rows[Math.Clamp(current, 0, Rows.Count - 1)] : null;
    }

    /// <summary>A row after the last one of a finished card is the one to do now.</summary>
    protected override void OnInserted(int index)
    {
        if (_current is null && index == Rows.Count - 1)
        {
            _current = Rows[index];
        }
    }

    protected override void OnRemoving(int index)
    {
        if (_current == Rows[index])
        {
            _current = index + 1 < Rows.Count ? Rows[index + 1] : index > 0 ? Rows[index - 1] : null;
        }
    }

    protected override void OnChanged()
    {
        if (_current is null && Filled.Count == 0)
        {
            _current = Rows[0];
        }
    }

    private TRow? Before() => Rows.Take(_current is null ? Rows.Count : IndexOf(_current)).LastOrDefault(r => !r.IsBlank);

    private int IndexOf(TRow row)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], row))
            {
                return i;
            }
        }

        return -1;
    }
}
