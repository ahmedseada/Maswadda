using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Maswadda.Application.Services;
using Maswadda.Application.Voice;

namespace Maswadda.Application.Elements;

/// <summary>How the phases are shown. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PhasesView>))]
public enum PhasesView
{
    /// <summary>A row on a wide card, a list on a narrow one.</summary>
    Auto,
    Row,
    List
}

public sealed class PhaseTask : TextRow
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Done { get; set; }
}

/// <summary>A stretch of work: a name, its tasks and, when wanted, its first and last day.</summary>
public sealed class Phase : TextRow
{
    /// <summary>Stays with the phase when it is renamed or moved, so that a change of the place is known from other changes.</summary>
    public string Id { get; set; } = ElementIds.New();

    [JsonIgnore]
    public PhaseTasks Tasks { get; init; } = new();

    [JsonPropertyName("tasks")]
    public IReadOnlyList<PhaseTask> SavedTasks => Tasks.Filled;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Start { get; private set; }

    /// <summary>The last day of the phase.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? End { get; private set; }

    [JsonIgnore]
    public override bool IsBlank => base.IsBlank && Start is null && End is null && !Tasks.HasTasks;

    /// <summary>A phase never ends before it starts: the day that was not just chosen moves along.</summary>
    public void SetStart(DateOnly? day)
    {
        Start = day;
        End = End < day ? day : End;
    }

    public void SetEnd(DateOnly? day)
    {
        End = day;
        Start = Start > day ? day : Start;
    }
}

public sealed record PhaseTasksData(IReadOnlyList<PhaseTask> Items);

/// <summary>The tasks of one phase. They are saved with it.</summary>
public sealed class PhaseTasks : TextRowsCore<PhaseTasksData, PhaseTask>
{
    public const int Max = 500;

    public PhaseTasks()
        : this([])
    {
    }

    internal PhaseTasks(IEnumerable<PhaseTask> rows)
        : base(new PhaseTasksData([]), [.. rows.Take(Max)])
    {
    }

    public bool HasTasks => Rows.Any(t => !t.IsBlank);

    public int Count => Rows.Count(t => !t.IsBlank);

    public int DoneCount => Rows.Count(t => t.Done && !t.IsBlank);

    public bool AllDone => HasTasks && DoneCount == Count;

    /// <summary>Puts a task at the end; false when no more fit.</summary>
    public bool Add(string text, bool done)
    {
        PhaseTask task = AddLast();
        if (!task.IsBlank)
        {
            return false;
        }

        task.Text = text;
        task.Done = done;
        return true;
    }

    protected override int MaxRows => Max;

    protected override string PlainLine(PhaseTask row, int index) => Line(row);

    /// <summary>Every pasted line is a task, also an indented one.</summary>
    protected override List<(PhaseTask Row, string? Mark)> ReadPasted(string? text) =>
        [.. CardStructure.Lines(text).Select(l => (Read(l), (string?)null)).Where(t => !t.Item1.IsBlank)];

    protected override void TakeState(PhaseTask row, PhaseTask from) => row.Done |= from.Done;

    internal static string Line(PhaseTask task) => $"[{(task.Done ? 'x' : ' ')}] {OneLine(task.Text)}";

    internal static PhaseTask Read(string line)
    {
        TaskRow? read = CardStructure.TaskRows(line).FirstOrDefault();
        return new PhaseTask { Text = read?.Text ?? string.Empty, Done = read?.IsDone == true };
    }
}

/// <param name="Current">Index of the phase the project is in; the number of phases when all are done.</param>
public sealed record PhasesData(IReadOnlyList<Phase> Phases, int Current, PhasesView View);

/// <summary>A phase as somebody else wrote it (✦). A task starts with "[x] " when it is done.</summary>
public sealed record PhaseFill(string Name, IReadOnlyList<string> Tasks, DateOnly? Start, DateOnly? End);

/// <summary>Which phases a change started and finished, by their names.</summary>
public sealed record PhaseMoves(IReadOnlyList<string> Started, IReadOnlyList<string> Finished)
{
    public static readonly PhaseMoves None = new([], []);
}

/// <summary>
/// The Phases card: the stages of a project one after the other, each with its tasks. A phase is finished when the user goes on from
/// it, never by itself. Counts, bars and "late" are worked out and not stored.
/// </summary>
public sealed partial class PhasesElementCore : PlacedRowsCore<PhasesData, Phase>
{
    public const int Max = 100;

    private const string DayForm = "yyyy-MM-dd";

    private PhasesElementCore(List<Phase> rows, int current, PhasesView view)
        : base(new PhasesData([], 0, view), rows, current)
    {
        View = view;
    }

    public PhasesElementCore(PhasesView view = PhasesView.Auto)
        : this([], 0, view)
    {
    }

    public PhasesView View { get; set; }

    public static PhasesElementCore Load(string? stored)
    {
        if (ReadObject(stored) is { } data)
        {
            List<Phase> phases = [];
            foreach (JsonElement entry in Entries(data, "phases").Take(Max))
            {
                Phase phase = ReadPhase(entry);
                if (!phase.IsBlank)
                {
                    phases.Add(phase);
                }
            }

            GiveIds(phases);
            PhasesView view = Enum.TryParse(Words(Property(data, "view")), ignoreCase: true, out PhasesView known) && Enum.IsDefined(known) ? known : PhasesView.Auto;
            return new PhasesElementCore(phases, int.TryParse(Words(Property(data, "current")), out int at) ? at : 0, view);
        }

        List<(Phase Row, string? Mark)> lines = [.. ReadPhases(stored).Take(Max)];
        GiveIds([.. lines.Select(l => l.Row)]);
        int now = lines.FindIndex(l => l.Mark == "now");
        int next = lines.FindIndex(l => l.Mark is not ("done" or "x"));
        return new PhasesElementCore([.. lines.Select(l => l.Row)], now >= 0 ? now : next >= 0 ? next : lines.Count, PhasesView.Auto);
    }

    /// <summary>The tasks of the phase the project is in are all done, so the card offers to go on.</summary>
    public bool IsReadyToGoOn => Current is { } now && now.Tasks.AllDone;

    /// <summary>From 0 to 1. A phase without tasks counts when it is finished.</summary>
    public double Progress(Phase phase)
    {
        ArgumentNullException.ThrowIfNull(phase);
        int count = phase.Tasks.Count;
        return count == 0 ? (IsDone(phase) ? 1 : 0) : (double)phase.Tasks.DoneCount / count;
    }

    /// <summary>From 0 to 1; every phase counts the same.</summary>
    public double Overall => Filled is { Count: > 0 } all ? all.Average(Progress) : 0;

    /// <summary>Its last day is over, and neither the phase nor all of its tasks are done.</summary>
    public bool IsLate(Phase phase, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(phase);
        return phase.End < today && !IsDone(phase) && !phase.Tasks.AllDone;
    }

    public override string Save()
    {
        IReadOnlyList<Phase> kept = Filled;
        return ElementJson.Serialize(Data = new PhasesData(kept, PassedCount, View));
    }

    public override string ToPlainText() => string.Join('\n', Filled.Select((p, i) =>
        PlainLine(p, i) + string.Concat(p.SavedTasks.Select(t => $"\n   {PhaseTasks.Line(t)}"))));

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + string.Join('\n', Filled.Select((p, i) =>
    {
        string number = $"{i + 1}. ";
        string name = OneLine(p.Text);
        var text = new StringBuilder(number).Append(IsDone(p) ? "[x] " : "[ ] ").Append(p == Current && name.Length > 0 ? $"**{name}**" : name).Append(DaysOf(p));
        foreach (PhaseTask task in p.SavedTasks)
        {
            text.Append('\n').Append(' ', number.Length).Append("- ").Append(PhaseTasks.Line(task));
        }

        return text.ToString();
    }));

    // ------------------------------------------------------------------ other readers of the stored text

    /// <summary>
    /// What a change of the stored text started and finished. Only a move of the place counts: not a phase that was added, removed,
    /// renamed or put elsewhere, and going back starts nothing.
    /// </summary>
    public static PhaseMoves Moves(string? before, string? after)
    {
        if (before == after)
        {
            return PhaseMoves.None;
        }

        PhasesElementCore was = Load(before), now = Load(after);
        if (was.Current is not { IsBlank: false } from || now.Current?.Id == from.Id || now.Filled.All(p => p.Id != from.Id))
        {
            return PhaseMoves.None;
        }

        HashSet<string> open = [.. was.Filled.Where(p => !was.IsDone(p)).Select(p => p.Id)];
        return new PhaseMoves(
            now.Current is { } next && open.Contains(next.Id) ? [next.Text] : [],
            [.. now.Filled.Where(p => now.IsDone(p) && open.Contains(p.Id)).Select(p => p.Text)]);
    }

    /// <summary>The tasks of all phases as the app's task panel counts them.</summary>
    public static IReadOnlyList<TaskListRow> TasksIn(string? stored) =>
        [.. Load(stored).Filled.SelectMany(p => p.SavedTasks).Select((t, i) => new TaskListRow(i, t.Text, t.Done))];

    /// <summary>The stored text with one task of <see cref="TasksIn"/> ticked or not; null when there is no such task.</summary>
    public static string? WithTaskDone(string? stored, int index, bool done)
    {
        PhasesElementCore core = Load(stored);
        if (index < 0 || core.Filled.SelectMany(p => p.SavedTasks).ElementAtOrDefault(index) is not { } task)
        {
            return null;
        }

        task.Done = done;
        return core.Save();
    }

    // ------------------------------------------------------------------ rows

    /// <summary>Puts a task at the end of another phase.</summary>
    public static bool MoveTask(Phase from, PhaseTask task, Phase to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from == to || task.IsBlank || !from.Tasks.Rows.Contains(task) || !to.Tasks.Add(task.Text, task.Done))
        {
            return false;
        }

        from.Tasks.Remove(task);
        return true;
    }

    /// <summary>
    /// Takes these phases in place of the ones there. One of the same name stays the same phase, and the project stays in its phase
    /// while that is there. False when none of them says anything.
    /// </summary>
    public bool Fill(IReadOnlyList<PhaseFill> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        List<Phase> before = [.. Filled];
        List<Phase> taken = [];
        foreach (PhaseFill fill in phases.Take(Max))
        {
            Phase? same = before.Find(p => string.Equals(p.Text.Trim(), fill.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            before.Remove(same!);
            var phase = new Phase { Text = fill.Name.Trim(), Id = same?.Id ?? ElementIds.New(), Tasks = new PhaseTasks(fill.Tasks.Select(PhaseTasks.Read).Where(t => !t.IsBlank)) };
            phase.SetStart(fill.Start);
            phase.SetEnd(fill.End);
            if (!phase.IsBlank)
            {
                taken.Add(phase);
            }
        }

        if (taken.Count == 0)
        {
            return false;
        }

        List<Phase> old = [.. Rows];
        int now = taken.FindIndex(p => p.Id == Current?.Id);
        int passed = taken.FindLastIndex(p => old.Exists(o => o.Id == p.Id && IsDone(o))) + 1;
        Replace(taken, now >= 0 ? now : passed);
        return true;
    }

    protected override int MaxRows => Max;

    protected override string PlainLine(Phase row, int index) => $"{index + 1}. {(IsDone(row) ? "[done] " : row == Current ? "[now] " : string.Empty)}{OneLine(row.Text)}{DaysOf(row)}";

    protected override List<(Phase Row, string? Mark)> ReadPasted(string? text)
    {
        List<(Phase Row, string? Mark)> phases = ReadPhases(text);
        phases.ForEach(p => p.Row.Id = ElementIds.New());
        return phases;
    }

    protected override bool IsMany(IReadOnlyList<Phase> pasted) => pasted.Count > 1 || pasted[0].Tasks.HasTasks;

    protected override void TakeMore(Phase row, Phase from)
    {
        foreach (PhaseTask task in from.SavedTasks)
        {
            row.Tasks.Add(task.Text, task.Done);
        }

        if (row.Start is null && row.End is null)
        {
            row.SetStart(from.Start);
            row.SetEnd(from.End);
        }
    }

    // ------------------------------------------------------------------ reading

    private static Phase ReadPhase(JsonElement entry)
    {
        var phase = new Phase
        {
            Text = Words(entry) ?? Words(Property(entry, "text")) ?? string.Empty,
            Id = Words(Property(entry, "id"))?.Trim() ?? string.Empty,
            Tasks = new PhaseTasks(Entries(entry, "tasks")
                .Select(t => new PhaseTask { Text = Words(t) ?? Words(Property(t, "text")) ?? string.Empty, Done = Property(t, "done") is { ValueKind: JsonValueKind.True } })
                .Where(t => !t.IsBlank))
        };
        phase.SetStart(ReadDay(Words(Property(entry, "start"))));
        phase.SetEnd(ReadDay(Words(Property(entry, "end"))));
        return phase;
    }

    private static IEnumerable<JsonElement> Entries(JsonElement data, string name) =>
        Property(data, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    /// <summary>A day has no time zone: of a moment only its written day counts.</summary>
    private static DateOnly? ReadDay(string? text) =>
        text is { Length: >= 10 } && DateOnly.TryParseExact(text.AsSpan(0, 10), DayForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;

    /// <summary>
    /// Gives a phase without an id of its own one by its place, so that the same text always has the same ids.
    /// </summary>
    private static void GiveIds(IReadOnlyList<Phase> phases)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < phases.Count; i++)
        {
            string id = phases[i].Id;
            if (id.Length is 0 or > 40 || !seen.Add(id))
            {
                id = $"p{i}";
                while (!seen.Add(id))
                {
                    id += "x";
                }
            }

            phases[i].Id = id;
        }
    }

    /// <summary>A line is a phase, with what stood in brackets before it and its days behind it; an indented line under it is a task.</summary>
    private static List<(Phase Row, string? Mark)> ReadPhases(string? text)
    {
        List<(Phase Row, string? Mark)> phases = [];
        foreach (string line in CardStructure.Lines(text))
        {
            if (phases.Count > 0 && (line.StartsWith("  ", StringComparison.Ordinal) || line[0] == '\t'))
            {
                PhaseTask task = PhaseTasks.Read(line);
                if (!task.IsBlank)
                {
                    phases[^1].Row.Tasks.Add(task.Text, task.Done);
                }

                continue;
            }

            string words = CardStructure.StripListMarker(line.Trim());
            Match mark = Mark().Match(words);
            words = words[mark.Length..];
            Match days = Days().Match(words);
            (DateOnly? start, DateOnly? end) = (ReadDay(days.Groups["start"].Value), ReadDay(days.Groups["end"].Value));
            var phase = new Phase { Text = (start is null && end is null ? words : words[..days.Index]).Trim(), Id = string.Empty };
            phase.SetStart(start);
            phase.SetEnd(end);
            if (!phase.IsBlank)
            {
                phases.Add((phase, mark.Success ? mark.Groups[1].Value.Trim().ToLowerInvariant() : null));
            }
        }

        return phases;
    }

    /// <summary>The days as <see cref="ReadPhases"/> reads them; empty without any.</summary>
    private static string DaysOf(Phase phase) => (phase.Start, phase.End) switch
    {
        ({ } start, { } end) => $" ({Day(start)} to {Day(end)})",
        ({ } start, null) => $" (from {Day(start)})",
        (null, { } end) => $" (until {Day(end)})",
        _ => string.Empty
    };

    private static string Day(DateOnly day) => day.ToString(DayForm, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\[(\s*|x|done|now)\](\s+|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Mark();

    [GeneratedRegex(@"\s*\((?:(?:from\s+)?(?<start>\d{4}-\d\d-\d\d))?(?:\s*(?:to|until)\s+(?<end>\d{4}-\d\d-\d\d))?\)$", RegexOptions.IgnoreCase)]
    private static partial Regex Days();
}
