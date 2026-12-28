using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Git;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Xunit;

namespace Maswadda.Tests.Automation;

/// <summary>Everything an Event card can notice, and what it must leave alone.</summary>
public sealed class EventSourceTests
{
    private const string Tasks = "[x] one\n[ ] two";

    [Fact]
    public async Task ThePad_IsNoticed_OnceForEachStep()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        Dictionary<EventKind, CanvasItem> events = [];
        foreach (EventKind kind in new[] { EventKind.CardAdded, EventKind.CardChanged, EventKind.CardDeleted, EventKind.TaskTicked, EventKind.ListDone })
        {
            events[kind] = await f.AddEventAsync(kind);
            await f.Engine.SwitchOnAsync(events[kind]);
        }

        await f.Engine.WhenTakenAsync();
        Assert.Equal(0, f.Engine.Watching); // the pad tells it, nothing is watched
        CanvasItem list = await f.AddAsync(CanvasItemType.TaskList, "Trip", Tasks);
        await f.ChangeAsync(list, c => c.MoveTo(500, 500, f.Clock.UtcNow)); // not an event
        await f.ChangeAsync(list, c => c.UpdateText("[x] one\n[x] two", f.Clock.UtcNow));
        await f.DeleteAsync(list);
        await f.UntilAsync(events[EventKind.CardDeleted], 1);
        await f.QuietAsync();
        Assert.Equal(["“Trip” added"], Texts(EventKind.CardAdded));
        Assert.Equal(["“Trip” changed"], Texts(EventKind.CardChanged));
        Assert.Equal(["“Trip” deleted"], Texts(EventKind.CardDeleted));
        Assert.Equal(["“two” ticked"], Texts(EventKind.TaskTicked));
        Assert.Equal(["All of “Trip” done"], Texts(EventKind.ListDone));

        IEnumerable<string> Texts(EventKind kind) => f.Happened(events[kind]).Select(h => h.Text);
    }

    [Fact]
    public async Task APhase_StartsAndFinishes_WhenTheUserGoesOn_AndNotByUndoOrAnythingElse()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        Dictionary<EventKind, CanvasItem> events = [];
        foreach (EventKind kind in new[] { EventKind.PhaseStarted, EventKind.PhaseFinished, EventKind.TaskTicked })
        {
            events[kind] = await f.AddEventAsync(kind);
            await f.Engine.SwitchOnAsync(events[kind]);
        }

        CanvasItem card = await f.AddAsync(CanvasItemType.Phases, "App", Phases("""{"text":"Draw"}""", 0));
        await f.ChangeAsync(card, c => c.UpdateText(Phases("""{"text":"Draw","done":true}""", 0), f.Clock.UtcNow)); // all tasks done is not finished
        await f.ChangeAsync(card, c => c.UpdateText(Phases("""{"text":"Draw","done":true}""", 1), f.Clock.UtcNow));
        await f.UntilAsync(events[EventKind.PhaseStarted], 1);
        await f.History.UndoAsync();
        await f.History.RedoAsync();
        await f.ChangeAsync(card, c => c.UpdateText(Phases("""{"text":"Draw","done":true}""", 0), f.Clock.UtcNow)); // going back
        await f.ChangeAsync(card, c => c.UpdateText(Phases("""{"text":"Draw","done":true}""", 3), f.Clock.UtcNow));
        await f.UntilAsync(events[EventKind.PhaseFinished], 2);
        await f.QuietAsync();
        Assert.Equal(["“Build” started"], Texts(EventKind.PhaseStarted));
        Assert.Equal(["3 phases finished", "“Plan” finished"], Texts(EventKind.PhaseFinished).Order(StringComparer.Ordinal));
        Assert.Equal(["“Draw” ticked"], Texts(EventKind.TaskTicked));

        IEnumerable<string> Texts(EventKind kind) => f.Happened(events[kind]).Select(h => h.Text);
        static string Phases(string task, int current) =>
            $$"""{"phases":[{"id":"a","text":"Plan","tasks":[{{task}}]},{"id":"b","text":"Build"},{"id":"c","text":"Launch"}],"current":{{current}},"view":"Auto"}""";
    }

    [Fact]
    public async Task ManyCardsInOneStep_AreOneEvent_AndUndoAndGuestsAreNone()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem added = await f.AddEventAsync(EventKind.CardAdded);
        CanvasItem deleted = await f.AddEventAsync(EventKind.CardDeleted);
        await f.Engine.SwitchOnAsync(added);
        await f.Engine.SwitchOnAsync(deleted);
        await f.Engine.WhenTakenAsync();
        CanvasItem[] cards = [.. Enumerable.Range(0, 1_000).Select(i => CanvasItem.Create(f.Pad.Id, CanvasItemType.Text, $"c{i}", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, f.Clock.UtcNow, "x"))];
        await f.Items.SaveBatchAsync(cards);
        f.History.Record(new CanvasChangeSet("Paste", [], cards, [], []), f.Pad.Id);
        await f.UntilAsync(added, 1);
        await f.History.UndoAsync();
        f.History.ChangedByOthers(f.Pad.Id, [cards[0].Id], [cards[1].Id], "Sara");
        await f.QuietAsync();
        Assert.Equal("1000 cards added", Assert.Single(f.Happened(added)).Text);
        Assert.Empty(f.Happened(deleted));
    }

    [Fact]
    public async Task PrivateCards_GiveTheirTitleOnly()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem chat = CanvasItem.Create(f.Pad.Id, CanvasItemType.Chat, "Talk", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, f.Clock.UtcNow, "{\"messages\":\"hidden\"}");
        (string title, string text) = PadEvents.Of(new CanvasChangeSet("x", [], [chat], [], []), f.Pad.Id, EventKind.CardAdded)!.Value;
        Assert.Equal(("“Talk” added", "Talk"), (title, text));
        Assert.Null(PadEvents.Of(new CanvasChangeSet("x", [], [chat], [], []), Guid.NewGuid(), EventKind.CardAdded));
    }

    [Fact]
    public async Task ATimeOfDay_AndEveryFewMinutes_UseTheOneMinuteHand()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        TimeOnly soon = TimeOnly.FromDateTime(f.Clock.UtcNow.LocalDateTime.AddMinutes(3));
        CanvasItem at = await f.AddEventAsync(EventKind.AtTime, d => d with { At = soon });
        CanvasItem every = await f.AddEventAsync(EventKind.Every, d => d with { Minutes = 10 });
        await f.Engine.SwitchOnAsync(at);
        await f.Engine.SwitchOnAsync(every);
        await f.Engine.WhenTakenAsync();
        await f.Engine.WhenTakenAsync();
        Assert.Equal(1, f.Time.Listeners);
        for (int minute = 0; minute < 25; minute++)
        {
            f.Clock.Advance(TimeSpan.FromMinutes(1));
            f.Time.Tick();
            await f.Engine.WhenTakenAsync();
        }

        Assert.Single(f.Happened(at));
        Assert.Equal(2, f.Happened(every).Count);
        f.Clock.Advance(TimeSpan.FromHours(30)); // the computer slept over the next time: said once
        f.Time.Tick();
        await f.Engine.WhenTakenAsync();
        Assert.Equal(2, f.Happened(at).Count);
        Assert.Equal(3, f.Happened(every).Count);
    }

    [Fact]
    public async Task ATimerAndAReminder_OfThisPadOnly()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem timer = await f.AddEventAsync(EventKind.TimerEnds);
        CanvasItem reminder = await f.AddEventAsync(EventKind.ReminderDue);
        await f.Engine.SwitchOnAsync(timer);
        await f.Engine.SwitchOnAsync(reminder);
        await f.Engine.WhenTakenAsync();
        await f.Engine.WhenTakenAsync();
        ScheduledAlert alert = new(Guid.NewGuid(), f.Pad.Id, CanvasItemType.Timer, "Tea", "Time is up", f.Clock.UtcNow, false, false, "{}");
        f.Time.Alert(alert);
        f.Time.Alert(alert with { BoardId = Guid.NewGuid() });
        f.Time.Alert(alert with { ItemType = CanvasItemType.Reminder, Title = "Call Ahmed" });
        await f.Engine.WhenTakenAsync();
        Assert.Equal("“Tea” ended", Assert.Single(f.Happened(timer)).Text);
        Assert.Equal("“Call Ahmed” is due", Assert.Single(f.Happened(reminder)).Text);
    }

    [Fact]
    public async Task ANewFile_IsNoticedWhenItIsFullyWritten()
    {
        using var folder = new TempFolder();
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem card = await f.AddEventAsync(EventKind.FileNew, d => d with { Folder = folder.Path, Filter = "pdf" });
        CanvasItem changed = await f.AddEventAsync(EventKind.FileChanged, d => d with { Folder = folder.Path });
        File.WriteAllText(System.IO.Path.Combine(folder.Path, "old.txt"), "1");
        await f.Engine.SwitchOnAsync(card);
        await f.Engine.SwitchOnAsync(changed);
        await Eventually.TrueAsync(() => f.Engine.Watching == 2);
        await Task.Delay(300);

        string part = System.IO.Path.Combine(folder.Path, "report.pdf.crdownload");
        await using (FileStream writing = File.Create(part))
        {
            await writing.WriteAsync(new byte[10]);
        }

        string open = System.IO.Path.Combine(folder.Path, "slow.pdf");
        await using (FileStream writing = File.Create(open))
        {
            await writing.WriteAsync(new byte[10]);
            await writing.FlushAsync();
            await Task.Delay(600);
            Assert.Empty(f.Happened(card)); // a program still writes to it
        }

        await f.UntilAsync(card, 1);
        Assert.StartsWith("slow.pdf added to", f.Happened(card)[0].Text);
        File.Move(part, System.IO.Path.Combine(folder.Path, "report.pdf"));
        await f.UntilAsync(card, 2);
        Assert.StartsWith("report.pdf added to", f.Happened(card)[0].Text);
        File.WriteAllText(System.IO.Path.Combine(folder.Path, "note.txt"), "no pdf");
        File.AppendAllText(System.IO.Path.Combine(folder.Path, "old.txt"), "2");
        await f.UntilAsync(changed, 1);
        Assert.StartsWith("old.txt changed in", f.Happened(changed)[0].Text);
        await Task.Delay(400);
        Assert.Equal(2, f.Happened(card).Count);
        Assert.Single(f.Happened(changed)); // new files are not changed ones
    }

    [Fact]
    public async Task FiveThousandFilesAtOnce_AreFewEvents_WithEveryFileCounted()
    {
        using var folder = new TempFolder();
        List<FilesReady> seen = [];
        using var watch = new FolderEvents(folder.Path, string.Empty, true, r => { lock (seen) { seen.Add(r); } }, _ => { }, new FolderEventTiming(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1)));
        await Task.Delay(400);
        Parallel.For(0, 5_000, i => File.WriteAllText(System.IO.Path.Combine(folder.Path, $"{i}.txt"), "x"));
        await Eventually.TrueAsync(() => Count() >= 5_000);
        await Task.Delay(700);
        Assert.Equal(5_000, Count());
        Assert.InRange(seen.Count, 1, 3);
        Assert.All(seen, r => Assert.InRange(r.Names.Count, 1, FolderEvents.MaxNames));

        int Count()
        {
            lock (seen)
            {
                return seen.Sum(r => r.Count);
            }
        }
    }

    [Fact]
    public async Task AFolderThatIsGone_IsSaid_AndTriedAgainByItself()
    {
        using var folder = new TempFolder();
        string gone = System.IO.Path.Combine(folder.Path, "usb");
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem card = await f.AddEventAsync(EventKind.FileNew, d => d with { Folder = gone });
        await f.Engine.SwitchOnAsync(card);
        await Eventually.TrueAsync(() => f.StateOf(card).Problem is not null);
        Directory.CreateDirectory(gone);
        await Eventually.TrueAsync(() => f.StateOf(card).Problem is null);
        File.WriteAllText(System.IO.Path.Combine(gone, "a.txt"), "x");
        await f.UntilAsync(card, 1);
        Directory.Delete(gone, true);
        await Eventually.TrueAsync(() => f.StateOf(card).Problem is not null);
    }

    [Fact]
    public async Task AFolderThatMayNotBeRead_IsSaid()
    {
        using var folder = new TempFolder();
        string closed = Directory.CreateDirectory(System.IO.Path.Combine(folder.Path, "closed")).FullName;
        var info = new DirectoryInfo(closed);
        var rule = new System.Security.AccessControl.FileSystemAccessRule(Environment.UserName, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        System.Security.AccessControl.DirectorySecurity access = info.GetAccessControl();
        access.AddAccessRule(rule);
        info.SetAccessControl(access);
        try
        {
            string? problem = null;
            using var watch = new FolderEvents(closed, string.Empty, true, _ => { }, p => problem = p);
            await Eventually.TrueAsync(() => problem is not null);
            Assert.Contains("folder", problem, StringComparison.Ordinal);
        }
        finally
        {
            access.RemoveAccessRule(rule);
            info.SetAccessControl(access);
        }
    }

    [Theory]
    [InlineData("", "a.txt", true)]
    [InlineData("pdf", "A.PDF", true)]
    [InlineData(".pdf; .docx", "a.docx", true)]
    [InlineData("report*", "report 1.txt", true)]
    [InlineData("invoice", "my invoice 3.pdf", true)]
    [InlineData("*.pdf", "a.pdf.crdownload", false)]
    [InlineData("", "~$a.docx", false)]
    [InlineData("pdf", "a.txt", false)]
    public void ANameFilter(string filter, string name, bool counts) => Assert.Equal(counts, FolderEvents.Matches(name, FolderEvents.Patterns(filter)));

    [Fact]
    public async Task ACommitAndABranch_AreNoticed_AndAStepBackIsNot()
    {
        using var git = new GitSandbox();
        git.Commit("a.txt", "1", "First");
        await using AutomationFixture f = await AutomationFixture.CreateAsync((_, p) => p with { Git = git.Repository });
        CanvasItem commit = await f.AddEventAsync(EventKind.Commit, d => d with { Folder = git.Path });
        CanvasItem branch = await f.AddEventAsync(EventKind.BranchChanged, d => d with { Folder = git.Path });
        await f.Engine.SwitchOnAsync(commit);
        await f.Engine.SwitchOnAsync(branch);
        await Eventually.TrueAsync(() => f.Engine.Watching == 1); // one repository, one watcher
        for (int i = 0; f.Happened(commit).Count == 0 && i < 15; i++)
        {
            git.Commit("a.txt", $"first {i}", $"Ready {i}"); // the first look at the repository takes as long as this computer needs
            await Task.Delay(1_500);
        }

        await Task.Delay(1_500);
        int ready = f.Happened(commit).Count;
        git.Commit("a.txt", "2", "Second: fix the door");
        await f.UntilAsync(commit, ready + 1);
        Assert.EndsWith("Second: fix the door", f.Happened(commit)[0].Text);
        git.Git("reset", "--hard", "HEAD~1");
        await Task.Delay(3_500);
        Assert.Equal(ready + 1, f.Happened(commit).Count);
        git.Git("switch", "-c", "feature");
        await f.UntilAsync(branch, 1);
        Assert.EndsWith("is on feature", f.Happened(branch)[0].Text);
        Assert.Equal(ready + 1, f.Happened(commit).Count);
    }

    [Fact]
    public async Task WhatIdrakReports_IsAskedForOnlyWhileACardWantsIt()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        Assert.Null(f.Models.Kinds);
        CanvasItem memory = await f.AddEventAsync(EventKind.MemoryRecovered);
        CanvasItem client = await f.AddEventAsync(EventKind.McpConnected);
        await f.Engine.SwitchOnAsync(memory);
        await Eventually.TrueAsync(() => f.Models.Kinds is { Count: 1 });
        await f.Engine.SwitchOnAsync(client);
        await Eventually.TrueAsync(() => f.Models.Kinds is { Count: 2 });
        f.Models.Report(EventKind.McpConnected, "MCP client connected: claude-code");
        await f.UntilAsync(client, 1);
        Assert.Empty(f.Happened(memory));
        f.Engine.SwitchOff(memory.Id);
        f.Engine.SwitchOff(client.Id);
        await Eventually.TrueAsync(() => f.Models.Kinds is null && f.Engine.Watching == 0);
    }

    [Fact]
    public async Task AHundredEventCards_ShareWatchers_AndAllLightUp()
    {
        using var folder = new TempFolder();
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        List<CanvasItem> cards = [];
        for (int i = 0; i < 100; i++)
        {
            EventKind kind = i % 2 == 0 ? EventKind.FileNew : EventKind.CardAdded;
            cards.Add(await f.AddEventAsync(kind, d => d with { Folder = folder.Path }));
            await f.Engine.SwitchOnAsync(cards[^1]);
        }

        await Eventually.TrueAsync(() => f.Engine.Watching == 1);
        await Task.Delay(300);
        await f.AddAsync(CanvasItemType.Text, "New", "x");
        File.WriteAllText(System.IO.Path.Combine(folder.Path, "a.txt"), "x");
        await Eventually.TrueAsync(() => cards.All(c => f.Happened(c).Count == 1));
    }

    [Fact]
    public async Task ClosingThePadOrDeletingIt_EndsTheWatchers_UnlessAHookWorksOn()
    {
        using var folder = new TempFolder();
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem card = await f.AddEventAsync(EventKind.FileNew, d => d with { Folder = folder.Path });
        await f.Engine.SwitchOnAsync(card);
        await Eventually.TrueAsync(() => f.Engine.Watching == 1);
        f.Engine.SetOpenPads([]);
        await Eventually.TrueAsync(() => f.Engine.Watching == 0);
        CanvasItem hook = await f.AddHookAsync();
        await f.ChainAsync(card, hook);
        await Eventually.TrueAsync(() => f.Engine.Watching == 1); // the hook works while the pad is closed
        f.Engine.ForgetPad(f.Pad.Id);
        await Eventually.TrueAsync(() => f.Engine.Watching == 0);
        Assert.False(f.StateOf(card).IsOn);
    }

    [Fact]
    public async Task ClosingTheApp_EndsTheWatchers_AndTheNextStartGoesOn()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        CanvasItem card = await f.AddEventAsync(EventKind.TimerEnds);
        await f.Engine.SwitchOnAsync(card);
        await Eventually.TrueAsync(() => f.Time.Listeners == 1);
        await f.Engine.DisposeAsync();
        Assert.Equal(0, f.Time.Listeners);
        await using AutomationEngine next = f.NewEngine();
        await next.StartAsync();
        next.SetOpenPads([f.Pad.Id]);
        await Eventually.TrueAsync(() => f.Time.Listeners == 1);
        Assert.True(next.StateOf(card.Id, card.BoardId, card.TextContent).IsOn);
    }
}
