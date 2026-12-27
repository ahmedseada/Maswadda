using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Git;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Automation.CardHookCardTests;

namespace Maswadda.Tests.Automation;

/// <summary>The choices of the "When…" window: lists, settings, cards of the pad, and how fast they are; on a desktop nobody sees.</summary>
public sealed class CardHookWindowTests(ITestOutputHelper output)
{
    private const string Two = "[ ] One\n[ ] Two";

    [Fact]
    public void TheEntry_IsInTheMenuOfTheCard_OfTheTask_AndInThePalette() => Run(async f =>
    {
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Two));
        for (int i = 0; i < 2; i++) // without a hook, and with one
        {
            Assert.NotNull(Menu(f, list));
            Assert.Single(f.Hooks.GetRowActions(list, list.Rows[1]));
            ActionDescriptor found = Assert.Single(list.GetActions(f.Pads.Board.CreateActionContext(), ActionPlacement.CommandPalette), a => a.Id.StartsWith("card.when", StringComparison.Ordinal));
            Assert.Equal(("When…", false), (found.Label, found.HasChildren)); // the palette leaves out what opens a submenu
            using CardHookViewModel editor = Open(f, found);
            Assert.False(editor.IsChosen);
            await list.SaveHookAsync((CardHookTests.Hook(EventKind.CardChanged, HookAction.Notify) with { Row = "Two" }).Ready());
        }
    });

    [Fact]
    public void EachEventAndAction_ShowsItsOwnSettings_AndTheSentenceSaysThem() => Run(async f =>
    {
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Two));
        CanvasItemViewModel notes = await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "Notes", "x"));
        using CardHookViewModel editor = Open(f, Assert.Single(f.Hooks.GetRowActions(list, list.Rows[1])));
        Assert.Equal(["This Task", "This List", "Other Cards on This Pad", "Time", "Files", "Git and Repositories", "Agents", "Idrak and MCP"], Headings(editor.EventPicker));

        await PickAsync(editor.EventPicker, "every.own");
        await PickAsync(editor.ActionPicker, "tick");
        Assert.Equal("When it is time again, every 1 hour, tick this task", editor.Sentence);
        await ChooseAsync(editor.WhenParts[0], "when.every.10");
        await ChooseAsync(editor.CheckParts[0], "when.wait.5");
        Assert.Equal("When it is time again, every 10 minutes, tick this task, after 5 minutes", editor.Sentence);
        await ChooseAsync(editor.CheckParts[0], "when.if.none");
        Assert.False(editor.EventCardPicker.IsVisible);
        Assert.Equal(["own", "wholecard", "linked", $"{notes.Id:N}"], await CardsAsync(editor.TargetPicker));

        await PickAsync(editor.EventPicker, "attime.own");
        await ChooseAsync(editor.WhenParts[0], "when.at.17");
        await PickAsync(editor.ActionPicker, "colour");
        await PickAsync(editor.TargetPicker, $"{notes.Id:N}");
        await ChooseAsync(editor.ThenParts[0], "when.colour.blue");
        Assert.Equal("When the time is 17:00, colour “Notes”", editor.Sentence);
        Assert.Equal("#DBEAFE", editor.Hook.Do.Colour);

        await PickAsync(editor.EventPicker, "cardchanged.pad");
        Assert.True(editor.EventCardPicker.IsVisible);
        await PickAsync(editor.EventCardPicker, $"{notes.Id:N}");
        await PickAsync(editor.ActionPicker, "untickall");
        Assert.Equal("When “Notes” is changed, untick all tasks of this list", editor.Sentence);
        await PickAsync(editor.EventCardPicker, "any");
        Assert.Equal("When another card is changed, untick all tasks of this list", editor.Sentence);

        await PickAsync(editor.EventPicker, "agentfinished.pad");
        await ChooseAsync(editor.WhenParts[0], "when.end.notwell");
        await PickAsync(editor.ActionPicker, "move");
        Assert.Equal("When an agent finishes with a failure or a stop on this pad, bring the linked card here", editor.Sentence);
        await editor.LinksReading;
        Assert.Equal("Draw a line from this card to another one.", editor.Note);

        await PickAsync(editor.EventPicker, "filechanged.own");
        Assert.Equal("Choose the folder.", editor.Note);
        Assert.False(editor.CanSwitch);
        await ChooseAsync(editor.WhenParts[2], "when.filter.pdf");
        Assert.Equal("*.pdf", editor.Hook.When.Filter);

        await PickAsync(editor.EventPicker, "commit.own");
        Assert.Equal("this pad's project", editor.WhenParts[1].Text);
        Assert.True(editor.CanSwitch);
        Assert.Equal(editor.Hook, Assert.Single(list.Hooks));
        Assert.Contains("mcpconnected.own", Ids(editor.EventPicker));
    }, git: true);

    [Fact]
    public void AnotherEvent_NeverStartsAskingAService_NorTicksMore_ByItself() => Run(async f =>
    {
        CanvasItemViewModel list = await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Two));
        using CardHookViewModel editor = Open(f, Menu(f, list)!);
        await PickAsync(editor.EventPicker, "agentfinished.own");
        await PickAsync(editor.ActionPicker, "tickworked");
        await RunAsync(editor.ToggleSwitchCommand);
        await PickAsync(editor.EventPicker, "every.own");
        Assert.Equal((HookAction.TickAll, false), (editor.Hook.Do.Action, editor.IsOn));
        Assert.DoesNotContain("tickworked", Ids(editor.ActionPicker));

        await RunAsync(editor.ToggleSwitchCommand);
        await PickAsync(editor.EventPicker, "attime.own");
        Assert.True(editor.IsOn); // the user's own change keeps it on
        await PickAsync(editor.EventPicker, "newissue.own");
        Assert.Equal((false, false, "Choose the repository."), (editor.IsOn, editor.CanSwitch, editor.Note));
    }, repositories: true);

    [Fact]
    public void ModelChoices_AreThere_ButNotForPrivateCards() => Run(async f =>
    {
        CanvasItemViewModel notes = await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "Notes", "x"));
        CanvasItemViewModel secret = await ShownAsync(f, await f.AddAsync(CanvasItemType.Secret, "Bank", null));
        using CardHookViewModel open = Open(f, Menu(f, notes)!), hidden = Open(f, Menu(f, secret)!);
        foreach (CardHookViewModel editor in new[] { open, hidden })
        {
            await PickAsync(editor.EventPicker, "cardchanged.pad");
            await PickAsync(editor.ActionPicker, "notify");
        }

        Assert.Equal(["With Your Model"], Headings(open.ActionPicker));
        Assert.Contains(open.CheckParts[0].Choices!, c => c.Id == "when.if.ask");
        Assert.Empty(Headings(hidden.ActionPicker));
        Assert.DoesNotContain(hidden.CheckParts[0].Choices!, c => c.Id == "when.if.ask");

        await f.Pads.Settings.SaveAsync(f.Pads.Settings.Current with { EnableAiFeatures = false });
        Assert.DoesNotContain("summarize", Ids(open.ActionPicker)); // shown, but AI is off
        await f.Pads.Settings.SaveAsync(f.Pads.Settings.Current with { EnableAiFeatures = true });

        // A private card can be watched, but not for a model.
        Assert.Contains($"{secret.Id:N}", await CardsAsync(open.EventCardPicker));
        await PickAsync(open.ActionPicker, "summarize");
        Assert.DoesNotContain($"{secret.Id:N}", await CardsAsync(open.EventCardPicker));
        Assert.Equal("When another card is changed, summarize it into this card", open.Sentence);
        Assert.StartsWith("What happens to private cards is left out", open.Note, StringComparison.Ordinal);
        await PickAsync(open.ActionPicker, "notify");
        await PickAsync(open.EventCardPicker, $"{secret.Id:N}");
        Assert.Empty(Headings(open.ActionPicker));
        Assert.DoesNotContain(open.CheckParts[0].Choices!, c => c.Id == "when.if.ask");
    });

    [Fact]
    public void Typing_FindsRows_UnderTheirHeadings()
    {
        PickRow[] rows = [PickRow.Heading("Files"), Row("A file is added"), Row("A file is changed"), PickRow.Heading("Time"), Row("A timer ends")];
        Assert.Equal(["Files", "A file is added"], HookPickerViewModel.Found(rows, "ADDED file").Select(r => r.Text));
        Assert.Equal(["Time", "A timer ends"], HookPickerViewModel.Found(rows, "time").Select(r => r.Text));
        Assert.Empty(HookPickerViewModel.Found(rows, "nothing like it"));
        Assert.Same(rows, HookPickerViewModel.Found(rows, " "));

        static PickRow Row(string text) => new(text, text, () => Task.CompletedTask);
    }

    [Fact]
    public void TheWindow_IsDrawn_InLight() => Run(f => DrawAsync(f, "Light"));

    [Fact]
    public void TheWindow_IsDrawn_InDark() => Run(f => DrawAsync(f, "Dark"));

    private static async Task DrawAsync(AutomationFixture f, string theme)
    {
        System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", "[ ] Write the page\n[ ] Test it"));
        CanvasItemViewModel notes = await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "Notes", "x"));
        CardHookViewModel task = Open(f, f.Hooks.GetRowActions(list, list.Rows[1]).Single());
        await PickAsync(task.EventPicker, "attime.own");
        await PickAsync(task.ActionPicker, "untick");
        await SaveAsync(task, $"window-task-{theme}");

        CardHookViewModel text = Open(f, Menu(f, notes)!);
        await PickAsync(text.EventPicker, "taskticked.pad");
        await PickAsync(text.EventCardPicker, $"{list.Id:N}");
        await PickAsync(text.ActionPicker, "addline");
        await SaveAsync(text, $"window-text-{theme}");

        CardHook file = CardHookTests.Hook(EventKind.FileNew, HookAction.Summarize, d => d with { Folder = @"C:\Invoices", Filter = "*.pdf" });
        await SaveAsync(new CardHookViewModel(notes, file with { Do = file.Do with { Check = HookCheck.Contains, CheckText = "invoice" } }), $"window-file-{theme}");

        CardHookViewModel arabic = new(await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "ملاحظات الإصدار", "نص")), CardHookTests.Hook(EventKind.CardAdded, HookAction.Notify) with { Do = new HookElementData { Action = HookAction.Notify, Message = "أضيفت بطاقة جديدة" } });
        await SaveAsync(arabic, $"window-arabic-{theme}");
        foreach ((string name, Func<CardHookViewModel, HookPickerViewModel> picker, string search) in new (string, Func<CardHookViewModel, HookPickerViewModel>, string)[]
                 { ("events", e => e.EventPicker, ""), ("actions", e => e.ActionPicker, ""), ("search", e => e.EventPicker, "issue") })
        {
            CardHookViewModel editor = new(notes, CardHookViewModel.New(notes, null)!);
            var window = new CardHookWindow(editor);
            window.Show();
            picker(editor).IsOpen = true;
            picker(editor).Search = search;
            await HiddenDesktop.SettleAsync();
            var control = (HookPicker)window.FindName(name == "actions" ? "ActionPicker" : "EventPicker");
            var sheet = (FrameworkElement)((Popup)control.FindName("List")).Child;
            Assert.True(sheet.ActualHeight > 60);
            CardPictures.Save(sheet, $"list-{name}-{theme}", scale: 1.5);
            window.Close();
        }
    }

    [Fact]
    [RunsAlone]
    public void OpeningTheWindowAndItsLists_DoesNotHoldUpTheWindow_AlsoWithThousandsOfCards() => Run(async f =>
    {
        CanvasItemViewModel notes = await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "Notes", "x"));
        for (int i = 0; i < 5_000; i++)
        {
            await f.Items.SaveAsync(CanvasItem.Create(f.Pad.Id, CanvasItemType.Text, $"Card {i:0000}", CanvasRect.Create(0, 0, 200, 120), StorageMode.Inline, DateTimeOffset.UtcNow, $"Text {i}"));
        }

        TimeSpan other = await UiPause.LongestAsync(async () =>
        {
            var any = new Window { Style = (Style)System.Windows.Application.Current.FindResource("ThemedWindowStyle"), Width = 300, Height = 200, Content = new TextBox() };
            any.Show();
            await HiddenDesktop.SettleAsync();
            any.Close();
        });
        TimeSpan first = (await OpenAsync()).Pause; // it also loads the parts of the window
        (CardHookViewModel editor, CardHookWindow window, TimeSpan pause, TimeSpan took) = await OpenAsync();
        await PickAsync(editor.EventPicker, "cardchanged.pad");
        await PickAsync(editor.ActionPicker, "addline");
        await HiddenDesktop.SettleAsync();
        TimeSpan firstList = await ListAsync(editor.EventPicker), events = await ListAsync(editor.EventPicker), cards = await ListAsync(editor.TargetPicker), again = await ListAsync(editor.TargetPicker);
        editor.TargetPicker.IsOpen = true;
        Assert.True(editor.TargetPicker.IsLoading); // the skeleton is asked for, and what is known already is there
        Assert.Equal(2, editor.TargetPicker.Rows.Count);
        await editor.TargetPicker.Reading;
        Assert.Equal(5_003, editor.TargetPicker.Rows.Count);
        TimeSpan typing = await UiPause.LongestAsync(async () =>
        {
            foreach (string typed in new[] { "c", "ca", "card 4", "card 49" })
            {
                editor.TargetPicker.Search = typed;
                await HiddenDesktop.SettleAsync();
            }
        });
        output.WriteLine($"PAUSE any first window {other.TotalMilliseconds:F0} ms; opening the window {pause.TotalMilliseconds:F0} ms, the first time {first.TotalMilliseconds:F0} ms (shown after {took.TotalMilliseconds:F0} ms); the list of events {events.TotalMilliseconds:F0} ms, the first time {firstList.TotalMilliseconds:F0} ms; the list of 5,000 cards {cards.TotalMilliseconds:F0} ms, again {again.TotalMilliseconds:F0} ms; typing in it {typing.TotalMilliseconds:F0} ms");
        window.Close();
        Assert.All([first, pause, firstList, events, cards, typing], p => Assert.True(p < UiPause.Allowed));

        async Task<(CardHookViewModel Editor, CardHookWindow Window, TimeSpan Pause, TimeSpan Took)> OpenAsync()
        {
            CardHookViewModel? opened = null;
            CardHookWindow? shown = null;
            long start = Stopwatch.GetTimestamp();
            TimeSpan until = TimeSpan.Zero;
            TimeSpan longest = await UiPause.LongestAsync(async () =>
            {
                start = Stopwatch.GetTimestamp();
                opened = Open(f, Menu(f, notes)!);
                shown = new CardHookWindow(opened);
                shown.Show();
                until = Stopwatch.GetElapsedTime(start);
                await HiddenDesktop.SettleAsync();
            });
            return (opened!, shown!, longest, until);
        }

        static async Task<TimeSpan> ListAsync(HookPickerViewModel picker)
        {
            TimeSpan longest = await UiPause.LongestAsync(async () =>
            {
                picker.IsOpen = true;
                await picker.Reading;
                await HiddenDesktop.SettleAsync();
            });
            picker.IsOpen = false;
            await HiddenDesktop.SettleAsync();
            return longest;
        }
    });

    // ---------------------------------------------------------------- helpers

    private static List<string> Headings(HookPickerViewModel picker)
    {
        picker.IsOpen = true;
        List<string> found = [.. picker.Rows.Where(r => r.IsHeading).Select(r => r.Text)];
        picker.IsOpen = false;
        return found;
    }

    private static async Task<List<string>> CardsAsync(HookPickerViewModel picker)
    {
        picker.IsOpen = true;
        await picker.Reading;
        List<string> ids = [.. picker.Rows.Where(r => r.CanChoose).Select(r => r.Id)];
        picker.IsOpen = false;
        return ids;
    }

    private static Task ChooseAsync(SentencePart part, string id) =>
        RunAsync(part.Choices!.SelectMany(c => c.HasChildren ? c.ResolveChildren() : [c]).Single(c => c.Id == id).Command!);

    private void Run(Func<AutomationFixture, Task> test, bool git = false, bool repositories = false, [System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
        OwnProcess.Run(typeof(CardHookWindowTests), name, output, () => WithAsync(test, git, repositories));

    private static async Task WithAsync(Func<AutomationFixture, Task> test, bool git, bool repositories)
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        using GitSandbox? sandbox = git ? new GitSandbox() : null;
        var web = new HandService();
        await using AutomationFixture f = await AutomationFixture.CreateAsync((x, p) =>
        {
            web.Clock = new HandClock(x.Clock);
            return p with { Agents = x.Agents, Git = sandbox?.Repository, Repositories = repositories ? web.NewEvents() : null };
        }, new WindowBus(Dispatcher.CurrentDispatcher));
        f.Pads.Board.AttachHistory(null, f.History);
        f.Pads.Board.CardActionProviders.Add(f.Hooks);
        f.Pads.Board.ListRowActionProviders.Add(f.Hooks);
        await f.Pads.Settings.SaveAsync(f.Pads.Settings.Current with { EnableAiFeatures = true });
        await test(f);
    }
}
