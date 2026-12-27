using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Automation;

/// <summary>"When…" in the menus, its editor and the sign on the card, on a desktop nobody sees.</summary>
public sealed class CardHookCardTests(ITestOutputHelper output)
{
    private const string Tasks = "[ ] Write the page\n[ ] Test it\n  [ ] On a phone\n[x] Plan";

    [Fact]
    public void EveryCardType_OpensTheEditor_AndEveryChoiceIsStoredAsShown() => Run(async f =>
    {
        int with = 0;
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            CanvasItem item = await f.AddAsync(definition.Type, definition.DisplayName, ElementSamples.TextFor(definition.Type) ?? definition.LoadCore(null)?.Save());
            CanvasItemViewModel card = await ShownAsync(f, item);
            ActionDescriptor? entry = Menu(f, card);
            if (definition.Type is CanvasItemType.Event or CanvasItemType.Hook)
            {
                Assert.Null(entry);
                continue;
            }

            Assert.True(entry is { Label: "When…" }, definition.DisplayName);
            using CardHookViewModel editor = Open(f, entry);
            var window = new CardHookWindow(editor);
            window.Show();
            await HiddenDesktop.SettleAsync();
            Assert.Empty(card.Hooks); // looking stores nothing
            foreach (string id in editor.When[1].Choices!.Select(c => c.Id).ToList())
            {
                await ChooseAsync(editor.When[1], id);
                foreach (string action in editor.Then[0].Choices!.Select(c => c.Id).ToList())
                {
                    await ChooseAsync(editor.Then[0], action);
                    Assert.Equal(editor.Hook, Assert.Single(card.Hooks));
                    Assert.False(editor.IsOn);
                }
            }

            window.Close();
            with++;
        }

        output.WriteLine($"{with} card types");
        Assert.True(with > 40);
    });

    [Fact]
    public void ATaskList_IsDefinedSwitchedOnTickedAndUndone_AndTheSignFollows() => Run(async f =>
    {
        AgentRuns runs = f.Agents;
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Tasks));
        Assert.False(list.HasHookSign);
        CardHookViewModel editor = Open(f, Menu(f, list)!);
        Assert.Equal("When an agent finishes well", Words(editor.When));
        Assert.Equal("tick the tasks it worked on", Words(editor.Then));
        Assert.Contains("/exit", editor.Note, StringComparison.Ordinal);
        await RunAsync(editor.ToggleSwitchCommand);
        Assert.True(editor.IsOn);
        Assert.Equal(HookSign.On, list.HookSign);

        await ArmedAsync(f);
        AgentRun run = runs.Begin(f.Pad.Id, "Claude Code", [list.WorkFor(list.Rows[1])]);
        runs.End(run, AgentResult.Good);
        await Eventually(() => list.Rows[1].IsChecked && list.Rows[2].IsChecked);
        Assert.False(list.Rows[0].IsChecked);
        await Eventually(() => editor.Lines.Count == 1);
        Assert.Equal("Ticked 2 tasks of “Release”", editor.Lines[0].Text);
        await f.Pads.Board.UndoAsync();
        Assert.Equal([false, false, false, true], list.Rows.Select(r => r.IsChecked));

        // The menu of a card that has one: off, on, edit, remove.
        List<ActionDescriptor> menu = [.. list.HookMenu];
        Assert.Equal(["When an agent finishes well, tick the tasks it worked on", "Works While the Pad Is Closed", "Edit…", "Remove", "Another…"], menu.Select(a => a.Label));
        Assert.True(menu[0].IsChecked);
        await RunAsync(menu[1].Command!);
        Assert.False(list.Hooks[0].Do.WorksWhileClosed); // on by default, as on a Hook card
        Assert.Equal(HookSign.On, list.HookSign); // the user's own change keeps it on
        await RunAsync(list.HookMenu.First().Command!);
        Assert.Equal(HookSign.Off, list.HookSign);
        await RunAsync(list.HookMenu.Single(a => a.Label == "Remove").Command!);
        Assert.False(list.HasHookSign);
        Assert.Empty(list.Hooks);
        editor.Dispose();
    });

    [Fact]
    public void OneTask_HasItsOwnEntry_WithoutAnIcon_AndRemembersOnlyWhatThePromptStillHolds() => Run(async f =>
    {
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Tasks));
        ActionDescriptor entry = Assert.Single(f.Hooks.GetRowActions(list, list.Rows[1]));
        Assert.Equal(("When…", null), (entry.Label, entry.IconKey));
        using CardHookViewModel editor = Open(f, entry);
        Assert.Equal(("Test it", "tick this task"), (editor.On, Words(editor.Then)));
        await RunAsync(editor.ToggleSwitchCommand);
        Assert.Equal("Test it", Assert.Single(list.Hooks).Row);
        Assert.Equal("When", Assert.Single(f.Hooks.GetRowActions(list, list.Rows[1])).Label);
        Assert.Equal("When…", Assert.Single(f.Hooks.GetRowActions(list, list.Rows[0])).Label);

        string prompt = App.ClaudeCode.CardPrompt.Build([list]).Text.Replace("[ ] Write the page", "[ ] Write another page", StringComparison.Ordinal);
        AgentWork work = Assert.Single(App.ClaudeCode.SendToClaudeCodeHost.WorkIn(prompt, [list]));
        Assert.Equal(["Test it", "On a phone"], work.Tasks.Select(t => t.Text));
        work = Assert.Single(App.ClaudeCode.SendToClaudeCodeHost.WorkIn(App.ClaudeCode.CardPrompt.BuildForTask(list, list.Rows[2])!.Text, [list], list.Rows[2]));
        Assert.Equal(["On a phone"], work.Tasks.Select(t => t.Text));
    });

    [Fact]
    public void AGuest_SeesNoEntry_AndCanNeitherStoreNorSwitchOne() => Run(async f =>
    {
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Tasks));
        CardHook hook = CardHookViewModel.Suggest(list, null)!;
        await list.SaveHookAsync(hook.Ready());
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Pads.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.Null(Menu(f, list));
        Assert.Empty(f.Hooks.GetRowActions(list, list.Rows[0]));
        Assert.Empty(list.HookMenu);
        await list.SwitchHookAsync(list.Hooks[0], on: true);
        await list.SaveHookAsync((hook with { Id = Guid.NewGuid() }).Ready());
        await list.RemoveHookAsync(list.Hooks[0]);
        Assert.Single(list.Hooks);
        Assert.Equal(0, f.Engine.Watching);
    });

    [Fact]
    public void TheEditorAndTheSign_AreDrawn_InLight() => Run(f => DrawAsync(f, "Light"));

    [Fact]
    public void TheEditorAndTheSign_AreDrawn_InDark() => Run(f => DrawAsync(f, "Dark"));

    private static async Task DrawAsync(AutomationFixture f, string theme)
    {
        System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "Release", Tasks), 320, 190);
        CanvasItemViewModel reminder = await ShownAsync(f, await f.AddAsync(CanvasItemType.Reminder, "Nightly build", null), 320, 190);
        CanvasItem code = await f.AddAsync(CanvasItemType.Code, "Build", "dotnet build src/Shop -c Release");
        await f.ConnectAsync(reminder.Model, code);

        CardHookViewModel onList = Open(f, Menu(f, list)!);
        await RunAsync(onList.ToggleSwitchCommand);
        await ArmedAsync(f);
        AgentRun run = f.Agents.Begin(f.Pad.Id, "Claude Code", [list.WorkFor(list.Rows[1])]);
        f.Agents.End(run, AgentResult.Good);
        await Eventually(() => onList.Lines.Count == 1);
        await SaveAsync(onList, $"when-tasklist-{theme}");

        CardHookViewModel onReminder = Open(f, Menu(f, reminder)!);
        Assert.Equal("run the linked card", Words(onReminder.Then));
        await RunAsync(onReminder.ToggleSwitchCommand);
        await Eventually(() => onReminder.IsAsking && reminder.HookSign == HookSign.Asks);
        await SaveAsync(onReminder, $"when-reminder-{theme}");

        CanvasItemViewModel off = await ShownAsync(f, await f.AddAsync(CanvasItemType.Text, "Notes", "Off for now"), 240, 190);
        await off.SaveHookAsync(CardHookViewModel.Suggest(off, null)!.Ready());
        Assert.Equal(HookSign.Off, off.HookSign);
        Border drawn = await SmallPicture.DrawAsync("when-signs", theme, list, reminder, off);
        Assert.Equal(3, SmallPicture.In<Button>(drawn).Count(b => b is { Name: "PART_HookSign", Visibility: Visibility.Visible }));
    }

    [Fact]
    public void AnArabicList_KeepsItsDirection_InTheEditorAndOnTheCard() => Run(async f =>
    {
        var list = (TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, "مهام الإصدار", "[ ] اكتب الصفحة\n[ ] اختبر الصفحة\n[x] الخطة"), 320, 190);
        CardHookViewModel editor = Open(f, Assert.Single(f.Hooks.GetRowActions(list, list.Rows[1])));
        await RunAsync(editor.ToggleSwitchCommand);
        var window = new CardHookWindow(editor);
        Assert.Equal(FlowDirection.RightToLeft, ((TextBlock)window.FindName("OnText")).FlowDirection);
        window.Close();
        await SaveAsync(Open(f, list.HookMenu.Single(a => a.Label == "Edit…")), "when-arabic-Light");
        await SmallPicture.DrawAsync("when-signs-arabic", "Light", list);
    });

    [Fact]
    [RunsAlone]
    public void TheEndOfARun_DoesNotHoldUpTheWindow() => Run(async f =>
    {
        List<TaskListElementViewModel> lists = [];
        var panel = new WrapPanel { Width = 1600 };
        for (int i = 0; i < 60; i++)
        {
            lists.Add((TaskListElementViewModel)await ShownAsync(f, await f.AddAsync(CanvasItemType.TaskList, $"List {i}", string.Join('\n', Enumerable.Range(0, 10).Select(n => $"[ ] Task {n}")))));
            await lists[i].SwitchHookAsync(CardHookViewModel.Suggest(lists[i], null)!.Ready(), on: true);
            panel.Children.Add(ElementScreen.Host(new ElementChrome { DataContext = lists[i], Width = 260, Height = 140 }));
        }

        var window = new Window { Content = panel, Width = 1600, Height = 1000 };
        window.Show();
        await HiddenDesktop.SettleAsync();
        CardHookViewModel editor = Open(f, lists[0].HookMenu.Single(a => a.Label == "Edit…"));
        CardHookWindow? shown = null;
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            shown = new CardHookWindow(editor);
            shown.Show();
            await HiddenDesktop.SettleAsync();
        });
        // A list that changes is drawn again by the pad, hook or not; the hook must not add to that.
        await ArmedAsync(f);
        TimeSpan warm = await EndAsync(lists[0]), ending = TimeSpan.Zero, plain = TimeSpan.Zero;
        for (int i = 1; i < 11; i++)
        {
            TimeSpan took = await EndAsync(lists[i]);
            ending = took > ending ? took : ending;
            TaskListElementViewModel other = lists[i + 20];
            took = await UiPause.LongestAsync(async () =>
            {
                await Task.Run(() => f.ChangeAsync(other.Model, c => c.UpdateText(c.TextContent!.Replace("[ ]", "[x]", StringComparison.Ordinal), DateTimeOffset.UtcNow)));
                await Eventually(() => other.Rows.All(r => r.IsChecked));
                await Task.Delay(300);
            });
            plain = took > plain ? took : plain;
        }

        output.WriteLine($"PAUSE opening the editor {opening.TotalMilliseconds:F0} ms; a run ends and ticks 10 tasks beside 60 lists on the screen {ending.TotalMilliseconds:F0} ms (first one {warm.TotalMilliseconds:F0}); the same change without a hook {plain.TotalMilliseconds:F0} ms");
        shown!.Close();
        window.Close();
        Assert.True(ending < UiPause.Allowed && opening < UiPause.Allowed);

        Task<TimeSpan> EndAsync(TaskListElementViewModel list) => UiPause.LongestAsync(async () =>
        {
            f.Agents.End(f.Agents.Begin(f.Pad.Id, "Claude Code", [list.WorkFor()]), AgentResult.Good);
            await Eventually(() => list.Rows.All(r => r.IsChecked));
            await Task.Delay(300);
        });
    });

    // ---------------------------------------------------------------- helpers

    private void Run(Func<AutomationFixture, Task> test, [System.Runtime.CompilerServices.CallerMemberName] string name = "") => OwnProcess.Run(typeof(CardHookCardTests), name, output, async () =>
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        await using AutomationFixture f = await AutomationFixture.CreateAsync((x, p) => p with { Agents = x.Agents }, new WindowBus(Dispatcher.CurrentDispatcher));
        f.Pads.Board.AttachHistory(null, f.History);
        f.Pads.Board.CardActionProviders.Add(f.Hooks);
        f.Pads.Board.ListRowActionProviders.Add(f.Hooks);
        await test(f);
    });

    private static async Task ArmedAsync(AutomationFixture f)
    {
        await f.Engine.WhenTakenAsync();
        await f.Engine.WhenTakenAsync();
    }

    private static ActionDescriptor? Menu(AutomationFixture f, CanvasItemViewModel card) =>
        card.GetActions(f.Pads.Board.CreateActionContext(), ActionPlacement.ContextMenu).SingleOrDefault(a => a.Id == "card.when");

    private static CardHookViewModel Open(AutomationFixture f, ActionDescriptor entry)
    {
        CardHookViewModel? opened = null;
        f.Hooks.Show = hook => opened = hook;
        entry.Command!.Execute(null);
        return opened!;
    }

    private static string Words(IEnumerable<SentencePart> parts) => string.Join(' ', parts.Select(p => p.Text));

    private static Task ChooseAsync(SentencePart part, string id) => RunAsync(part.Choices!.Single(c => c.Id == id).Command!);

    private static Task RunAsync(System.Windows.Input.ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync(null);

    private static async Task SaveAsync(CardHookViewModel editor, string name)
    {
        var window = new CardHookWindow(editor);
        window.Show();
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(window, name, scale: 1.5);
        window.Close();
    }

    private static async Task<CanvasItemViewModel> ShownAsync(AutomationFixture f, CanvasItem item, double width = 260, double height = 140)
    {
        CanvasItemViewModel? card = f.Pads.Board.Items.FirstOrDefault(i => i.Id == item.Id);
        if (card is null)
        {
            f.Pads.Board.ApplyChangeToView(new CanvasChangeSet("Add", [], [item], [], []));
            await Eventually(() => (card = f.Pads.Board.Items.FirstOrDefault(i => i.Id == item.Id)) is not null);
        }

        card!.UpdateSizeFromResize(width, height, f.Clock.UtcNow);
        return card;
    }

    private static async Task Eventually(Func<bool> until)
    {
        for (int i = 0; !until(); i++)
        {
            Assert.True(i < 500, "it did not happen in time");
            await Task.Delay(20);
        }
    }
}
