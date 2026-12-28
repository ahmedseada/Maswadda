using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.FillCard;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Application.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Phases;

/// <summary>The rules of the Phases card: the place, progress, days, bad data, its text for others, tasks for the task panel, and ✦.</summary>
public sealed class PhasesCoreTests
{
    private const string Sample = "[done] Plan (2026-12-01 to 2026-12-10)\n   [x] Ask\n   [x] Write\nBuild (until 2026-12-20)\n   [x] Draw\n   [ ] Code\n   [ ] Try\nLaunch";

    private static readonly DateOnly Late = new(2026, 12, 21);

    [Fact]
    public void Text_IsReadAndWritten_TheSame()
    {
        PhasesElementCore core = PhasesElementCore.Load(Sample);
        Assert.Equal(["Plan", "Build", "Launch"], core.Rows.Select(p => p.Text));
        Assert.Equal("Build", core.Current!.Text);
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10)), (core.Rows[0].Start, core.Rows[0].End));
        string plain = core.ToPlainText();
        Assert.Equal(plain, PhasesElementCore.Load(plain).ToPlainText());
        Assert.Equal(plain, PhasesElementCore.Load(core.Save()).ToPlainText());
        Assert.Equal("1. [done] Plan (2026-12-01 to 2026-12-10)\n   [x] Ask\n   [x] Write\n2. [now] Build (until 2026-12-20)\n   [x] Draw\n   [ ] Code\n   [ ] Try\n3. Launch", plain);
        Assert.Equal("Plan (2027-13-45)", PhasesElementCore.Load("Plan (2027-13-45)").Rows[0].Text); // no such day: the words stay
        Assert.DoesNotContain("3 of", core.Save(), StringComparison.Ordinal);
    }

    [Fact]
    public void Progress_CountsEveryPhaseTheSame_AndIsOnlyFullWhenAllIsDone()
    {
        PhasesElementCore core = PhasesElementCore.Load(Sample);
        Assert.Equal([1, 1d / 3, 0], core.Rows.Select(core.Progress));
        Assert.Equal((1 + (1d / 3)) / 3, core.Overall, 9);
        Assert.False(core.IsReadyToGoOn);
        foreach (PhaseTask task in core.Current!.Tasks.Rows)
        {
            task.Done = true;
        }

        Assert.True(core.IsReadyToGoOn);
        Assert.Equal("Build", core.Current.Text); // it never moves by itself
        core.GoNext();
        Assert.Equal("Launch", core.Current.Text);
        Assert.False(core.IsReadyToGoOn);
        core.GoNext();
        Assert.Equal((true, 1d), (core.IsFinished, core.Overall));
        Assert.Equal(0, new PhasesElementCore().Overall);
        core.AddLast().Text = "After";
        Assert.Equal("After", core.Current!.Text);
    }

    [Fact]
    public void Late_IsAfterTheLastDay_WhileThereIsWork()
    {
        PhasesElementCore core = PhasesElementCore.Load(Sample);
        (Phase plan, Phase build, Phase launch) = (core.Rows[0], core.Rows[1], core.Rows[2]);
        Assert.False(core.IsLate(build, build.End!.Value)); // the last day itself still counts
        Assert.True(core.IsLate(build, Late));
        Assert.False(core.IsLate(plan, Late) || core.IsLate(launch, Late));
        build.Tasks.Rows[1].Done = build.Tasks.Rows[2].Done = true;
        Assert.False(core.IsLate(build, Late));

        launch.SetEnd(new DateOnly(2026, 5, 1));
        launch.SetStart(new DateOnly(2026, 6, 1));
        Assert.Equal(launch.Start, launch.End);
        launch.SetEnd(new DateOnly(2026, 1, 1));
        Assert.Equal(new DateOnly(2026, 1, 1), launch.Start);
    }

    [Fact]
    public void ThePlace_IsAPhase_NotANumber()
    {
        PhasesElementCore core = PhasesElementCore.Load(Sample);
        core.Move(core.Current!, 0);
        Assert.Equal("Build", core.Current!.Text);
        core.Split(core.Rows[0], 0); // an empty line above it
        Assert.Equal((4, "Build"), (core.Rows.Count, core.Current!.Text));
        core.Remove(core.Current);
        Assert.Equal("Plan", core.Current!.Text);
        while (core.Filled.Count > 0)
        {
            core.Remove(core.Rows[0]);
        }

        Assert.Equal("""{"phases":[],"current":0,"view":"Auto"}""", core.Save());
    }

    [Theory]
    [InlineData("""{"phases":7,"current":"x","view":"Sideways"}""", "")]
    [InlineData("""{"phases":[null,{"text":" "},"Plan",{"text":"Build","tasks":[null,"Draw",{"text":"Code","done":"yes"}],"start":"soon","end":17}],"current":-3}""", "1. [now] Plan\n2. Build\n   [ ] Draw\n   [ ] Code")]
    [InlineData("""{"phases":[{"id":"a","text":"A"},{"id":"a","text":"B"},{"text":"C"}],"current":99}""", "1. [done] A\n2. [done] B\n3. [done] C")]
    [InlineData("""{"phases":[{"text":"A","start":"2026-12-31T23:30:00+05:00","end":"2026-12-01"}]}""", "1. [now] A (2026-12-01 to 2026-12-01)")]
    [InlineData("""{"phases":[""", "1. [now] {\"phases\":[")]
    [InlineData(null, "")]
    public void BadData_IsReadAsFarAsItGoes(string? stored, string plain)
    {
        PhasesElementCore core = PhasesElementCore.Load(stored);
        Assert.Equal(plain, core.ToPlainText());
        Assert.Equal(core.Rows.Count, core.Rows.Select(p => p.Id).Distinct().Count());
        Assert.Equal(core.Rows.Select(p => p.Id).Take(core.Filled.Count), PhasesElementCore.Load(stored).Filled.Select(p => p.Id)); // the same text, the same ids
    }

    [Fact]
    public void TooMuch_IsCutOff()
    {
        PhasesElementCore core = PhasesElementCore.Load(string.Join('\n', Enumerable.Range(1, 150).Select(i => $"Phase {i}")));
        Assert.Equal(PhasesElementCore.Max, core.Rows.Count);
        Assert.Equal("Phase 100", core.AddLast().Text);
        PhaseTasks tasks = core.Rows[0].Tasks;
        tasks.Paste(tasks.Rows[0], 0, 0, string.Join('\n', Enumerable.Range(1, 600).Select(i => $"- [{(i % 2 == 0 ? 'x' : ' ')}] task {i}")));
        Assert.Equal((PhaseTasks.Max, PhaseTasks.Max / 2, true), (tasks.Count, tasks.DoneCount, tasks.IsFull));
        Assert.False(tasks.Add("one more", done: false));
        Assert.False(PhasesElementCore.MoveTask(core.Rows[1], new PhaseTask { Text = "x" }, core.Rows[0]));
        Assert.Equal("task 500", tasks.Rows[^1].Text);
    }

    [Fact]
    public void PastedPhases_BringTheirTasks()
    {
        var core = new PhasesElementCore();
        core.Paste(core.Rows[0], 0, 0, Sample);
        Assert.Equal((3, 2, 3), (core.Rows.Count, core.Rows[0].Tasks.Count, core.Rows[1].Tasks.Count));
        Assert.Equal("Plan", core.Current!.Text);
        Assert.Null(core.Paste(core.Rows[2], 0, 0, "one line"));
        Assert.True(PhasesElementCore.MoveTask(core.Rows[1], core.Rows[1].Tasks.Rows[0], core.Rows[2]));
        Assert.Equal((2, 1), (core.Rows[1].Tasks.Count, core.Rows[2].Tasks.DoneCount));
    }

    // ------------------------------------------------------------------ events

    [Fact]
    public void OnlyAMoveOfThePlace_StartsAndFinishes()
    {
        string before = PhasesElementCore.Load(Sample).Save();
        Assert.Equal("Launch/Build", Moved(c => c.GoNext()));
        Assert.Equal("Launch/Build", Moved(c => c.GoTo(c.Rows[2])));
        Assert.Equal("/Build,Launch", Moved(c =>
        {
            c.GoNext();
            c.GoNext();
        }));
        Assert.Equal("/", Moved(c => c.GoBack()));
        Assert.Equal("/", Moved(c => c.Restart()));
        Assert.Equal("/", Moved(c => c.Remove(c.Current!)));
        Assert.Equal("/", Moved(c => c.Move(c.Rows[2], 0)));
        Assert.Equal("/", Moved(c => c.Rows[1].Text = "Make"));
        Assert.Equal("/", Moved(c => c.AddLast().Text = "New"));
        Assert.Same(PhaseMoves.None, PhasesElementCore.Moves(before, new PhasesElementCore().Save())); // Clear
        Assert.Same(PhaseMoves.None, PhasesElementCore.Moves(null, before));

        string Moved(Action<PhasesElementCore> change)
        {
            PhasesElementCore core = PhasesElementCore.Load(before);
            change(core);
            PhaseMoves moves = PhasesElementCore.Moves(before, core.Save());
            return $"{string.Join(',', moves.Started)}/{string.Join(',', moves.Finished)}";
        }
    }

    // ------------------------------------------------------------------ others that read the card

    [Fact]
    public void ItsTasks_AreInTheTaskPanel_AndCanBeTickedThere()
    {
        CanvasItem card = Card(PhasesElementCore.Load(Sample).Save());
        List<TaskEntry> tasks = TaskDashboardService.CollectTasks(card.BoardId, [card]);
        Assert.Equal(["Ask", "Write", "Draw", "Code", "Try"], tasks.Select(t => t.Text));
        Assert.Equal([0, 1, 2, 3, 4], tasks.Select(t => t.RowIndex));
        Assert.Equal(new PadTaskCount(2, 3), TaskCountService.Count(card.BoardId, [card]));
        string ticked = PhasesElementCore.WithTaskDone(card.TextContent, 3, done: true)!;
        Assert.Equal((4, "Build"), (PhasesElementCore.TasksIn(ticked).Count(t => t.IsDone), PhasesElementCore.Load(ticked).Current!.Text));
        Assert.Null(PhasesElementCore.WithTaskDone(card.TextContent, 5, done: true));
        Assert.Null(PhasesElementCore.WithTaskDone(card.TextContent, -1, done: true));
    }

    [Fact]
    public void EveryReader_KnowsTheCard()
    {
        CanvasItem card = Card(PhasesElementCore.Load(Sample).Save());
        Assert.Contains("   [ ] Code", DefaultCardPlainTextProvider.Instance.GetPlainText(card), StringComparison.Ordinal);
        Assert.Equal(PhasesElementCore.Load(Sample).ToPlainText(), CardView.From(card).Text);
        Assert.Contains("- [ ] Code", BoardMarkdownExporter.CardMarkdown(card, 2), StringComparison.Ordinal);
        string speech = Speech(card);
        Assert.Contains("Phase two of three", speech, StringComparison.Ordinal);
        Assert.Contains("Build", speech, StringComparison.Ordinal);
        Assert.Contains("Code", speech, StringComparison.Ordinal);
        Assert.Contains("، التخطيط.", Speech(Card("""{"phases":[{"text":"التخطيط"},{"text":"البناء"}]}""")), StringComparison.Ordinal);
        Assert.Contains("2. [ ] **Build** (until 2026-12-20)\n   - [x] Draw", PhasesElementCore.Load(card.TextContent).ToMarkdown(string.Empty), StringComparison.Ordinal);
        Assert.True(ExportRules.Goes(CanvasItemType.Phases));
        Assert.False(PrivateCards.Has(CanvasItemType.Phases));
    }

    // ------------------------------------------------------------------ ✦

    [Fact]
    public void AnAnswer_GivesPhasesWithDays_AndLeavesTheProjectWhereItIs()
    {
        CardFill fill = CardFills.Of(CanvasItemType.Phases)!;
        var clock = new FakeDateTimeProvider { UtcNow = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero) };
        string stored = PhasesElementCore.Load(Sample).Save();
        Assert.Contains("\"[x] Draw\"", fill.Read(stored), StringComparison.Ordinal);
        Assert.Equal(PhasesElementCore.Load(stored).ToPlainText(), PhasesElementCore.Load(fill.Take(stored, fill.Read(stored), clock).Stored).ToPlainText());

        FillResult result = fill.Take(stored, """{"phases":[{"name":"Plan","tasks":["[x] Ask"]},{"name":"build","tasks":["Draw"],"start":"tomorrow","end":"2027-01-10"},{"name":"Test","tasks":[]}]}""", clock);
        PhasesElementCore core = PhasesElementCore.Load(result.Stored);
        Assert.Equal(("build", PhasesElementCore.Load(stored).Rows[1].Id), (core.Current!.Text, core.Current.Id));
        Assert.Equal((new DateOnly(2026, 12, 29), new DateOnly(2027, 1, 10)), (core.Current.Start, core.Current.End));
        Assert.Same(PhaseMoves.None, PhasesElementCore.Moves(stored, result.Stored));
        Assert.Equal("Plan", PhasesElementCore.Load(fill.Take(null, """{"phases":[{"name":"Plan"},{"name":"Do"}]}""", clock).Stored).Current!.Text);
    }

    [Theory]
    [InlineData("""{"phases":[]}""")]
    [InlineData("""{"phases":[{"name":"Plan","current":true}]}""")]
    [InlineData("""{"phases":[{"name":"Plan","tasks":"Ask"}]}""")]
    [InlineData("""{"phases":[{"name":"Plan","end":"when it is ready"}]}""")]
    [InlineData("Plan, then build.")]
    public void AnAnswerThatDoesNotFit_ChangesNothing(string answer)
    {
        FillResult result = CardFills.Of(CanvasItemType.Phases)!.Take(Sample, answer, new FakeDateTimeProvider());
        Assert.Null(result.Stored);
        Assert.False(string.IsNullOrWhiteSpace(result.Problem));
    }

    private static string Speech(CanvasItem c) => CardSpeechText.Build(new CardContent(c.Id, c.BoardId, c.ItemType, c.Title, c.TextContent, c.Bounds))!.Text;

    private static CanvasItem Card(string text) =>
        CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Phases, "App", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, DateTimeOffset.UnixEpoch, text);
}
