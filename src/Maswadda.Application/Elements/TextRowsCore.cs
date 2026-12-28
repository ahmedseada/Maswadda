using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Maswadda.Application.Voice;

namespace Maswadda.Application.Elements;

/// <summary>A sentence with an optional second line under it.</summary>
public class TextRow
{
    public string Text { get; set => field = value ?? string.Empty; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set => field = string.IsNullOrWhiteSpace(value) ? null : value; }

    /// <summary>Only there to type in: it is not saved.</summary>
    [JsonIgnore]
    public virtual bool IsBlank => string.IsNullOrWhiteSpace(Text) && Note is null;
}

/// <summary>
/// The editing that cards of plain rows share (Assumptions, Steps, Phases and the tasks of a phase): add and split, remove, move, paste of many lines. There is
/// always one row to type in. Reading is tolerant: what cannot be read as saved data is taken as lines of text.
/// </summary>
public abstract partial class TextRowsCore<TData, TRow> : ElementCoreBase<TData>
    where TData : class
    where TRow : TextRow, new()
{
    private readonly List<TRow> _rows;

    protected TextRowsCore(TData data, List<TRow> rows)
        : base(data)
    {
        _rows = rows;
        KeepOne();
    }

    public IReadOnlyList<TRow> Rows => _rows;

    /// <summary>More rows than this are not added.</summary>
    protected virtual int MaxRows => int.MaxValue;

    public bool IsFull => _rows.Count >= MaxRows;

    /// <summary>The rows that are saved, copied and read by others.</summary>
    public IReadOnlyList<TRow> Filled => [.. _rows.Where(r => !r.IsBlank)];

    /// <summary>
    /// Enter: what stands after <paramref name="caret"/> goes to a new row under <paramref name="row"/>. At the start of a text an
    /// empty row comes above instead, so the text keeps its state and note. Returns the row to type in.
    /// </summary>
    public TRow Split(TRow row, int caret)
    {
        int index = _rows.IndexOf(row);
        if (index < 0)
        {
            return AddLast();
        }

        if (row.IsBlank || IsFull)
        {
            return row; // there is an empty row to type in already
        }

        caret = Math.Clamp(caret, 0, row.Text.Length);
        var added = new TRow();
        if (caret == 0)
        {
            Insert(index, added);
            return row;
        }

        added.Text = row.Text[caret..].TrimStart();
        row.Text = row.Text[..caret];
        Insert(index + 1, added);
        return added;
    }

    /// <summary>A row at the end to type in; an empty one that is there already is used.</summary>
    public TRow AddLast()
    {
        if (!_rows[^1].IsBlank && !IsFull)
        {
            Insert(_rows.Count, new TRow());
        }

        return _rows[^1];
    }

    /// <summary>Removes the row and returns its neighbour, the one above first. The last row that goes leaves an empty one.</summary>
    public TRow? Remove(TRow row)
    {
        int index = _rows.IndexOf(row);
        if (index < 0)
        {
            return null;
        }

        OnRemoving(index);
        _rows.RemoveAt(index);
        KeepOne();
        OnChanged();
        return _rows[Math.Max(0, index - 1)];
    }

    public bool Move(TRow row, int newIndex)
    {
        int from = _rows.IndexOf(row);
        return from >= 0 && Math.Clamp(newIndex, 0, _rows.Count - 1) != from && ListReorder.Move(_rows, r => ReferenceEquals(r, row), newIndex);
    }

    /// <summary>
    /// Several pasted lines: the first goes into the text at the caret, each other line is a row of its own. Null when it is only one
    /// line, which any text box takes by itself. Returns the last row and where the cursor goes in it.
    /// </summary>
    public (TRow Row, int Caret)? Paste(TRow row, int start, int length, string? text)
    {
        int index = _rows.IndexOf(row);
        List<TRow> added = [];
        foreach ((TRow read, string? mark) in ReadPasted(text))
        {
            TakeMark(read, mark);
            added.Add(read);
        }

        if (index < 0 || added.Count == 0 || !IsMany(added))
        {
            return null;
        }

        added = [.. added.Take(Math.Max(1, MaxRows - _rows.Count + 1))];

        start = Math.Clamp(start, 0, row.Text.Length);
        string before = row.Text[..start];
        string after = row.Text[(start + Math.Clamp(length, 0, row.Text.Length - start))..];
        TRow first = added[0];
        row.Text = before + first.Text;
        if (before.Length == 0)
        {
            row.Note ??= first.Note;
            TakeState(row, first);
        }

        TakeMore(row, first);
        if (added.Count == 1)
        {
            row.Text += after;
            OnChanged();
            return (row, start + first.Text.Length);
        }

        TRow last = added[^1];
        int caret = last.Text.Length;
        last.Text += after;
        for (int i = 1; i < added.Count; i++)
        {
            Insert(index + i, added[i]);
        }

        return (last, caret);
    }

    public override string ToPlainText() => string.Join('\n', Filled.Select((r, i) => PlainLine(r, i) + (r.Note is null ? string.Empty : $"\n{PlainNote(r.Note)}")));

    protected abstract string PlainLine(TRow row, int index);

    /// <summary>The second line under a row, indented so that it is read back as one.</summary>
    protected virtual string PlainNote(string note) => $"   {OneLine(note)}";

    /// <summary>The row's text on one line, as every text form of the card needs it.</summary>
    protected static string OneLine(string text) => Spaces().Replace(text, " ").Trim();

    protected virtual void TakeState(TRow row, TRow from)
    {
    }

    /// <summary>What a pasted row brings beside its text and note.</summary>
    protected virtual void TakeMore(TRow row, TRow from)
    {
    }

    protected virtual List<(TRow Row, string? Mark)> ReadPasted(string? text) => ReadLines(text);

    /// <summary>False for a paste that any text box takes by itself.</summary>
    protected virtual bool IsMany(IReadOnlyList<TRow> pasted) => pasted.Count > 1;

    /// <summary>What a pasted line had in brackets before its text.</summary>
    protected virtual void TakeMark(TRow row, string? mark)
    {
    }

    protected virtual void OnInserted(int index)
    {
    }

    protected virtual void OnRemoving(int index)
    {
    }

    protected virtual void OnChanged()
    {
    }

    private void Insert(int index, TRow row)
    {
        _rows.Insert(index, row);
        OnInserted(index);
        OnChanged();
    }

    protected void ReplaceRows(IReadOnlyList<TRow> rows)
    {
        _rows.Clear();
        _rows.AddRange(rows);
        KeepOne();
    }

    private void KeepOne()
    {
        if (_rows.Count == 0)
        {
            _rows.Add(new TRow());
        }
    }

    // ------------------------------------------------------------------ reading

    /// <summary>
    /// Lines of text as rows, without bullets and numbers; <c>Mark</c> is what stood in brackets before the text ("[x]", "[wrong]").
    /// An indented line without a bullet is the note of the row above it.
    /// </summary>
    protected static List<(TRow Row, string? Mark)> ReadLines(string? text)
    {
        List<(TRow Row, string? Mark)> rows = [];
        foreach (string line in CardStructure.Lines(text))
        {
            string words = CardStructure.StripListMarker(line);
            if (rows.Count > 0 && (line.StartsWith("  ", StringComparison.Ordinal) || line[0] == '\t') && words == line.Trim() && !Mark().IsMatch(words))
            {
                TRow above = rows[^1].Row;
                string note = IfWrong().Replace(words, string.Empty);
                above.Note = above.Note is null ? note : $"{above.Note} {note}";
                continue;
            }

            Match mark = Mark().Match(words);
            rows.Add((new TRow { Text = words[mark.Length..].Trim() }, mark.Success ? mark.Groups[1].Value.Trim().ToLowerInvariant() : null));
        }

        return [.. rows.Where(r => !r.Row.IsBlank)];
    }

    /// <summary>
    /// The saved object, or null when the text is something else. It is walked by hand, so one damaged entry does not cost the others.
    /// </summary>
    protected static JsonElement? ReadObject(string? stored)
    {
        if (stored is null || !stored.AsSpan().TrimStart().StartsWith("{"))
        {
            return null;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(stored);
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null; // cut off or damaged: shown as text, so nothing is lost
        }
    }

    /// <summary>The entries of a list in the saved object with the row each one holds; what is no row is left out.</summary>
    protected static List<(TRow Row, JsonElement Entry)> ReadRows(JsonElement data, string name)
    {
        List<(TRow, JsonElement)> rows = [];
        if (Property(data, name) is not { ValueKind: JsonValueKind.Array } list)
        {
            return rows;
        }

        foreach (JsonElement entry in list.EnumerateArray())
        {
            var row = new TRow { Text = Words(entry) ?? Words(Property(entry, "text")) ?? string.Empty, Note = Words(Property(entry, "note")) };
            if (!row.IsBlank)
            {
                rows.Add((row, entry));
            }
        }

        return rows;
    }

    protected static JsonElement? Property(JsonElement data, string name)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (JsonProperty property in data.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    protected static string? Words(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.String => value.Value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.Value.GetRawText(),
        _ => null
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^\[(\s*|x|v|✓|!|-|open|true|wrong|false|done|now)\](\s+|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Mark();

    [GeneratedRegex(@"^if wrong:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex IfWrong();
}
