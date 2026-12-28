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

/// <summary>The Steps card. Both modes show the same steps and keep the same place, so switching loses nothing.</summary>
public sealed class StepsElementCore : PlacedRowsCore<StepsData, Step>
{
    private StepsElementCore(List<Step> rows, StepsMode mode, int current)
        : base(new StepsData([], mode, 0), rows, current)
    {
        Mode = mode;
    }

    public StepsElementCore(StepsMode mode = StepsMode.Process)
        : this([], mode, 0)
    {
    }

    public StepsMode Mode { get; set; }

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

    public override string Save()
    {
        IReadOnlyList<Step> kept = Filled;
        return ElementJson.Serialize(Data = new StepsData(kept, Mode, PassedCount));
    }

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + string.Join('\n', Filled.Select((s, i) =>
    {
        string number = $"{i + 1}. ";
        string mark = Mode == StepsMode.Process ? string.Empty : IsDone(s) ? "[x] " : "[ ] ";
        string text = OneLine(s.Text);
        return $"{number}{mark}{(Mode == StepsMode.Stepper && s == Current && text.Length > 0 ? $"**{text}**" : text)}" +
               (s.Note is null ? string.Empty : $"\n{new string(' ', number.Length)}{OneLine(s.Note)}");
    }));

    protected override string PlainLine(Step row, int index) =>
        $"{index + 1}. {(Mode == StepsMode.Process ? string.Empty : IsDone(row) ? "[done] " : row == Current ? "[now] " : string.Empty)}{OneLine(row.Text)}";
}
