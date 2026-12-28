using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Phases;

/// <summary>The Phases card on a pad: real keys on a desktop that is never shown, moving on, days, both views, undo, speed and pictures.</summary>
[Collection(PauseTests.Name)]
public sealed class PhasesCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Sample = "[done] Plan (2026-12-01 to 2026-12-10)\n   [x] Ask the users\n   [x] Write the plan\nDesign (2026-12-08 to 2026-12-19)\n   [x] Draw the screens\n   [x] Choose the colours\n   [ ] Show it to the team\n   [ ] Settle the last questions\nBuild (2026-12-20 to 2027-01-20)\n   [ ] Server\n   [ ] Screens\n   [ ] Import\nTest\n   [ ] On three computers\nLaunch";

    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _h.Clock.UtcNow = new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void ANewCard_IsOneHint_AndIsWrittenWithTheKeyboard() => HiddenDesktop.Run(async () =>
    {
        var card = (PhasesElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Phases, new Point(400, 300), new NewCardTests.NoAnswers()))!;
        Assert.False(card.HasContent);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        Assert.Single(In<TextBox>(chrome), b => b.IsVisible && ElementBehaviors.GetRowEditing(b));
        Assert.Single(In<TextBlock>(chrome), t => t.IsVisible && t.Text == card.RowHint);
        Assert.DoesNotContain(In<ProgressBar>(chrome), b => b.IsVisible);

        await HiddenDesktop.TypeAsync(window, "Plan");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "Build");
        Assert.Equal(["Plan", "Build"], card.Rows.Select(r => r.Text));
        Assert.Equal((true, true), (Row(card, 0).IsCurrent, Row(card, 1).IsShown)); // writing does not move the project
        await HiddenDesktop.PressAsync(window, Key.Down); // to its tasks
        await HiddenDesktop.TypeAsync(window, "server");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "screens");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.PressAsync(window, Key.Back); // the empty line goes
        await HiddenDesktop.PressAsync(window, Key.Up);
        await HiddenDesktop.TypeAsync(window, "!");
        Assert.Equal(["server!", "screens"], card.Tasks.Select(t => t.Text));
        Assert.Equal("0 of 2", Row(card, 1).Count);
        await HiddenDesktop.PressAsync(window, Key.Up); // from the first task to the name
        await HiddenDesktop.TypeAsync(window, "s");
        await card.CommitEditsAsync();
        Assert.Equal("1. [now] Plan\n2. Builds\n   [ ] server!\n   [ ] screens", PhasesElementCore.Load(await StoredAsync(card)).ToPlainText());
        window.Close();
    });

    [Fact]
    public void WhenAllTasksAreDone_TheWayOnIsOffered_AndTheUserGoes() => HiddenDesktop.Run(async () =>
    {
        PhasesElementViewModel card = await AddAsync("Plan\n   [x] a\n   [ ] b\nBuild\n   [ ] c");
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        Button next = In<Button>(chrome).Single(b => b.Command == card.NextCommand);
        Assert.Equal(("Next phase", 0d, false), (next.Content, next.Opacity, card.IsReady));
        await RunAsync(card.ToggleTaskCommand, card.Tasks[1]);
        await HiddenDesktop.SettleAsync();
        Assert.Equal((true, 1d, "2 of 2"), (card.IsReady, next.Opacity, Row(card, 0).Count));
        Assert.True(Row(card, 0).IsCurrent);
        await RunAsync(card.NextCommand);
        Assert.Equal((true, true, "Finish", false), (Row(card, 0).IsDone, Row(card, 1).IsCurrent, card.NextLabel, card.IsReady));
        Assert.Equal("c", Assert.Single(card.Tasks).Text);
        await RunAsync(card.NextCommand);
        await HiddenDesktop.SettleAsync();
        Assert.Contains(In<TextBlock>(chrome), t => t.IsVisible && t.Text == "✓ All phases are done");
        Assert.Equal("50%", card.OverallText); // a task that was left open still counts
        await RunAsync(card.RestartCommand);
        Assert.True(Row(card, 0).IsCurrent);
        window.Close();
    });

    [Fact]
    public async Task EveryChange_IsOneUndoStep_AndClearKeepsTheView()
    {
        PhasesElementViewModel card = await AddAsync(Sample);
        string before = card.ToPlainText();
        PhaseRowViewModel shown = Row(card, 1);
        await RunAsync(card.ToggleTaskCommand, card.Tasks[2]);
        Assert.Equal("3 of 4", shown.Count);
        await UndoneAsync();
        Assert.Equal(("2 of 4", false), (shown.Count, ((PhaseTaskRowViewModel)card.Tasks[2]).IsDone));
        await RunAsync(card.NextCommand);
        await UndoneAsync();
        await RunAsync(card.RemoveRowCommand, card.Tasks[0]);
        await UndoneAsync();
        await RunAsync(card.RemoveRowCommand, card.Rows[0]);
        await UndoneAsync();
        await RunAsync(card.MoveRowCommand, new DropRequest(card.Tasks[2], card.Rows[4], DropPlacement.After)); // onto another phase
        Assert.Equal(("2 of 3", "0 of 1"), (Row(card, 1).Count, Row(card, 4).Count));
        await UndoneAsync();
        await RunAsync(card.MoveRowCommand, new DropRequest(card.Rows[0], card.Rows[2], DropPlacement.Before));
        Assert.Equal("Design", card.Rows[0].Text);
        await UndoneAsync();
        Assert.False(card.MoveRowCommand.CanExecute(new DropRequest(card.Rows[0], card.Tasks[0], DropPlacement.After)));
        Assert.False(card.MoveRowCommand.CanExecute(new DropRequest(card.Tasks[0], card.Rows[1], DropPlacement.After))); // its own phase

        await RunAsync(card.SetViewCommand, PhasesView.List);
        Assert.Equal(PhasesView.List, card.View);
        await RunAsync(card.ClearContentCommand);
        Assert.Contains("5 phases", Assert.Single(_dialogs.Asked).ToString(), StringComparison.Ordinal);
        Assert.Equal("""{"phases":[],"current":0,"view":"List"}""", await StoredAsync(card));
        Assert.False(card.HasContent);

        async Task UndoneAsync()
        {
            Assert.NotEqual(before, card.ToPlainText());
            Assert.True(await _h.Board.UndoAsync());
            Assert.Equal(before, card.ToPlainText());
        }
    }

    [Fact]
    public async Task TheMenus_HaveTheRest()
    {
        PhasesElementViewModel card = await AddAsync(Sample);
        IReadOnlyList<ActionDescriptor> actions = card.GetActions(((IElementHost)_h.Board).CreateActionContext(), ActionPlacement.ContextMenu);
        ActionDescriptor views = actions.Single(a => a.Id == "phases.view");
        Assert.Equal(["Automatic", "Row", "List"], views.Children!.Select(c => c.Label));
        Assert.True(views.Children![0].IsChecked);
        Assert.Contains(actions, a => a.Id == "phases.next" && a.Label == "Next Phase");
        Assert.Contains(actions, a => a.Id == "phases.back");

        Assert.Equal(["Done", "Remove this task"], ListRowActions.For(card, card.Tasks[0]).Select(a => a.Label));
        IReadOnlyList<ActionDescriptor> menu = ListRowActions.For(card, card.Rows[3]);
        Assert.Equal(["Go to this phase", "Dates…", "Remove this phase"], menu.Select(a => a.Label));
        await RunAsync(menu[0].Command!, menu[0].CommandParameter);
        Assert.Equal((true, true, "On three computers"), (Row(card, 3).IsCurrent, Row(card, 2).IsDone, card.Tasks[0].Text));
    }

    [Fact]
    public void Days_AreChosenOnTheCard_AndMidnightMakesAPhaseLate() => HiddenDesktop.Run(async () =>
    {
        PhasesElementViewModel card = await AddAsync("Plan\n   [ ] a\nBuild");
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        PhaseRowViewModel plan = Row(card, 0);
        card.OpenDatesCommand.Execute(plan);
        await HiddenDesktop.SettleAsync();
        System.Windows.Controls.Calendar calendar = In<System.Windows.Controls.Calendar>(chrome).Single();
        Rect inside = calendar.TransformToAncestor(chrome).TransformBounds(new Rect(calendar.RenderSize));
        Assert.True(inside.Right <= chrome.ActualWidth && inside.Bottom <= chrome.ActualHeight, $"the calendar hangs over the card: {inside} in {chrome.RenderSize}");
        calendar.SelectedDate = new DateTime(2026, 12, 10);
        Assert.Equal((new DateOnly(2026, 12, 10), true), (plan.Phase.Start, card.IsEndDay)); // the last day is next
        calendar.SelectedDate = new DateTime(2026, 12, 15);
        await HiddenDesktop.SettleAsync();
        Assert.Contains("\"start\":\"2026-12-10\",\"end\":\"2026-12-15\"", await StoredAsync(card), StringComparison.Ordinal);
        Assert.False(plan.IsLate); // today is its last day
        card.NoDayCommand.Execute(null);
        Assert.Null(plan.Phase.End);
        calendar.SelectedDate = new DateTime(2026, 12, 15);
        card.CloseDatesCommand.Execute(null);
        await HiddenDesktop.SettleAsync();
        Assert.False(card.IsChoosingDates);
        Assert.Empty(In<System.Windows.Controls.Calendar>(chrome));

        _h.Clock.UtcNow = _h.Clock.UtcNow.AddDays(1);
        card.RefreshDay();
        await HiddenDesktop.SettleAsync();
        Assert.True(plan.IsLate);
        TextBlock count = In<TextBlock>(chrome).First(t => t.IsVisible && string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) == "0 of 1 · late");
        Assert.Equal(((SolidColorBrush)window.Resources["WarningBrush"]).Color, ((SolidColorBrush)count.Foreground).Color);
        await RunAsync(card.ToggleTaskCommand, card.Tasks[0]);
        Assert.False(plan.IsLate);
        window.Close();
    });

    [Fact]
    public void AWideCard_IsARow_ANarrowOneAList_UnlessTheUserChose() => HiddenDesktop.Run(async () =>
    {
        PhasesElementViewModel card = await AddAsync(Sample);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        Assert.False(IsList());
        card.UpdateSizeFromResize(240, 400, _h.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        Assert.True(IsList());
        Assert.Equal(["Plan", "Design", "Draw the screens", "Choose the colours", "Show it to the team", "Settle the last questions", "Build", "Test", "Launch"], card.Lines.Select(l => l.Text));
        await RunAsync(card.SetViewCommand, PhasesView.Row);
        await HiddenDesktop.SettleAsync();
        Assert.False(IsList());
        await RunAsync(card.SetViewCommand, PhasesView.List);
        card.UpdateSizeFromResize(600, 400, _h.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        Assert.True(IsList());

        // The name that gets the cursor shows its tasks, and the box stays where the cursor is.
        TextBox build = In<TextBox>(chrome).First(b => b.Text == "Build");
        build.Focus();
        await HiddenDesktop.SettleAsync();
        Assert.True(build.IsKeyboardFocused);
        Assert.Equal(["Plan", "Design", "Build", "Server", "Screens", "Import", "Test", "Launch"], card.Lines.Select(l => l.Text));
        Assert.True(Row(card, 1).IsCurrent);
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.TypeAsync(window, "+");
        Assert.Contains("+", card.Tasks[0].Text, StringComparison.Ordinal);
        window.Close();

        bool IsList() => In<ItemsControl>(chrome).Any(i => i is GradualList list && list.Source == card.Lines);
    });

    [Fact]
    public async Task ArabicWords_TurnTheCard()
    {
        PhasesElementViewModel card = await AddAsync("التخطيط\n   [ ] اسأل العملاء\nالبناء");
        Assert.Equal(FlowDirection.RightToLeft, card.Direction);
        Assert.Equal(FlowDirection.LeftToRight, (await AddAsync(Sample)).Direction);
    }

    [Fact]
    public void ManyPastedLines_AreTasks_AndTooManySaySo() => HiddenDesktop.Run(async () =>
    {
        PhasesElementViewModel card = await AddAsync("Plan\n   [ ] a");
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        TextBox box = In<TextBox>(chrome).First(b => b.Text == "a");
        box.Focus();
        box.CaretIndex = 1;
        Paste(box, "\r\n[x] b\r\n- [ ] c");
        await HiddenDesktop.SettleAsync();
        Assert.Equal(("ab", "c", "0 of 2"), (card.Tasks[0].Text, card.Tasks[1].Text, Row(card, 0).Count));
        Paste(In<TextBox>(chrome).First(b => b.Text == "c"), string.Join('\n', Enumerable.Range(0, 700)));
        await HiddenDesktop.SettleAsync();
        Assert.Equal(PhaseTasks.Max, card.Tasks.Count);
        Assert.Contains(_h.Main.Notifications.Notifications, n => n.Title == "The list is full");
        window.Close();
    });

    /// <summary>20 phases of 50 tasks: opening, ticking, typing, looking at another phase, the other view and undo.</summary>
    [Theory]
    [InlineData(PhasesView.Row, 480, 280)]
    [InlineData(PhasesView.List, 300, 420)]
    [InlineData(PhasesView.Row, 1200, 800)]
    public void ALargeCard_NeverHoldsTheWindow(PhasesView view, double width, double height) => HiddenDesktop.Run(async () =>
    {
        // The first round loads code and fonts that the app has loaded long before; the second one is what every later card takes.
        (Window window, _) = await ShowAsync(await AddAsync(Sample));
        List<(string What, TimeSpan Took)> took = [];
        string phases = JsonSerializer.Serialize(Enumerable.Range(1, 20).Select(p => new
        {
            id = $"p{p}", text = $"Phase number {p}", start = $"2026-12-{p:00}", end = $"2026-12-{p + 5:00}",
            tasks = Enumerable.Range(1, 50).Select(t => new { text = $"Something to do in phase {p}, number {t}", done = t % 3 == 0 })
        }));
        for (int round = 1; round <= 2; round++)
        {
            await RoundAsync(round);
        }

        window.Close();
        Assert.All(took, t => Assert.True(t.Took < UiPause.Allowed, $"{t.What}: {t.Took.TotalMilliseconds:0} ms"));

        async Task RoundAsync(int round)
        {
            PhasesElementViewModel card = await AddAsync($$"""{"phases":{{phases}},"current":7,"view":"{{view}}"}""", width, height);
            ElementChrome chrome = new() { DataContext = card };
            await MeasureAsync("open", async () =>
            {
                window.Content = ElementScreen.Host(chrome);
                await HiddenDesktop.SettleAsync();
            });
            await MeasureAsync("tick", async () =>
            {
                await RunAsync(card.ToggleTaskCommand, card.Tasks[0]);
                await HiddenDesktop.SettleAsync();
            });
            _h.Board.ClearSelection(); // without an app the buttons of a selected card are made again for every change, and not once
            await MeasureAsync("undo", async () =>
            {
                await _h.Board.UndoAsync();
                await HiddenDesktop.SettleAsync();
            });
            In<TextBox>(chrome).First(b => b.DataContext is PhaseTaskRowViewModel).Focus();
            await MeasureAsync("typing", async () => await HiddenDesktop.TypeAsync(window, "typed words"));
            await MeasureAsync("a new task", async () => await HiddenDesktop.PressAsync(window, Key.Enter));
            _h.Board.ClearSelection();
            await MeasureAsync("next phase", async () =>
            {
                await RunAsync(card.NextCommand);
                await HiddenDesktop.SettleAsync();
            });
            await MeasureAsync("another phase", async () =>
            {
                card.ShowCommand.Execute(card.Rows[17]);
                await HiddenDesktop.SettleAsync();
            });
            await MeasureAsync("the other view", async () =>
            {
                card.SetViewCommand.Execute(view == PhasesView.Row ? PhasesView.List : PhasesView.Row);
                await HiddenDesktop.SettleAsync();
            });
            async Task MeasureAsync(string what, Func<Task> work)
            {
                TimeSpan pause = await UiPause.LongestAsync(work);
                took.Add((what, pause));
                output.WriteLine($"{view} {width} x {height}, round {round}, {what}: {pause.TotalMilliseconds:0} ms");
            }
        }
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => ElementScreen.OnUi(async () =>
    {
        _h.Clock.UtcNow = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        const string Arabic = "[done] التخطيط (2026-12-01 to 2026-12-10)\n   [x] سؤال العملاء\nالتصميم (2026-12-11 to 2027-01-04)\n   [x] رسم الشاشات\n   [ ] عرضها على الفريق\nالبناء\n   [ ] الخادم\nالإطلاق";
        const string Open = "[done] Plan\n   [x] Ask the users\nDesign (2026-12-20 to 2027-01-08)\n   [x] Draw the screens\n   [x] Show it to the team\nBuild\n   [ ] Server\nTest\nLaunch (until 2027-02-01)";
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        (string Name, string? Text, double Width, double Height, bool Dates)[] cards =
        [
            ("Empty", null, 520, 280, false),
            ("Ready to go on", Open, 520, 280, false),
            ("Late", Sample, 560, 300, false),
            ("Dates", Open, 520, 280, true),
            ("مشروع", Arabic, 520, 280, false),
            ("All done", "[done] Plan\n   [x] Ask\n[done] Build\n   [x] Server\n[done] Launch", 520, 280, false),
            ("List", Sample, 280, 400, false),
            ("مشروع", Arabic, 280, 330, false),
            ("Empty list", null, 260, 200, false),
            ("Dates", Open, 260, 330, true),
        ];
        var stage = new WrapPanel { Width = 1240 };
        List<PhasesElementViewModel> withDates = [];
        foreach ((string name, string? text, double width, double height, bool dates) in cards)
        {
            PhasesElementViewModel card = await AddAsync(text is null ? new PhasesElementCore().Save() : text, width, height, name);
            if (dates)
            {
                withDates.Add(card);
            }

            stage.Children.Add(new Border { Margin = new Thickness(10), Child = ElementScreen.Host(new ElementChrome { DataContext = card }) });
        }

        withDates.ForEach(c => c.OpenDatesCommand.Execute(c.Rows[1]));
        var all = new Border { Child = stage, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
        all.Measure(new Size(1240, double.PositiveInfinity));
        await ElementScreen.ShowAsync(all, new Size(1240, all.DesiredSize.Height));
        CardPictures.Save(all, $"phases-{theme}", 1.5);
        Assert.Equal(cards.Length, In<ElementChrome>(all).Count());
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void PictureWithTheMenuOpen(string theme) => HiddenDesktop.Run(async () =>
    {
        PhasesElementViewModel card = await AddAsync(Sample);
        (Window window, ElementChrome chrome) = await ShowAsync(card, theme);
        TextBox name = In<TextBox>(chrome).First(b => b.Text == "Build");
        name.Focus();
        await HiddenDesktop.SettleAsync();
        CardPictures.Save((FrameworkElement)window.Content, $"focused-{theme}", 1.5);
        ContextMenu menu = name.ContextMenu!;
        menu.PlacementTarget = name;
        menu.IsOpen = true;
        await HiddenDesktop.SettleAsync();
        Assert.Contains(menu.Items.OfType<MenuItem>(), m => Equals(m.Header, "Go to this phase"));
        CardPictures.Save(menu, $"menu-{theme}", 1.5);
        menu.IsOpen = false;
        window.Close();
    });

    private static PhaseRowViewModel Row(PhasesElementViewModel card, int index) => (PhaseRowViewModel)card.Rows[index];

    private static Task RunAsync(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private static void Paste(TextBox box, string text)
    {
        var args = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, text), isDragDrop: false, DataFormats.UnicodeText);
        box.RaiseEvent(args);
        if (!args.CommandCancelled)
        {
            box.SelectedText = text;
        }
    }

    private async Task<PhasesElementViewModel> AddAsync(string text, double width = 520, double height = 280, string title = "App") =>
        (PhasesElementViewModel)(await _h.Board.CreateElementAtAsync(CanvasItemType.Phases, 0, 0, title: title, textContent: text, size: new Size(width, height), enterEditMode: false))!;

    private async Task<string?> StoredAsync(CanvasItemViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!.TextContent;

    private static async Task<(Window, ElementChrome)> ShowAsync(CanvasItemViewModel card, string theme = "Light")
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources(theme), Content = ElementScreen.Host(chrome), Width = 1300, Height = 900 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static IEnumerable<T> In<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }
}
