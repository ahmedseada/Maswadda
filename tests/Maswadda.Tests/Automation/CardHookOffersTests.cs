using System.Net;
using System.Net.Http;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Git;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Xunit;
using static Maswadda.Tests.Automation.CardHookTests;

namespace Maswadda.Tests.Automation;

/// <summary>
/// "When…" offers everything the engine can do: a new <see cref="EventKind"/>, <see cref="HookAction"/> or <see cref="HookCheck"/>
/// fails here until it is offered and works, or has its reason in <see cref="CardHookOffers"/>. Models, agents and services are pretended.
/// </summary>
public sealed class CardHookOffersTests
{
    private const string Two = "[ ] One\n[ ] Two";

    public static TheoryData<EventKind, bool> Events()
    {
        var all = new TheoryData<EventKind, bool>();
        foreach (EventKind kind in Enum.GetValues<EventKind>().Where(k => k != EventKind.None))
        {
            all.Add(kind, false);
            all.Add(kind, true);
        }

        return all;
    }

    public static TheoryData<HookAction, bool, HookPlace> ActionsAndPlaces()
    {
        var all = new TheoryData<HookAction, bool, HookPlace>();
        foreach (HookAction action in Enum.GetValues<HookAction>().Where(a => a != HookAction.None))
        {
            foreach (bool isTask in new[] { false, true })
            {
                IReadOnlyList<HookPlace> places = CardHookOffers.Places(action, CanvasItemType.TaskList, isTask, canRun: false);
                foreach (HookPlace place in places.Count == 0 ? [HookPlace.Own] : places)
                {
                    all.Add(action, isTask, place);
                }
            }
        }

        return all;
    }

    // ---------------------------------------------------------------- nothing is forgotten

    [Fact]
    public void EveryEvent_IsOfferedOnEveryCardAndTask_OrHasItsReason()
    {
        foreach ((CanvasItemType type, bool isRow) in Places())
        {
            IReadOnlyList<HookEventOffer> offers = CardHookOffers.Events(type, isRow);
            Assert.Equal(offers.Count, offers.Distinct().Count());
            Assert.All(offers, o => Assert.False(string.IsNullOrEmpty(o.Group)));
            foreach (EventKind kind in Enum.GetValues<EventKind>().Where(k => k != EventKind.None))
            {
                Assert.True(offers.Any(o => o.Kind == kind), $"{kind} is not offered on {type}, task: {isRow}");
                foreach (HookPlace place in CardHookOffers.IsAboutCards(kind) ? isRow ? [HookPlace.Own, HookPlace.WholeCard, HookPlace.Pad] : new[] { HookPlace.Own, HookPlace.Pad } : [HookPlace.Own])
                {
                    Assert.True(offers.Any(o => o.Kind == kind && o.About == place) != CardHookOffers.WhyNot(kind, place, type, isRow) is { Length: > 0 }, $"{kind} at {place} on {type}");
                }
            }
        }
    }

    [Fact]
    public void EveryActionAndCheck_IsOfferedOnEveryCardAndTask_OrHasItsReason()
    {
        foreach ((CanvasItemType type, bool isRow) in Places())
        {
            foreach (EventKind kind in Enum.GetValues<EventKind>())
            {
                IReadOnlyList<HookAction> offers = CardHookOffers.Actions(type, isRow, kind);
                foreach (HookAction action in Enum.GetValues<HookAction>())
                {
                    Assert.True(offers.Contains(action) != CardHookOffers.WhyNot(action, type, kind) is { Length: > 0 }, $"{action} on {type} for {kind}");
                }
            }

            Assert.All(Enum.GetValues<HookCheck>(), c => Assert.Equal(c == HookCheck.Ask && PrivateCards.Has(type), CardHookOffers.WhyNot(c, type) is not null));
        }
    }

    [Fact]
    public void WhatIsLeftOut_IsThisListAndNoMore()
    {
        Assert.Equal(
            [EventKind.CardAdded, EventKind.CardDeleted, EventKind.ListDone, EventKind.PhaseStarted, EventKind.PhaseFinished, EventKind.TimerEnds, EventKind.ReminderDue],
            Enum.GetValues<EventKind>().Where(k => CardHookOffers.WhyNot(k, HookPlace.Own, CanvasItemType.Text, false) is not null));
        Assert.Equal(
            [EventKind.CardAdded, EventKind.CardChanged, EventKind.CardDeleted, EventKind.ListDone, EventKind.PhaseStarted, EventKind.PhaseFinished, EventKind.TimerEnds, EventKind.ReminderDue],
            Enum.GetValues<EventKind>().Where(k => CardHookOffers.WhyNot(k, HookPlace.Own, CanvasItemType.TaskList, true) is not null));
        Assert.All(Enum.GetValues<EventKind>(), k => Assert.Null(CardHookOffers.WhyNot(k, HookPlace.Pad, CanvasItemType.Text, false)));
        Assert.Equal([HookAction.None, HookAction.TickWorked], Enum.GetValues<HookAction>().Where(a => CardHookOffers.WhyNot(a, CanvasItemType.Text, EventKind.Every) is not null));
        Assert.Equal([HookAction.None, HookAction.Summarize, HookAction.Translate, HookAction.Tag], Enum.GetValues<HookAction>().Where(a => CardHookOffers.WhyNot(a, CanvasItemType.Secret, EventKind.AgentFinished) is not null));
        Assert.All(new[] { EventKind.PhaseStarted, EventKind.PhaseFinished }, k => Assert.Null(CardHookOffers.WhyNot(k, HookPlace.Own, CanvasItemType.Phases, false)));
        Assert.Empty(CardHookOffers.Events(CanvasItemType.Hook, false));
        Assert.Empty(CardHookOffers.Events(CanvasItemType.BulletList, true));
    }

    // ---------------------------------------------------------------- every event starts a hook on a card and on a task

    [Theory]
    [MemberData(nameof(Events))]
    public async Task EveryEvent_StartsAHookOnACardAndOnATask(EventKind kind, bool isTask)
    {
        using var folder = new TempFolder();
        using GitSandbox? git = kind is EventKind.Commit or EventKind.BranchChanged ? new GitSandbox() : null;
        git?.Commit("a.txt", "1", "First");
        var web = new HandService { Rows = [RepositoryEventTests.Build(1)] };
        await using Rig r = await Rig.CreateAsync((f, p) =>
        {
            web.Clock = new HandClock(f.Clock);
            return p with { Repositories = web.NewEvents(), Git = git?.Repository };
        });
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "there.txt"), "x");
        CanvasItem card = await r.F.AddAsync(isTask ? CanvasItemType.TaskList : CanvasItemType.Text, "Mine", isTask ? Two : "x");
        CanvasItem other = kind is EventKind.PhaseStarted or EventKind.PhaseFinished
            ? await r.F.AddAsync(CanvasItemType.Phases, "Other", "Plan\nBuild")
            : await r.F.AddAsync(CanvasItemType.TaskList, "Other", "[ ] Three");
        HookEventOffer offer = CardHookOffers.Events(card.ItemType, isTask).First(o => o.Kind == kind);
        CardHook hook = await r.DefineAsync(card, Hook(kind, HookAction.Notify, d => d with
        {
            Folder = EventElementCore.IsFiles(kind) ? folder.Path : git?.Path ?? string.Empty, Repository = EventElementCore.IsRepository(kind) ? GitHubKit.Tools.WebAddress : string.Empty, Minutes = 5
        }) with { About = offer.About, Row = isTask ? "Two" : null });
        Assert.Equal(offer.About, hook.About);
        Assert.Equal(kind is EventKind.CardAdded or EventKind.CardChanged or EventKind.CardDeleted or EventKind.TaskTicked or EventKind.ListDone or EventKind.PhaseStarted or EventKind.PhaseFinished ? 0 : 1, r.F.Engine.Watching);

        CanvasItem about = offer.About is HookPlace.Own or HookPlace.WholeCard ? card : other;
        switch (kind)
        {
            case EventKind.CardAdded:
                await r.F.AddAsync(CanvasItemType.Text, "New", "x");
                break;
            case EventKind.CardChanged:
                await r.F.ChangeAsync(about, c => c.UpdateText(c.TextContent + " now", DateTimeOffset.UtcNow));
                break;
            case EventKind.CardDeleted:
                await r.F.DeleteAsync(about);
                break;
            case EventKind.TaskTicked when about.ItemType != CanvasItemType.TaskList:
                await r.F.ChangeAsync(about, c => c.SetTaskDone(true, DateTimeOffset.UtcNow));
                break;
            case EventKind.TaskTicked or EventKind.ListDone:
                await r.F.ChangeAsync(about, c => c.UpdateText(c.TextContent!.Replace("[ ]", "[x]", StringComparison.Ordinal), DateTimeOffset.UtcNow));
                break;
            case EventKind.PhaseStarted or EventKind.PhaseFinished:
                await r.F.ChangeAsync(other, c => c.UpdateText("[done] Plan\n[now] Build", DateTimeOffset.UtcNow));
                break;
            case EventKind.AtTime or EventKind.Every:
                r.F.Clock.Advance(TimeSpan.FromDays(1));
                r.F.Time.Tick();
                break;
            case EventKind.TimerEnds or EventKind.ReminderDue:
                r.F.Time.Alert(Alert(other) with { ItemType = kind == EventKind.TimerEnds ? CanvasItemType.Timer : CanvasItemType.Reminder });
                break;
            case EventKind.FileNew:
                await Task.Delay(300); // the watcher has seen what is there
                await File.WriteAllTextAsync(Path.Combine(folder.Path, "a.txt"), "x");
                break;
            case EventKind.FileChanged:
                await Task.Delay(300);
                await File.WriteAllTextAsync(Path.Combine(folder.Path, "there.txt"), "changed");
                break;
            case EventKind.Commit or EventKind.BranchChanged:
                for (int i = 0; r.State(card, hook).History.Count == 0 && i < 15; i++) // the first look takes as long as this computer needs
                {
                    if (kind == EventKind.Commit)
                    {
                        git!.Commit("a.txt", $"{i} more", $"Commit {i}");
                    }
                    else
                    {
                        git!.Git("switch", "-c", $"branch-{i}");
                    }

                    await Task.Delay(1_500);
                }

                break;
            case EventKind.BuildFailed or EventKind.NewIssue or EventKind.ReviewRequested:
                await Eventually.TrueAsync(() => r.State(card, hook).LookedAt is not null);
                await r.F.Engine.WhenTakenAsync();
                web.Rows = [kind == EventKind.BuildFailed ? RepositoryEventTests.Build(2, bad: true) : RepositoryEventTests.Issue(2), .. web.Rows];
                await web.NextLookAsync();
                break;
            case EventKind.AgentFinished:
                r.Runs.End(r.Begin(card), AgentResult.Good);
                break;
            default:
                r.F.Models.Report(kind, "Idrak says so");
                break;
        }

        await r.UntilAsync(card, hook, 1);
        Assert.Equal((HappenedKind.Done, "Notification shown"), Last(r, card, hook));
    }

    // ---------------------------------------------------------------- every action works, here, on the linked card and on a chosen one

    [Theory]
    [MemberData(nameof(ActionsAndPlaces))]
    public async Task EveryAction_WorksFromACardAndFromATask_WhereItIsOffered(HookAction action, bool isTask, HookPlace place)
    {
        using var kit = new GitHubKit();
        await kit.SignInAsync();
        kit.Web.Get("/repos/octo/tools/issues?state=all&creator=sara", "[]");
        kit.Web.Post("/repos/octo/tools/issues", """{"number":8}""", HttpStatusCode.Created);
        await using Rig r = await Rig.CreateAsync((f, p) => p with { Changes = kit.Control, Window = f.Window });
        r.F.Window.Changes = new RepositoryControlSwitch();
        r.F.Window.Changes.TurnOn(GitHubKit.Tools);
        r.F.Model.Answer = "door, paint";
        bool unticks = action is HookAction.Untick or HookAction.UntickAll;
        string text = unticks ? "[x] One\n[x] Two" : Two;
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "Mine", text);
        var repository = new RepositoryElementCore();
        repository.SetRepository(GitHubKit.Tools);
        CanvasItem other = action switch
        {
            HookAction.Run => await r.F.AddAsync(CanvasItemType.Code, "Other", "build", x: 900),
            HookAction.CreateIssue => await r.F.AddAsync(CanvasItemType.Repository, "Other", repository.Save(), x: 900),
            _ => await r.F.AddAsync(CanvasItemType.TaskList, "Other", text, x: 900)
        };
        if (action == HookAction.Untick)
        {
            await r.F.ChangeAsync(list, c => c.SetTaskDone(true, DateTimeOffset.UtcNow));
            await r.F.ChangeAsync(other, c => c.SetTaskDone(true, DateTimeOffset.UtcNow));
        }

        if (place == HookPlace.Linked)
        {
            await r.F.ConnectAsync(list, other);
        }

        CanvasItem target = place is HookPlace.Own or HookPlace.WholeCard ? list : other;
        CardHook hook = await r.DefineAsync(list, Hook(EventKind.AgentFinished, action) with
        {
            About = HookPlace.Pad, ActOn = place, ActOnCard = place == HookPlace.Picked ? other.Id : null, Row = isTask ? "Two" : null
        });
        Assert.Equal(place, hook.ActOn);
        AgentRun run = r.Runs.Begin(r.F.Pad.Id, "Claude Code", [AgentWork.On(list.Id, TaskListText.Parse(Two)), .. target.Id == list.Id || target.ItemType != CanvasItemType.TaskList ? Array.Empty<AgentWork>() : [AgentWork.On(other.Id, TaskListText.Parse(Two))]]);
        r.Runs.End(run, AgentResult.Good);
        if (action is HookAction.Run or HookAction.CreateIssue)
        {
            await Eventually.TrueAsync(() => r.State(list, hook).Question is not null);
            Assert.Empty(r.F.Runner.Runs);
            Assert.Equal(0, kit.Web.Count(HttpMethod.Post, "/issues"));
            r.F.Engine.Answer(hook.KeyOn(list.Id), r.State(list, hook).Question!.Fingerprint, allow: true);
            if (action == HookAction.Run)
            {
                r.Runs.End(r.Begin(list), AgentResult.Good);
            }
        }

        await Eventually.TrueAsync(() => r.State(list, hook).History.Any(h => h.Kind == HappenedKind.Done));
        CanvasItem now = (await r.F.Items.GetByIdAsync(target.Id))!;
        bool isOneTask = isTask && place == HookPlace.Own;
        switch (action)
        {
            case HookAction.Notify:
                Assert.Equal("Claude Code finished", Assert.Single(r.F.Window.Notes));
                break;
            case HookAction.AddCard:
                Assert.Contains(await r.F.Items.GetByBoardIdAsync(r.F.Pad.Id), c => c.TextContent == "Claude Code finished");
                break;
            case HookAction.AddLine:
                Assert.EndsWith("[ ] Claude Code finished", now.TextContent, StringComparison.Ordinal);
                break;
            case HookAction.Tick or HookAction.Untick when isOneTask:
                Assert.Equal(unticks ? "[x] One\n[ ] Two" : "[ ] One\n[x] Two", Lines(now.TextContent));
                break;
            case HookAction.Tick or HookAction.Untick:
                Assert.Equal((!unticks, text), (now.IsTaskDone, Lines(now.TextContent)));
                break;
            case HookAction.TickAll or HookAction.UntickAll:
                Assert.Equal(unticks ? Two : "[x] One\n[x] Two", Lines(now.TextContent));
                break;
            case HookAction.TickWorked:
                Assert.Equal(isOneTask ? "[ ] One\n[x] Two" : "[x] One\n[x] Two", Lines(now.TextContent));
                break;
            case HookAction.Colour:
                Assert.Equal("#DCFCE7", now.BackgroundColor);
                break;
            case HookAction.Move:
                Assert.Equal(list.Bounds.Right + 48, now.Bounds.X);
                break;
            case HookAction.Run:
                Assert.Contains(r.F.Runner.Runs, x => x.Text == "build");
                break;
            case HookAction.CreateIssue:
                Assert.Equal(1, kit.Web.Count(HttpMethod.Post, "/issues"));
                break;
            case HookAction.Summarize:
                Assert.Contains("Summary of Claude Code finished", now.TextContent, StringComparison.Ordinal);
                break;
            case HookAction.Translate:
                Assert.Contains("ترجمة", now.TextContent, StringComparison.Ordinal);
                break;
            case HookAction.Tag:
                Assert.Contains("Tags: door, paint", now.TextContent, StringComparison.Ordinal);
                break;
            default:
                Assert.Fail($"{action} has no test");
                break;
        }

        if (target.Id == list.Id && HookElementCore.NeedsTarget(action))
        {
            await r.F.History.UndoAsync(); // one named step
            Assert.Equal(text, Lines(await r.F.TextAsync(list)));
        }
    }

    [Fact]
    public async Task ARunnableCard_RunsItself_AndARepositoryCardTakesTheIssue()
    {
        Assert.Equal(HookPlace.Own, CardHookOffers.Places(HookAction.Run, CanvasItemType.Code, false, canRun: true)[0]);
        Assert.Equal(HookPlace.Own, CardHookOffers.Places(HookAction.CreateIssue, CanvasItemType.Repository, false, canRun: false)[0]);
        await using Rig r = await Rig.CreateAsync();
        CanvasItem code = await r.F.AddAsync(CanvasItemType.Code, "Code", "build");
        CardHook hook = await r.DefineAsync(code, Hook(EventKind.FileNew, HookAction.Run));
        await Eventually.TrueAsync(() => r.State(code, hook).Question?.TargetId == code.Id);
    }

    [Theory]
    [InlineData(HookCheck.Contains, "door", true)]
    [InlineData(HookCheck.Contains, "window", false)]
    [InlineData(HookCheck.MondayToFriday, "", true)] // the test's clock says Tuesday
    [InlineData(HookCheck.Wait, "", true)]
    [InlineData(HookCheck.Ask, "Is it urgent?", true)]
    [InlineData(HookCheck.Ask, "Is it calm?", false)]
    public async Task TheChecks_HoldForAHookOnACard(HookCheck check, string text, bool passes)
    {
        List<TimeSpan> waits = [];
        await using Rig r = await Rig.CreateAsync((_, p) => p with
        {
            Wait = (time, _) =>
            {
                waits.Add(time);
                return Task.CompletedTask;
            }
        });
        r.F.Model.Answer = $$"""{"answer":"{{(passes ? "yes" : "no")}}"}""";
        CanvasItem card = await r.F.AddAsync(CanvasItemType.Text, "Notes", "x");
        CardHook hook = Hook(EventKind.CardChanged, HookAction.Notify);
        hook = await r.DefineAsync(card, hook with { Do = hook.Do with { Check = check, CheckText = text } });
        await r.F.ChangeAsync(card, c => c.UpdateText("The door", DateTimeOffset.UtcNow));
        if (passes)
        {
            await Eventually.TrueAsync(() => r.F.Window.Notes.Count == 1);
            Assert.Equal(check == HookCheck.Wait ? 1 : 0, waits.Count);
        }
        else
        {
            await r.F.QuietAsync();
            Assert.Empty(r.F.Window.Notes);
        }

        Assert.Equal(check == HookCheck.Ask ? 1 : 0, r.F.Model.Requests.Count);
    }

    // ---------------------------------------------------------------- which card

    [Fact]
    public async Task AnotherCard_IsNotThisOne_AndAChosenOneIsOnlyThat()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem mine = await r.F.AddAsync(CanvasItemType.Text, "Mine", "x"), one = await r.F.AddAsync(CanvasItemType.Text, "One", "x"), two = await r.F.AddAsync(CanvasItemType.Text, "Two", "x");
        CardHook any = await r.DefineAsync(mine, Hook(EventKind.CardChanged, HookAction.Notify) with { About = HookPlace.Pad });
        CardHook chosen = await r.DefineAsync(mine, Hook(EventKind.CardChanged, HookAction.Notify) with { About = HookPlace.Picked, AboutCard = two.Id });
        await ChangeAsync(mine);
        await ChangeAsync(one);
        await r.F.QuietAsync();
        Assert.Equal((1, 0), (r.State(mine, any).History.Count, r.State(mine, chosen).History.Count));
        await ChangeAsync(two);
        await r.UntilAsync(mine, any, 2);
        await r.UntilAsync(mine, chosen, 1);

        Task ChangeAsync(CanvasItem card) => r.F.ChangeAsync(card, c => c.UpdateText(c.TextContent + "x", DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task AChosenCardThatIsGone_OrOnAnotherPad_IsLeftAlone_AndSaid()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem mine = await r.F.AddAsync(CanvasItemType.Text, "Mine", "x"), far = await r.F.AddAsync(CanvasItemType.Text, "Far", "x", (await r.F.Pads.OpenPadAsync()).Id);
        CardHook hook = await r.DefineAsync(mine, Hook(EventKind.CardChanged, HookAction.AddLine) with { ActOn = HookPlace.Picked, ActOnCard = far.Id });
        await r.F.ChangeAsync(mine, c => c.UpdateText("y", DateTimeOffset.UtcNow));
        await r.UntilAsync(mine, hook, 1);
        Assert.Equal((HappenedKind.Failed, "The chosen card is gone or can't take this"), Last(r, mine, hook));
        Assert.Equal("x", await r.F.TextAsync(far));
    }

    [Theory]
    [InlineData("[ ] One", HappenedKind.Skipped)] // gone
    [InlineData("[ ] Two\n[ ] Two", HappenedKind.Skipped)] // which one?
    [InlineData("[x] Two", HappenedKind.Skipped)]
    [InlineData("[ ] One\n  [ ] Two", HappenedKind.Done)]
    public async Task OneTask_IsTickedOnlyWhenItIsCertain(string now, HappenedKind expected)
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", now);
        CardHook hook = await r.DefineAsync(list, Hook(EventKind.McpConnected, HookAction.Tick) with { Row = "Two" });
        r.F.Models.Report(EventKind.McpConnected, "connected");
        await r.UntilAsync(list, hook, 1);
        Assert.Equal(expected, Last(r, list, hook).Kind);
        Assert.Equal(expected == HappenedKind.Done ? "[ ] One\n  [x] Two" : now, Lines(await r.F.TextAsync(list)));
    }

    [Fact]
    public async Task OwnWords_TakeThePlaceOfTheEvents()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem card = await r.F.AddAsync(CanvasItemType.Text, "Notes", "x");
        CardHook hook = Hook(EventKind.McpConnected, HookAction.AddLine);
        hook = await r.DefineAsync(card, hook with { Do = hook.Do with { Message = "  Say hello  " } });
        r.F.Models.Report(EventKind.McpConnected, "connected");
        await r.UntilAsync(card, hook, 1);
        Assert.Equal("x\nSay hello", await r.F.TextAsync(card));
    }

    // ---------------------------------------------------------------- safety

    [Fact]
    public async Task TwoCardsThatWakeEachOther_Stop()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem one = await r.F.AddAsync(CanvasItemType.Text, "One", "x"), two = await r.F.AddAsync(CanvasItemType.Text, "Two", "x");
        CardHook first = await r.DefineAsync(one, Hook(EventKind.CardChanged, HookAction.AddLine) with { About = HookPlace.Pad });
        CardHook second = await r.DefineAsync(two, Hook(EventKind.CardChanged, HookAction.AddLine) with { About = HookPlace.Pad });
        await r.F.ChangeAsync(one, c => c.UpdateText("y", DateTimeOffset.UtcNow));
        await r.UntilAsync(two, second, 1);
        await Task.Delay(700);
        await r.F.QuietAsync();
        Assert.Equal(1, r.State(one, first).History.Count(h => h.Kind == HappenedKind.Done));
        Assert.Equal(1, r.State(two, second).History.Count(h => h.Kind == HappenedKind.Done));
    }

    [Theory]
    [InlineData("hook")]
    [InlineData("card")]
    [InlineData("pad")]
    [InlineData("switch")]
    public async Task TheWatchers_StopWhenTheHookTheCardOrThePadGoes(string gone)
    {
        using var folder = new TempFolder();
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", Two);
        CardHook file = await r.DefineAsync(list, Hook(EventKind.FileNew, HookAction.Tick, d => d with { Folder = folder.Path }) with { Row = "Two" });
        CardHook time = await r.DefineAsync(list, Hook(EventKind.Every, HookAction.UntickAll));
        CardHook idrak = await r.DefineAsync(list, Hook(EventKind.DeviceFailed, HookAction.Colour));
        Assert.Equal(3, r.F.Engine.Watching);
        Assert.Equal(1, r.F.Time.Listeners);
        switch (gone)
        {
            case "hook":
                await r.F.ChangeAsync(list, c => c.SetMetadata(CardHook.Without(CardMetadata.Parse(c.Metadata)).ToJson(), DateTimeOffset.UtcNow));
                break;
            case "card":
                await r.F.DeleteAsync(list);
                break;
            case "pad":
                r.F.Engine.ForgetPad(r.F.Pad.Id);
                break;
            default:
                foreach (CardHook hook in new[] { file, time, idrak })
                {
                    r.F.Engine.SwitchOff(hook.KeyOn(list.Id));
                }

                break;
        }

        await Eventually.TrueAsync(() => r.F.Engine.Watching == 0 && r.F.Time.Listeners == 0 && r.F.Models.Kinds is null);
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "a.txt"), "x");
        await r.F.QuietAsync();
        Assert.Equal(Two, Lines(await r.F.TextAsync(list) ?? Two));
    }

    [Fact]
    public async Task ACopy_IsOff_AlsoWithTheNewChoices()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem card = await r.F.AddAsync(CanvasItemType.Text, "Notes", "x");
        await r.DefineAsync(card, Hook(EventKind.CardAdded, HookAction.AddLine));
        CanvasItem now = (await r.F.Items.GetByIdAsync(card.Id))!;
        CanvasItem copy = CanvasItem.Create(r.F.Pad.Id, CanvasItemType.Text, "Copy", now.Bounds, StorageMode.Inline, DateTimeOffset.UtcNow, "x", metadata: now.Metadata);
        await r.F.Items.SaveAsync(copy);
        Assert.False(r.State(copy, Assert.Single(CardHook.Of(copy))).IsOn);
    }

    [Fact]
    public async Task NothingOfAPrivateCard_GoesToAModel()
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem notes = await r.F.AddAsync(CanvasItemType.Text, "Notes", "x");
        CanvasItem secret = await r.F.AddAsync(CanvasItemType.Secret, "Bank", "made-up");
        CanvasItem agentic = await r.F.AddAsync(CanvasItemType.AgenticCode, "Job", null);
        CardHook changed = await r.DefineAsync(notes, Hook(EventKind.CardChanged, HookAction.Summarize) with { About = HookPlace.Pad });
        CardHook ended = await r.DefineAsync(notes, Hook(EventKind.AgentFinished, HookAction.Tag) with { About = HookPlace.Pad });
        CardHook own = await r.DefineAsync(secret, Hook(EventKind.McpConnected, HookAction.Translate) with { ActOn = HookPlace.Picked, ActOnCard = notes.Id }); // only by hand: it is not offered
        await r.F.ChangeAsync(secret, c => c.UpdateText("made-up too", DateTimeOffset.UtcNow));
        r.Runs.End(r.Begin(agentic), AgentResult.Good, "private words");
        r.F.Models.Report(EventKind.McpConnected, "connected");
        await r.UntilAsync(secret, own, 1);
        await r.UntilAsync(notes, ended, 1);
        await r.F.QuietAsync();
        Assert.Equal((HappenedKind.Skipped, CardHookOffers.PrivateReason), Last(r, secret, own));
        Assert.Equal((HappenedKind.Skipped, CardHookOffers.PrivateReason), Last(r, notes, ended));
        Assert.Empty(r.State(notes, changed).History);
        Assert.Empty(r.F.Model.Requests);
        Assert.Equal("x", await r.F.TextAsync(notes));
        Assert.False(CardHookOffers.CanBeAbout(EventKind.CardChanged, CanvasItemType.Secret, usesModel: true));
        Assert.True(CardHookOffers.CanBeAbout(EventKind.CardChanged, CanvasItemType.Secret, usesModel: false));
    }

    // ---------------------------------------------------------------- hooks from before

    /// <summary>Exactly what Maswadda stored before "When…" offered everything.</summary>
    [Theory]
    [InlineData("""{"id":"5f0e8d3a-0000-0000-0000-000000000001","when":{"kind":"AgentFinished","at":"09:00:00","minutes":60,"folder":"","filter":"","repository":"","agentEnd":"Well"},"do":{"action":"TickWorked","check":"None","checkText":"","waitMinutes":10,"colour":"#DCFCE7","worksWhileClosed":true},"row":null,"actionIsOnLinked":false}""",
        "When an agent finishes well, tick the tasks it worked on")]
    [InlineData("""{"id":"5f0e8d3a-0000-0000-0000-000000000002","when":{"kind":"TaskTicked","at":"09:00:00","minutes":60,"folder":"","filter":"","repository":"","agentEnd":"Well"},"do":{"action":"Run","check":"None","checkText":"","waitMinutes":10,"colour":"#DCFCE7","worksWhileClosed":false},"row":"Two","actionIsOnLinked":true}""",
        "When this task is ticked, run the linked card")]
    [InlineData("""{"id":"5f0e8d3a-0000-0000-0000-000000000003","when":{"kind":"CardChanged","at":"09:00:00","minutes":60,"folder":"","filter":"","repository":"","agentEnd":"Well"},"do":{"action":"Colour","check":"None","checkText":"","waitMinutes":10,"colour":"#DBEAFE","worksWhileClosed":true},"row":null,"actionIsOnLinked":false}""",
        "When this card is changed, colour this card")]
    public async Task AStoredHook_ReadsTheSame_StaysOn_AndWorksAsBefore(string stored, string sentence)
    {
        await using Rig r = await Rig.CreateAsync();
        CanvasItem list = await r.F.AddAsync(CanvasItemType.TaskList, "List", Two);
        CanvasItem code = await r.F.AddAsync(CanvasItemType.Code, "Code", "build");
        await r.F.ConnectAsync(list, code);
        await r.F.ChangeAsync(list, c => c.SetMetadata(CardMetadata.Parse(null).WithText(CardHook.MetadataName, $"[{stored}]").ToJson(), DateTimeOffset.UtcNow));
        CanvasItem now = (await r.F.Items.GetByIdAsync(list.Id))!;
        CardHook hook = Assert.Single(CardHook.Of(now));
        Assert.Equal((stored, sentence, HookPlace.Own, HookPlace.Own), (hook.Stored, hook.Sentence(now.ItemType), hook.About, hook.ActOn));
        Assert.Equal(CardMetadata.Parse(now.Metadata).ToJson(), hook.In(CardMetadata.Parse(now.Metadata)).ToJson()); // another hook that is saved beside it changes nothing of it

        await r.F.Engine.SwitchOnAsync(now, hook);
        await r.F.Engine.WhenTakenAsync();
        await r.F.Engine.WhenTakenAsync();
        Assert.True(r.State(now, hook).IsOn);
        r.Runs.End(r.Begin(list), AgentResult.Good);
        await r.F.ChangeAsync(list, c => c.UpdateText("[ ] One\n[x] Two", DateTimeOffset.UtcNow));
        await r.UntilAsync(now, hook, 1);
        Assert.Contains(r.State(now, hook).History[0].Kind, new[] { HappenedKind.Done, HappenedKind.Asked, HappenedKind.Skipped });
        Assert.True(r.State(now, hook).IsOn);
    }

    private static IEnumerable<(CanvasItemType Type, bool IsRow)> Places() =>
        [.. Enum.GetValues<CanvasItemType>().Where(t => CardHookOffers.CanHave(t, false)).Select(t => (t, false)), (CanvasItemType.TaskList, true)];
}
