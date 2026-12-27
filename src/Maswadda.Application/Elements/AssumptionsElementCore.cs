using System.Text.Json;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

[JsonConverter(typeof(JsonStringEnumConverter<AssumptionState>))]
public enum AssumptionState
{
    /// <summary>Taken as true, not proven yet.</summary>
    Open,
    True,
    Wrong
}

/// <summary>Something taken as true. Its note says what happens if it is wrong.</summary>
public sealed class Assumption : TextRow
{
    public AssumptionState State { get; set; }
}

public sealed record AssumptionsData(IReadOnlyList<Assumption> Items);

/// <summary>The Assumptions card: sentences, each open, true or wrong.</summary>
public sealed class AssumptionsElementCore : TextRowsCore<AssumptionsData, Assumption>
{
    private AssumptionsElementCore(List<Assumption> rows)
        : base(new AssumptionsData([]), rows)
    {
    }

    public AssumptionsElementCore()
        : this([])
    {
    }

    public static AssumptionsElementCore Load(string? stored)
    {
        if (ReadObject(stored) is not { } data)
        {
            return new AssumptionsElementCore([.. ReadLines(stored).Select(l =>
            {
                l.Row.State = StateOf(l.Mark);
                return l.Row;
            })]);
        }

        return new AssumptionsElementCore([.. ReadRows(data, "items").Select(r =>
        {
            r.Row.State = StateOf(Words(Property(r.Entry, "state")));
            return r.Row;
        })]);
    }

    /// <summary>The next state of a click: open, true, wrong, open.</summary>
    public static AssumptionState Next(AssumptionState state) => (AssumptionState)(((int)state + 1) % 3);

    public int Count(AssumptionState state) => Rows.Count(r => !r.IsBlank && r.State == state);

    /// <summary>"3 open · 2 true · 1 wrong", without the ones there are none of; empty for an empty card.</summary>
    public string Summary => string.Join(" · ", Enum.GetValues<AssumptionState>().Where(s => Count(s) > 0).Select(s => $"{Count(s)} {NameOf(s)}"));

    public override string Save() => ElementJson.Serialize(Data = new AssumptionsData(Filled));

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + string.Join('\n', Filled.Select(r =>
        $"- **{r.State}:** {OneLine(r.Text)}" + (r.Note is null ? string.Empty : $"\n  - If wrong: {OneLine(r.Note)}")));

    protected override string PlainLine(Assumption row, int index) => $"[{NameOf(row.State)}] {OneLine(row.Text)}";

    protected override string PlainNote(string note) => $"   if wrong: {OneLine(note)}";

    protected override void TakeState(Assumption row, Assumption from) => row.State = from.State == AssumptionState.Open ? row.State : from.State;

    protected override void TakeMark(Assumption row, string? mark) => row.State = StateOf(mark);

    private static string NameOf(AssumptionState state) => state.ToString().ToLowerInvariant();

    private static AssumptionState StateOf(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "true" or "x" or "v" or "✓" or "1" or "done" => AssumptionState.True,
        "wrong" or "false" or "!" or "-" or "2" => AssumptionState.Wrong,
        _ => AssumptionState.Open
    };
}
