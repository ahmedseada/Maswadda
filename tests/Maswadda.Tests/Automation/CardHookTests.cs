using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Automation;

/// <summary>"When… then…" on a card itself, and the end of an agent's run. The agents are pretended; no program is started.</summary>
public sealed class CardHookTests
{
    private const string Tasks = "[ ] Write the page\n[ ] Test it\n  [ ] On a phone\n[x] Plan";

    // ---------------------------------------------------------------- an agent finishes

    [Fact]
    public async Task AGoodEnd_TicksOnlyTheTasksItWasGiven_AsOneNamedUndoStep()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        AgentRun run = r.Runs.Begin(r.F.Pad.Id, "Claude Code", [AgentWork.On(list.Id, TaskListText.Parse(Tasks), t => t.RowIndex == 1)]);

        r.Runs.End(run, AgentResult.Good);
        await r.UntilAsync(list, hook, 1);

        Assert.Equal("[ ] Write the page\n[x] Test it\n  [ ] On a phone\n[x] Plan", Lines(await r.F.TextAsync(list)));
        Assert.Equal((HappenedKind.Done, "Ticked 1 task of “List”"), Last(r, list, hook));
        Assert.Contains("When an agent finishes: ticked tasks of “List”", r.F.History.UndoDescription, StringComparison.Ordinal);
        await r.F.History.UndoAsync();
        Assert.Equal(Tasks, Lines(await r.F.TextAsync(list)));
        await r.F.QuietAsync();
        Assert.True(r.State(list, hook).IsOn); // taking back what it did is no change of the hook
    }

    [Theory]
    [InlineData(AgentResult.Failed, "Claude Code failed, so nothing was done: why")]
    [InlineData(AgentResult.Stopped, "Claude Code was stopped, so nothing was done: why")]
    [InlineData(AgentResult.Unknown, "Claude Code ended, and Maswadda can't tell how, so nothing was done: why")]
    public async Task ABadOrUnknownEnd_NeverTicks_AlsoWhenTheHookTakesEveryEnd(AgentResult result, string said)
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        r.Runs.End(r.Begin(list), result, "why");
        await r.UntilAsync(list, hook, 1);
        Assert.Equal((HappenedKind.Skipped, said), Last(r, list, hook));

        CardHook any = await r.DefineAsync(list, hook with { When = hook.When with { AgentEnd = AgentEnds.Any } });
        r.Runs.End(r.Begin(list), result);
        await r.UntilAsync(list, any, 2);
        Assert.Equal(HappenedKind.Skipped, Last(r, list, any).Kind);
        Assert.EndsWith("so nothing was ticked", Last(r, list, any).Text, StringComparison.Ordinal);
        Assert.Equal(Tasks, Lines(await r.F.TextAsync(list)));
    }

    [Fact]
    public async Task ABadEnd_CanBeNoticed_ButAnUnknownOneIsNoFailure()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem code = await r.F.AddAsync(CanvasItemType.Code, "Code", "x");
        await r.DefineAsync(code, Hook(EventKind.AgentFinished, HookAction.Notify, w => w with { AgentEnd = AgentEnds.NotWell }));
        r.Runs.End(r.Begin(code), AgentResult.Unknown);
        r.Runs.End(r.Begin(code), AgentResult.Good);
        await r.F.QuietAsync();
        Assert.Empty(r.F.Window.Notes);
        r.Runs.End(r.Begin(code), AgentResult.Failed);
        await Eventually.TrueAsync(() => r.F.Window.Notes.Count == 1);
    }

    [Fact]
    public async Task TwoRunsAtOnce_EachTicksItsOwnTasks_AndEndsOnce()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        AgentRun one = r.Runs.Begin(r.F.Pad.Id, "A", [AgentWork.On(list.Id, TaskListText.Parse(Tasks), t => t.RowIndex == 0)]);
        AgentRun two = r.Runs.Begin(r.F.Pad.Id, "B", [AgentWork.On(list.Id, TaskListText.Parse(Tasks), t => t.RowIndex == 2)]);

        r.Runs.End(two, AgentResult.Good);
        r.Runs.End(one, AgentResult.Good);
        r.Runs.End(one, AgentResult.Failed); // too late: it ended
        await r.UntilAsync(list, hook, 2);
        await r.F.QuietAsync();

        Assert.Equal("[x] Write the page\n[ ] Test it\n  [x] On a phone\n[x] Plan", Lines(await r.F.TextAsync(list)));
        Assert.Equal(2, r.State(list, hook).History.Count);
        Assert.Empty(r.Runs.Open);
    }

    [Theory]
    [InlineData("[ ] Test it\n[ ] Write the page", "[x] Test it\n[x] Write the page", 2, 0, 0)] // moved
    [InlineData("[ ] Write the page now\n[ ] Test it", "[ ] Write the page now\n[x] Test it", 1, 0, 1)] // edited
    [InlineData("[ ] Test it", "[x] Test it", 1, 0, 1)] // deleted
    [InlineData("[x] Write the page\n[ ] Test it", "[x] Write the page\n[x] Test it", 1, 1, 0)] // ticked by the user meanwhile
    [InlineData("[ ] Write the page\n[ ] Write the page\n[ ] Test it", "[ ] Write the page\n[ ] Write the page\n[x] Test it", 1, 0, 1)] // a second one with the same words
    [InlineData("", "", 0, 0, 2)]
    public void OnlyRowsThatAreCertainlyTheSame_AreTicked(string now, string expected, int ticked, int done, int left)
    {
        AgentWork work = AgentWork.On(Guid.NewGuid(), TaskListText.Parse("[ ] Write the page\n[ ] Test it\n[x] Plan"));
        Assert.Equal((expected, ticked, done, left), work.Tick(now) with { Text = Lines(work.Tick(now).Text) });
    }

    [Fact]
    public void OneOfTwoEqualTasks_CannotBeTold_ButBothCan()
    {
        const string twins = "[ ] Call\n[ ] Call";
        Assert.Equal((0, 1), Counts(AgentWork.On(Guid.NewGuid(), TaskListText.Parse(twins), t => t.RowIndex == 0).Tick(twins)));
        Assert.Equal((2, 0), Counts(AgentWork.On(Guid.NewGuid(), TaskListText.Parse(twins)).Tick(twins)));

        static (int, int) Counts((string, int Ticked, int, int Left) result) => (result.Ticked, result.Left);
    }

    [Fact]
    public async Task AChangedRow_IsNamedInTheHistory()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync("[ ] One\n[ ] Two");
        AgentRun run = r.Begin(list);
        await r.F.ChangeAsync(list, c => c.UpdateText("[ ] One, but other\n[ ] Two", DateTimeOffset.UtcNow));
        r.Runs.End(run, AgentResult.Good);
        await r.UntilAsync(list, hook, 1);
        Assert.Equal("Ticked 1 task of “List”; 1 task was changed, is gone or is there twice", Last(r, list, hook).Text);
        Assert.Equal("[ ] One, but other\n[x] Two", Lines(await r.F.TextAsync(list)));
    }

    [Fact]
    public async Task AHookOnOneTask_TicksThatTaskOnly_AndOnlyWhenTheAgentHadIt()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", "[ ] One\n[ ] Two");
        CardHook hook = await r.DefineAsync(list, Hook(EventKind.AgentFinished, HookAction.TickWorked) with { Row = "Two" });
        r.Runs.End(r.Runs.Begin(r.F.Pad.Id, "A", [AgentWork.On(list.Id, TaskListText.Parse(list.TextContent), t => t.RowIndex == 0)]), AgentResult.Good);
        await r.F.QuietAsync();
        Assert.Empty(r.State(list, hook).History);
        r.Runs.End(r.Begin(list), AgentResult.Good);
        await r.UntilAsync(list, hook, 1);
        Assert.Equal("[ ] One\n[x] Two", Lines(await r.F.TextAsync(list)));
    }

    [Fact]
    public async Task ARunForAnotherCard_OrOnAnotherPad_IsNotAboutThisCard()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        CanvasItem other = await r.F.AddAsync(CanvasItemType.Text, "Other", "x");
        r.Runs.End(r.Begin(other), AgentResult.Good);
        r.Runs.End(r.Runs.Begin(Guid.NewGuid(), "A", [AgentWork.On(list.Id, TaskListText.Parse(Tasks))]), AgentResult.Good);
        await r.F.QuietAsync();
        Assert.Empty(r.State(list, hook).History);
    }

    [Fact]
    public async Task ARunThatWasOpenWhenMaswaddaClosed_EndsAsStopped_AtTheNextStart()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        r.Begin(list);
        await r.Runs.Saving;
        await r.F.Engine.DisposeAsync(); // Maswadda ends, and the run with it

        var runs = new AgentRuns(r.F.State);
        await using AutomationEngine next = r.F.NewEngine((_, p) => p with { Agents = runs });
        next.SetOpenPads([r.F.Pad.Id]);
        await next.StartAsync();
        await Eventually.TrueAsync(() => next.StateOf(list, hook).History.Count == 1);
        Assert.Equal("Claude Code was stopped, so nothing was done: Maswadda was closed while it worked.", next.StateOf(list, hook).History[0].Text);
        Assert.Equal(Tasks, Lines(await r.F.TextAsync(list)));
        await runs.Saving;

        var third = new AgentRuns(r.F.State);
        var ends = new List<AgentRunEnd>();
        third.Ended += ends.Add;
        await third.ReportCutOffAsync();
        Assert.Empty(ends); // said once
    }

    [Fact]
    public async Task TheEventAndHookCards_KnowTheNewEventToo()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", Tasks);
        (CanvasItem @event, CanvasItem hook) = await r.F.ChainAsync(await r.F.AddEventAsync(EventKind.AgentFinished), await r.F.AddHookAsync(HookAction.TickWorked), list);
        r.Runs.End(r.Begin(list), AgentResult.Failed);
        r.Runs.End(r.Begin(list), AgentResult.Good);
        await r.F.UntilAsync(hook, 1);
        Assert.Equal("[x] Write the page\n[x] Test it\n  [x] On a phone\n[x] Plan", Lines(await r.F.TextAsync(list)));
        Assert.Equal(["Claude Code finished", "Claude Code failed, so nothing was done"], r.F.Happened(@event).Select(h => h.Text));
        Assert.Equal("Ticked 3 tasks of “List”", r.F.Happened(hook)[0].Text);
    }

    // ---------------------------------------------------------------- the rules of the switch

    [Fact]
    public async Task ANewHook_IsOff_UntilTheUsersSwitch()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", Tasks);
        CardHook hook = await r.StoreAsync(list, Hook(EventKind.AgentFinished, HookAction.TickWorked));
        Assert.Equal(0, r.F.Engine.Watching);
        r.Runs.End(r.Begin(list), AgentResult.Good);
        await r.F.QuietAsync();
        Assert.False(r.State(list, hook).IsOn);
        Assert.Equal(Tasks, Lines(await r.F.TextAsync(list)));
    }

    [Fact]
    public async Task ACopy_AnImport_AndAChangeFromOutside_AreOff()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        CanvasItem now = (await r.F.Items.GetByIdAsync(list.Id))!;
        CanvasItem copy = CanvasItem.Create(r.F.Pad.Id, CanvasItemType.TaskList, "Copy", now.Bounds, StorageMode.Inline, DateTimeOffset.UtcNow, Tasks, metadata: now.Metadata);
        await r.F.Items.SaveAsync(copy);
        CardHook same = Assert.Single(CardHook.Of(copy));
        Assert.Equal(hook.Id, same.Id);
        Assert.NotEqual(hook.KeyOn(list.Id), same.KeyOn(copy.Id));
        Assert.False(r.State(copy, same).IsOn);
        r.Runs.End(r.Begin(copy), AgentResult.Good);
        await r.F.QuietAsync();
        Assert.Equal(Tasks, Lines(await r.F.TextAsync(copy)));

        // A sync or an agent writes another action into the stored hook.
        CardHook other = (hook with { Do = new HookElementData { Action = HookAction.Notify } }).Ready();
        await r.F.ChangeAsync(list, c => c.SetMetadata(other.In(CardMetadata.Parse(c.Metadata)).ToJson(), DateTimeOffset.UtcNow));
        await r.F.QuietAsync();
        Assert.False(r.State(list, other).IsOn);
        Assert.Equal("It was changed from outside the card. Look at it and switch it on again.", r.State(list, other).OffReason);
    }

    [Fact]
    public async Task ARemovedHook_IsForgotten_AndUndoBringsItBackOff()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook hook) = await r.ListAsync(Tasks);
        await r.F.ChangeAsync(list, c => c.SetMetadata(hook.NotIn(CardMetadata.Parse(c.Metadata)).ToJson(), DateTimeOffset.UtcNow));
        await r.F.QuietAsync();
        Assert.Equal(0, r.F.Engine.Watching);
        await r.F.History.UndoAsync();
        await r.F.QuietAsync();
        Assert.Single(CardHook.Of((await r.F.Items.GetByIdAsync(list.Id))!));
        Assert.False(r.State(list, hook).IsOn);
    }

    [Fact]
    public async Task AHookOnItsOwnChange_StopsAfterOnce_AlsoWithTwoThatWakeEachOther()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem one = await r.F.AddAsync(CanvasItemType.Text, "One", "a");
        CardHook line = await r.DefineAsync(one, Hook(EventKind.CardChanged, HookAction.AddLine));
        CardHook colour = await r.DefineAsync(one, Hook(EventKind.CardChanged, HookAction.Colour));
        await r.F.ChangeAsync(one, c => c.UpdateText("b", DateTimeOffset.UtcNow));
        await r.UntilAsync(one, line, 1);
        await Task.Delay(500);
        await r.F.QuietAsync();
        Assert.InRange(r.State(one, line).History.Count(h => h.Kind == HappenedKind.Done), 1, 2);
        Assert.InRange(r.State(one, colour).History.Count(h => h.Kind == HappenedKind.Done), 1, 2);
        int before = r.State(one, line).History.Count;
        await Task.Delay(500);
        Assert.Equal(before, r.State(one, line).History.Count);
    }

    [Fact]
    public async Task RunningACard_StillAsksFirst()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem reminder = await r.F.AddAsync(CanvasItemType.Reminder, "Build", null);
        CanvasItem code = await r.F.AddAsync(CanvasItemType.Code, "Code", "dotnet build");
        await r.F.ConnectAsync(reminder, code);
        CardHook hook = await r.DefineAsync(reminder, Hook(EventKind.ReminderDue, HookAction.Run));
        await Eventually.TrueAsync(() => r.State(reminder, hook).Question is not null);
        r.F.Time.Alert(Alert(reminder));
        await r.F.QuietAsync();
        Assert.Empty(r.F.Runner.Runs);

        r.F.Engine.Answer(hook.KeyOn(reminder.Id), r.State(reminder, hook).Question!.Fingerprint, allow: true);
        r.F.Time.Alert(Alert(reminder));
        await Eventually.TrueAsync(() => !r.F.Runner.Runs.IsEmpty);

        // Another reminder of the pad is not this one.
        int runs = r.F.Runner.Runs.Count;
        r.F.Time.Alert(Alert(reminder) with { ItemId = Guid.NewGuid() });
        await r.F.QuietAsync();
        Assert.Equal(runs, r.F.Runner.Runs.Count);
    }

    [Fact]
    public async Task OnlyTheTaskOrTheCardItIsOn_Counts()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", "[ ] One\n[ ] Two");
        CanvasItem other = await r.F.AddAsync(CanvasItemType.TaskList, "Other", "[ ] Two");
        await r.DefineAsync(list, Hook(EventKind.TaskTicked, HookAction.Notify) with { Row = "Two" });
        await r.F.ChangeAsync(other, c => c.UpdateText("[x] Two", DateTimeOffset.UtcNow));
        await r.F.ChangeAsync(list, c => c.UpdateText("[x] One\n[ ] Two", DateTimeOffset.UtcNow));
        await r.F.QuietAsync();
        Assert.Empty(r.F.Window.Notes);
        await r.F.ChangeAsync(list, c => c.UpdateText("[x] One\n[x] Two", DateTimeOffset.UtcNow));
        await Eventually.TrueAsync(() => r.F.Window.Notes.Count == 1);
    }

    // ---------------------------------------------------------------- what leaves the computer, and old data

    [Fact]
    public async Task NothingOfAHook_ReachesAGuest_OrAnExportedApp()
    {
        await using Rig r = await Rig.CreateAsync();
        (CanvasItem list, CardHook _) = await r.ListAsync(Tasks);
        CanvasItem now = (await r.F.Items.GetByIdAsync(list.Id))!;
        Assert.Contains("\"when\"", now.Metadata, StringComparison.Ordinal);
        SharedCard sent = SharedCards.From(now, new HashSet<Guid> { now.Id }, null);
        Assert.DoesNotContain("TickWorked", System.Text.Json.JsonSerializer.Serialize(sent), StringComparison.OrdinalIgnoreCase);
        CanvasItem made = SharedCards.ToItem(sent, now.Id, now.BoardId, DateTimeOffset.UtcNow, null); // an exported card is made the same way
        Assert.Empty(CardHook.Of(made));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"frame":"Frameless"}""")]
    [InlineData("""{"when":"not json"}""")]
    [InlineData("""{"when":"[1,{},{\"id\":\"no\"}]"}""")]
    [InlineData("""{"when":"[{\"id\":\"5f0e8d3a-0000-0000-0000-000000000001\",\"when\":{\"kind\":\"OfTheFuture\"},\"do\":{\"action\":\"Notify\"}}]"}""")]
    public async Task OldBrokenAndNewerData_Load_WithoutAHook(string? metadata)
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem card = CanvasItem.Create(r.F.Pad.Id, CanvasItemType.Text, "Old", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, DateTimeOffset.UtcNow, "x", metadata: metadata);
        await r.F.Items.SaveAsync(card);
        Assert.All(CardHook.Of((await r.F.Items.GetByIdAsync(card.Id))!), h => Assert.Equal(EventKind.None, h.When.Kind));
    }

    [Fact]
    public void WhatIsStored_ComesBackTheSame_BesideTheOtherMetadata()
    {
        CardMetadata metadata = CardMetadata.Parse("""{"frame":"Frameless","later":{"a":1}}""");
        CardHook one = Hook(EventKind.AgentFinished, HookAction.TickWorked).Ready(), two = (Hook(EventKind.TaskTicked, HookAction.Notify) with { Row = "مهمة" }).Ready();
        CardMetadata stored = CardMetadata.Parse(two.In(one.In(metadata)).ToJson());
        Assert.Equal([one, two], CardHook.Of(stored));
        Assert.Equal([one.Stored, two.Stored], CardHook.Of(stored).Select(h => h.Stored));
        Assert.Contains("later", stored.ToJson(), StringComparison.Ordinal);
        Assert.Equal(metadata.ToJson(), CardHook.Without(stored).ToJson());
        for (int i = 0; i < 12; i++)
        {
            stored = Hook(EventKind.CardChanged, HookAction.Notify).Ready().In(stored);
        }

        Assert.Equal(CardHook.MaxOnCard, CardHook.Of(stored).Count);
    }

    // ---------------------------------------------------------------- helpers

    internal static CardHook Hook(EventKind kind, HookAction action, Func<EventElementData, EventElementData>? more = null)
    {
        var when = new EventElementData { Kind = kind };
        return new CardHook { When = more?.Invoke(when) ?? when, Do = new HookElementData { Action = action } };
    }

    internal static ScheduledAlert Alert(CanvasItem card) =>
        new(card.Id, card.BoardId, card.ItemType, card.Title, "due", DateTimeOffset.UtcNow, false, false, string.Empty);

    internal static string Lines(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n");

    internal static (HappenedKind Kind, string Text) Last(Rig r, CanvasItem card, CardHook hook) => (r.State(card, hook).History[0].Kind, r.State(card, hook).History[0].Text);

    internal sealed class Rig : IAsyncDisposable
    {
        public AutomationFixture F { get; private set; } = null!;

        public AgentRuns Runs { get; private set; } = null!;

        public static async Task<Rig> CreateAsync(Func<AutomationFixture, AutomationParts, AutomationParts>? more = null)
        {
            var r = new Rig();
            r.F = await AutomationFixture.CreateAsync((f, p) =>
            {
                p = p with { Agents = r.Runs = new AgentRuns(f.State) };
                return more?.Invoke(f, p) ?? p;
            });
            return r;
        }

        public AutomationState State(CanvasItem card, CardHook hook) => F.Engine.StateOf(card, hook);

        public Task UntilAsync(CanvasItem card, CardHook hook, int count) => Eventually.TrueAsync(() => State(card, hook).History.Count >= count);

        public AgentRun Begin(CanvasItem card) => Runs.Begin(F.Pad.Id, "Claude Code",
            [card.ItemType == CanvasItemType.TaskList ? AgentWork.On(card.Id, TaskListText.Parse(card.TextContent)) : AgentWork.On(card.Id)]);

        public async Task<(CanvasItem List, CardHook Hook)> ListAsync(string tasks)
        {
            CanvasItem list = await F.AddAsync(CanvasItemType.TaskList, "List", tasks);
            return (list, await DefineAsync(list, Hook(EventKind.AgentFinished, HookAction.TickWorked)));
        }

        public async Task<CardHook> StoreAsync(CanvasItem card, CardHook hook)
        {
            CardHook ready = hook.Ready();
            await F.ChangeAsync(card, c => c.SetMetadata(ready.In(CardMetadata.Parse(c.Metadata)).ToJson(), DateTimeOffset.UtcNow));
            await F.Engine.WhenTakenAsync();
            return ready;
        }

        public async Task<CardHook> DefineAsync(CanvasItem card, CardHook hook)
        {
            CardHook ready = await StoreAsync(card, hook);
            await F.Engine.SwitchOnAsync((await F.Items.GetByIdAsync(card.Id))!, ready);
            await F.Engine.WhenTakenAsync();
            await F.Engine.WhenTakenAsync();
            return ready;
        }

        public ValueTask DisposeAsync() => F.DisposeAsync();
    }
}
