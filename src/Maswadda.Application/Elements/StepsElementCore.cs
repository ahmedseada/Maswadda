using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

[JsonConverter(typeof(JsonStringEnumConverter<StepsMode>))]
public enum StepsMode
{
    /// <summary>Connected boxes: how something is done.</summary>
    Process,

    /// <summary>Numbered circles: where somebody is.</summary>
    Stepper
}

public sealed class Step : TextRow;

/// <param name="Current">Index of the step somebody is at; the number of steps when all are done.</param>
public sealed record StepsData(IReadOnlyList<Step> Steps, StepsMode Mode, int Current);

/// <summary>
/// The Steps card. Both modes show the same steps and keep the same place, so switching loses nothing. The place is a step, not a
/// number: adding, moving and removing others does not change it.
/// </summary>
public sealed class StepsElementCore : TextRowsCore<StepsData, Step>
{
    private Step? _current;

    private StepsElementCore(List<Step> rows, StepsMode mode, int current)
        : base(new StepsData([], mode, 0), rows)
    {
        Mode = mode;
        _current = current < rows.Count || Filled.Count == 0 ? Rows[Math.Clamp(current, 0, Rows.Count - 1)] : null;
    }

    public StepsElementCore(StepsMode mode = StepsMode.Process)
        : this([], mode, 0)
    {
    }

    public StepsMode Mode { get; set; }

    /// <summary>The step somebody is at; null when all are done.</summary>
    public Step? Current => _current;

    public bool IsFinished => _current is null;

    public static StepsElementCore Load(string? stored)
    {
        if (ReadObject(stored) is { } data)
        {
            List<(Step Row, JsonElement Entry)> read = ReadRows(data, "steps");
            StepsMode mode = Enum.TryParse(Words(Property(data, "mode")), ignoreCase: true, out StepsMode known) && Enum.IsDefined(known) ? known : StepsMode.Process;
            int current = int.TryParse(Words(Property(data, "current")), out int at) ? at : 0;
            return new StepsElementCore([.. read.Select(r => r.Row)], mode, current);
        }

        List<(Step Row, string? Mark)> lines = ReadLines(stored);
        int now = lines.FindIndex(l => l.Mark == "now");
        int next = lines.FindIndex(l => l.Mark is not ("done" or "x" or "v" or "✓"));
        return new StepsElementCore(
            [.. lines.Select(l => l.Row)],
            lines.Exists(l => l.Mark is not null) ? StepsMode.Stepper : StepsMode.Process,
            now >= 0 ? now : next >= 0 ? next : lines.Count);
    }

    public bool IsDone(Step step) => _current is null || IndexOf(step) < IndexOf(_current);

    public bool CanGoNext => _current is not null && Filled.Count > 0;

    public bool CanGoBack => Before() is not null;

    /// <summary>To the next step that says something; after the last one everything is done.</summary>
    public void GoNext()
    {
        if (CanGoNext)
        {
            _current = Rows.Skip(IndexOf(_current!) + 1).FirstOrDefault(s => !s.IsBlank);
        }
    }

    public void GoBack() => _current = Before() ?? _current;

    public void GoTo(Step step)
    {
        if (IndexOf(step) >= 0)
        {
            _current = step;
        }
    }

    public void Restart() => _current = Filled.Count > 0 ? Filled[0] : Rows[0];

    public override string Save()
    {
        IReadOnlyList<Step> kept = Filled;
        return ElementJson.Serialize(Data = new StepsData(kept, Mode, kept.Count(IsDone)));
    }

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + string.Join('\n', Filled.Select((s, i) =>
    {
        string number = $"{i + 1}. ";
        string mark = Mode == StepsMode.Process ? string.Empty : IsDone(s) ? "[x] " : "[ ] ";
        string text = OneLine(s.Text);
        return $"{number}{mark}{(Mode == StepsMode.Stepper && s == _current && text.Length > 0 ? $"**{text}**" : text)}" +
               (s.Note is null ? string.Empty : $"\n{new string(' ', number.Length)}{OneLine(s.Note)}");
    }));

    protected override string PlainLine(Step row, int index) =>
        $"{index + 1}. {(Mode == StepsMode.Process ? string.Empty : IsDone(row) ? "[done] " : row == _current ? "[now] " : string.Empty)}{OneLine(row.Text)}";

    /// <summary>A step after the last one of a finished card is the one to do now.</summary>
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

    private Step? Before() => Rows.Take(_current is null ? Rows.Count : IndexOf(_current)).LastOrDefault(s => !s.IsBlank);

    private int IndexOf(Step step)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], step))
            {
                return i;
            }
        }

        return -1;
    }
}
