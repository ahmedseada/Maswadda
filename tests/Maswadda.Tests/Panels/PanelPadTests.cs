using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Panels;

/// <summary>
/// Panels on the real pad, with a mouse on a desktop that is never shown: dragging, folding, speed and pictures. The pad finds its
/// converters only through an <c>Application</c>, and other tests count on there being none, so each test runs itself in a process of its own.
/// </summary>
[Collection(PauseTests.Name)]
public sealed class PanelPadTests(ITestOutputHelper output)
{
    private const string OwnProcess = "MASWADDA_PANEL_PAD";

    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;

    private BoardViewModel Board => _h.Board;

    [Fact]
    public Task TheMouse_DragsInOutAndAlong_AndFolds() => InOwnProcessAsync(
        nameof(TheMouse_DragsInOutAndAlong_AndFolds),
        () => ACardIsDraggedInAndOut_AtAnyZoom(1),
        () => ACardIsDraggedInAndOut_AtAnyZoom(0.5),
        () => ACardIsDraggedInAndOut_AtAnyZoom(1.6),
        SeveralCards_SomeInside_GoWhereTheMouseIs_AndAPanelStaysOutOfAPanel,
        ADraggedPanel_TakesItsCardsAlong_FreshOnTheScreenAndInOneStep,
        ADoubleClick_WritesANoteInThePanel_AndOpensAFoldedOne,
        Folded_ItIsOneLine_ItsCardsGoOn_AndLinesEndAtIt);

    [Fact]
    public Task With300Cards_AndAPanelOf60_NothingStopsTheWindow() => InOwnProcessAsync(nameof(With300Cards_AndAPanelOf60_NothingStopsTheWindow), APadOf300Cards_WithAPanelOf60);

    [Fact]
    public Task Drawn() => InOwnProcessAsync(nameof(Drawn), () => Pictures("Light"), () => Pictures("Dark"));

    private async Task InOwnProcessAsync(string test, params Func<Task>[] parts)
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) is not null)
        {
            HiddenDesktop.Run(async () =>
            {
                _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
                foreach (Func<Task> part in parts)
                {
                    await StartAsync();
                    await part();
                    await _h.DisposeAsync();
                }
            });
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(PanelPadTests).Assembly.Location, "--filter", $"FullyQualifiedName~{nameof(PanelPadTests)}.{test}", "--logger", "console;verbosity=detailed" })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = "1";
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        output.WriteLine(said);
        Assert.True(process.ExitCode == 0, said + await errors);
    }

    private async Task StartAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
        Board.ApplyViewport(0, 0, 1, persist: false);
        if (Board.IsGridSnapEnabled)
        {
            await Board.SetGridSnapAsync(false);
        }
    }

    private async Task ACardIsDraggedInAndOut_AtAnyZoom(double zoom)
    {
        PanelElementViewModel panel = await PanelAsync("Backend", 300, 100, 260, 220);
        CanvasItemViewModel card = await CardAsync("Server", 40, 80, 180, 90);
        (Window window, SpatialCanvasControl canvas) = await ShowAsync();
        Board.ApplyViewport(10, 20, zoom, persist: false);
        await HiddenDesktop.SettleAsync();
        var mouse = new PadMouse(window);
        var mark = (Border)canvas.FindName("DropPanelBorder")!;

        await mouse.MoveAsync(Screen(50, 90));
        await mouse.DownAsync(Screen(60, 130));
        await mouse.MoveAsync(Screen(330, 240));
        Assert.Equal(Visibility.Visible, mark.Visibility);
        Assert.Equal((Screen(300, 100).X - 3, (260 * zoom) + 6), (Canvas.GetLeft(mark), mark.Width));
        await mouse.UpAsync(Screen(330, 240));
        await StepAsync("Put “Server” in “Backend”");
        Assert.Equal((Visibility.Collapsed, panel), (mark.Visibility, card.Panel));
        Assert.Single(panel.Cards);
        Assert.Equal(panel.Id, PanelRules.PanelOf((await _h.Items.GetByIdAsync(card.Id))!));
        CanvasRect inside = card.Model.Bounds;
        Assert.True(await Board.UndoAsync());
        Assert.Equal((null, 40, 80), (card.Panel, card.X, card.Y));
        Assert.Empty(panel.Cards);
        Assert.True(await Board.RedoAsync());
        Assert.Equal((panel, inside), (card.Panel, card.Model.Bounds));

        // Within the panel it is only moved, and nothing is marked.
        Board.ClearSelection();
        await mouse.DownAsync(Screen(inside.X + 20, inside.Y + 50));
        await mouse.MoveAsync(Screen(inside.X + 30, inside.Y + 70));
        Assert.Equal(Visibility.Collapsed, mark.Visibility);
        await mouse.UpAsync(Screen(inside.X + 30, inside.Y + 70));
        await StepAsync("Move “Server”");
        Assert.Same(panel, card.Panel);

        await mouse.DragAsync(Screen(card.X + 20, card.Y + 50), Screen(100, 300));
        await StepAsync("Take “Server” out of “Backend”");
        Assert.Null(card.Panel);
        Assert.Null(PanelRules.PanelOf((await _h.Items.GetByIdAsync(card.Id))!));
        window.Close();
    }

    private async Task SeveralCards_SomeInside_GoWhereTheMouseIs_AndAPanelStaysOutOfAPanel()
    {
        PanelElementViewModel panel = await PanelAsync("Backend", 400, 60, 400, 300);
        PanelElementViewModel other = await PanelAsync("Other", 40, 400, 200, 120);
        CanvasItemViewModel inside = await CardAsync("In", 420, 130, 160, 80);
        CanvasItemViewModel loose = await CardAsync("Loose", 40, 60, 160, 80);
        Assert.Equal((panel, null), (inside.Panel, loose.Panel)); // a card made on a panel is in it
        (Window window, _) = await ShowAsync();
        var mouse = new PadMouse(window);
        Select(inside, loose);
        await mouse.DragAsync(Screen(60, 110), Screen(460, 260));
        await StepAsync("Put 2 cards in “Backend”");
        Assert.Equal((panel, panel), (inside.Panel, loose.Panel));
        Assert.True(panel.X + panel.Width >= inside.X + inside.Width + PanelLayout.Side); // it grew to hold them
        Assert.True(await Board.UndoAsync());
        Assert.Equal((panel, null, 420, 400), (inside.Panel, loose.Panel, inside.X, panel.Width));

        Select(other);
        await mouse.DragAsync(Screen(60, 500), Screen(500, 260));
        await StepAsync("Move “Other”");
        Assert.Null(PanelRules.PanelOf((await _h.Items.GetByIdAsync(other.Id))!.Metadata));
        Assert.Contains(_h.Main.Notifications.Notifications, t => t.Message == PanelRules.NotInPanel);
        window.Close();
    }

    private async Task ADraggedPanel_TakesItsCardsAlong_FreshOnTheScreenAndInOneStep()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(3);
        CanvasItemViewModel loose = await CardAsync("Loose", 900, 60, 160, 80);
        (Window window, _) = await ShowAsync();
        var mouse = new PadMouse(window);
        double[] before = [.. cards.Select(c => c.X)];
        await mouse.DownAsync(Screen(panel.X + 200, panel.Y + 20));
        await mouse.MoveAsync(Screen(panel.X + 260, panel.Y + 50));
        Assert.Equal(before.Select(x => x + 60), cards.Select(c => c.X));
        await mouse.UpAsync(Screen(320, 100));
        await StepAsync("Move “Backend”");
        Assert.All(cards, c => Assert.Same(panel, c.Panel));
        Assert.Equal(900, loose.X);
        foreach (CanvasItemViewModel card in cards)
        {
            Assert.Equal(card.Model.Bounds, (await _h.Items.GetByIdAsync(card.Id))!.Bounds);
        }

        Assert.True(await Board.UndoAsync());
        Assert.Equal(before, cards.Select(c => c.X));
        Assert.Equal([panel], Board.GetSelectedItems()); // not each of its cards
        window.Close();
    }

    private async Task ADoubleClick_WritesANoteInThePanel_AndOpensAFoldedOne()
    {
        PanelElementViewModel panel = await PanelAsync("Backend", 100, 100, 500, 300);
        (Window window, _) = await ShowAsync();
        var mouse = new PadMouse(window);
        await mouse.DoubleClickAsync(Screen(400, 280));
        await Eventually.TrueAsync(() => panel.Cards.Count == 1);
        CanvasItemViewModel note = panel.Cards[0];
        Assert.Equal((CanvasItemType.Text, true), (note.ItemType, note.IsEditing));
        note.TextContent = "typed";
        await FoldAsync(panel);
        Assert.Equal("typed", (await _h.Items.GetByIdAsync(note.Id))!.TextContent);
        await mouse.DoubleClickAsync(Screen(120, 120)); // its badge: on the title it renames, as on every card
        await Eventually.TrueAsync(() => !panel.IsCollapsed);
        window.Close();
    }

    private async Task Folded_ItIsOneLine_ItsCardsGoOn_AndLinesEndAtIt()
    {
        (PanelElementViewModel panel, CanvasItemViewModel[] cards) = await FilledAsync(3);
        var timer = (TimerElementViewModel)await CardAsync("Focus", panel.X + 30, panel.Y + 80, 260, 200, CanvasItemType.Timer);
        CanvasItemViewModel loose = await CardAsync("Loose", 1000, 60, 160, 80);
        await Board.ConnectCardsAsync(cards[0], cards[1]);
        await Board.ConnectCardsAsync(cards[0], loose);
        timer.StartPauseCommand.Execute(null);
        (Window window, SpatialCanvasControl canvas) = await ShowAsync();
        LateCard[] drawn = [.. In<LateCard>(canvas).Where(l => ((CanvasItemViewModel)l.DataContext).Panel == panel)];
        int unloaded = 0;
        Array.ForEach(drawn, d => d.Unloaded += (_, _) => unloaded++);
        Select(cards[1]);

        await FoldAsync(panel);
        await HiddenDesktop.SettleAsync();
        Assert.Equal((40, "4 cards", 0), (panel.EffectiveHeight, panel.CountText, unloaded));
        Assert.All(drawn, d => Assert.False(d.IsVisible));
        Assert.True(timer.IsRunning);
        Assert.False(cards[1].IsSelected);
        Assert.Equal((true, false), (Board.Connections[0].IsHidden, Board.Connections[1].IsHidden));
        Assert.Equal(new Point(panel.X + panel.Width, panel.Y + 20), Board.Connections[1].StartPoint);
        Assert.Contains(In<TextBlock>(canvas), t => t.IsVisible && t.Text == "4 cards");

        // It moves folded, and the line follows it.
        var mouse = new PadMouse(window);
        await mouse.DragAsync(Screen(panel.X + 150, panel.Y + 20), Screen(panel.X + 190, panel.Y + 60));
        await StepAsync("Move “Backend”");
        Assert.Equal(new Point(panel.X + panel.Width, panel.Y + 20), Board.Connections[1].StartPoint);
        Assert.Equal(panel.Model.Bounds.Y + 80, timer.Y);

        // A card dropped on the line goes in, below the others.
        await mouse.DragAsync(Screen(1020, 100), Screen(panel.X + 100, panel.Y + 20));
        await StepAsync("Put “Loose” in “Backend”");
        Assert.Equal((panel, true, "5 cards"), (loose.Panel, loose.IsHiddenInPanel, panel.CountText));
        Assert.True(loose.Y >= cards.Max(c => c.Y + c.Height));
        await FoldAsync(panel);
        await HiddenDesktop.SettleAsync();
        await Eventually.TrueAsync(() => drawn.All(d => d is { IsVisible: true, IsWaiting: false }));
        Assert.Equal((0, true), (unloaded, timer.IsRunning));
        Assert.True(panel.Y + panel.Height >= loose.Y + loose.Height + PanelLayout.Side);
        window.Close();
    }

    private async Task APadOf300Cards_WithAPanelOf60()
    {
        PanelElementViewModel panel = await BigPadAsync();
        (Window window, SpatialCanvasControl canvas) = await ShowAsync();
        await Eventually.TrueAsync(() => In<LateCard>(canvas).All(l => !l.IsWaiting));
        await HiddenDesktop.SettleAsync();
        var mouse = new PadMouse(window);
        var took = new List<(string, double)>();
        for (int round = 1; round <= 3; round++)
        {
            Board.ClearSelection();
            await HiddenDesktop.SettleAsync();
            Point grip = Screen(panel.X + 200, panel.Y + 20);
            await mouse.MoveAsync(grip);
            await mouse.DownAsync(grip);
            await MeasureAsync("drag", async () =>
            {
                for (int i = 1; i <= 20; i++)
                {
                    await mouse.MoveAsync(new Point(grip.X + (i * 2), grip.Y + i));
                }
            });
            await MeasureAsync("drop", () => mouse.UpAsync(new Point(grip.X + 40, grip.Y + 20)));
            Board.ClearSelection();
            await HiddenDesktop.SettleAsync();
            await MeasureAsync("fold", () => FoldAsync(panel));
            await MeasureAsync("unfold", async () =>
            {
                await FoldAsync(panel);
                await Eventually.TrueAsync(() => In<LateCard>(canvas).All(l => !l.IsWaiting));
            });
            foreach (PanelArrange arrange in new[] { PanelArrange.Columns, PanelArrange.Grid, PanelArrange.Free })
            {
                CanvasRect[] places = [.. panel.Cards.OrderBy(c => c.Id).Select(c => c.Model.Bounds)];
                await MeasureAsync(arrange.ToString(), async () =>
                {
                    await ArrangeAsync(panel, arrange);
                    await HiddenDesktop.SettleAsync();
                });
                Assert.Equal((arrange, 60), (panel.Arrange, panel.Cards.Count));
                int moved = panel.Cards.OrderBy(c => c.Id).Zip(places).Count(c => c.First.Model.Bounds != c.Second);
                output.WriteLine($"{moved} cards moved");
                Assert.True(arrange == PanelArrange.Free ? moved == 0 : moved > 20);
            }

            await MeasureAsync("undo", async () =>
            {
                await Board.UndoAsync();
                await Board.UndoAsync();
                await Board.UndoAsync(); // free again, as it was
                await HiddenDesktop.SettleAsync();
            });
            async Task MeasureAsync(string what, Func<Task> work)
            {
                TimeSpan pause = await UiPause.LongestAsync(work);
                took.Add(($"{what} {round}", pause.TotalMilliseconds));
                output.WriteLine($"round {round}, {what}: {pause.TotalMilliseconds:0} ms");
            }
        }

        window.Close();
        Assert.All(took, t => Assert.True(t.Item2 < UiPause.Allowed.TotalMilliseconds, t.ToString()));
    }

    private async Task Pictures(string theme)
    {
        await PanelAsync("Ideas", 40, 40, 440, 260);
        await PanelAsync("Later", 40, 340, 440, 160);
        await SceneAsync("Backend", 520, 40, PanelArrange.Free);
        await SceneAsync("Release", 40, 520, PanelArrange.Columns);
        await SceneAsync("Checks", 680, 520, PanelArrange.Grid);
        await FoldAsync(await SceneAsync("Backend", 40, 940, PanelArrange.Free));
        await SceneAsync("الخادم", 1160, 40, PanelArrange.Columns, "كتابة الواجهة", "[ ] اختبار الخادم\n[x] قاعدة البيانات", "نسخة احتياطية كل ليلة", "النشر يوم الأحد");
        await CardAsync("New idea", 1400, 620, 220, 100);
        (Window window, SpatialCanvasControl canvas) = await ShowAsync(theme, 1800, 1000);
        await Eventually.TrueAsync(() => In<LateCard>(canvas).All(l => !l.IsWaiting || !l.IsVisible));
        Board.ClearSelection();
        var mouse = new PadMouse(window);
        await mouse.DownAsync(Screen(1420, 690));
        await mouse.MoveAsync(Screen(180, 230));
        var all = (FrameworkElement)window.Content;
        CardPictures.Save(all, $"panel-{theme}", 1);
        (string Name, Rect Place)[] crops =
        [
            ("dragged-over", new Rect(20, 20, 480, 300)), ("empty", new Rect(20, 320, 480, 200)), ("free", new Rect(500, 20, 640, 420)), ("columns", new Rect(20, 500, 640, 420)),
            ("grid", new Rect(660, 500, 640, 420)), ("folded", new Rect(20, 925, 640, 70)), ("arabic", new Rect(1140, 20, 640, 420))
        ];
        foreach ((string name, Rect place) in crops)
        {
            var part = new Border { Width = place.Width, Height = place.Height, Background = new VisualBrush(all) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = place } };
            part.Measure(place.Size);
            part.Arrange(new Rect(place.Size));
            CardPictures.Save(part, $"panel-{name}-{theme}", 2);
        }

        await mouse.UpAsync(Screen(180, 230));
        await StepAsync("Put “New idea” in “Ideas”");
        window.Close();
    }

    private async Task<PanelElementViewModel> SceneAsync(string title, double x, double y, PanelArrange arrange, params string[] texts)
    {
        texts = texts.Length > 0 ? texts : ["Write the endpoint", "[x] Tables\n[ ] Import old users\n[ ] Backup every night", "Ask Sara about the certificate before Friday", "Deploy on Sunday"];
        PanelElementViewModel panel = await PanelAsync(title, x, y, 600, 380);
        var made = new List<CanvasItemViewModel>();
        (double X, double Y)[] at = [(20, 60), (300, 70), (40, 200), (320, 250)];
        for (int i = 0; i < 4; i++)
        {
            made.Add(await CardAsync(i == 1 ? "To do" : $"Note {i + 1}", x + at[i].X, y + at[i].Y, 230, i == 1 ? 150 : 100, texts[i].StartsWith('[') ? CanvasItemType.TaskList : CanvasItemType.Text, texts[i]));
        }

        await Board.ConnectCardsAsync(made[0], made[1]);
        Assert.Equal(4, panel.Cards.Count);
        if (arrange != PanelArrange.Free)
        {
            await ArrangeAsync(panel, arrange);
        }

        return panel;
    }

    /// <summary>300 cards of the usual kinds, 60 of them in one panel, with lines.</summary>
    private async Task<PanelElementViewModel> BigPadAsync()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CanvasItem panel = CanvasItem.Create(_pad.Id, CanvasItemType.Panel, "Backend", new CanvasRect(20, 20, 2300, 900), StorageMode.Inline, now, "{}", zIndex: 1);
        var cards = new List<CanvasItem> { panel };
        CanvasItemType[] types = [CanvasItemType.Text, CanvasItemType.TaskList, CanvasItemType.BulletList, CanvasItemType.Code, CanvasItemType.Counter];
        for (int i = 0; i < 299; i++)
        {
            bool isInside = i < 60;
            (double x, double y) = isInside ? (40 + (i % 10 * 225), 80 + (i / 10 * 135)) : (2400 + (i % 16 * 225), 20 + (i / 16 * 135));
            CanvasItemType type = types[i % types.Length];
            CanvasItem card = CanvasItem.Create(_pad.Id, type, $"Card {i}", new CanvasRect(x, y, 150 + (i % 3 * 30), 70 + (i * 37 % 60)), StorageMode.Inline, now, type == CanvasItemType.Counter ? null : $"Some words {i}\nand more of them", zIndex: i + 2);
            PanelRules.Put(card, isInside ? panel.Id : null, now);
            cards.Add(card);
        }

        await _h.Items.SaveBatchAsync(cards);
        for (int i = 1; i < 40; i++)
        {
            await _h.Connections.SaveAsync(CanvasConnection.Create(_pad.Id, cards[i].Id, cards[i + 1].Id, now));
        }

        await _h.Main.ShowPadAsync(_other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        Board.ApplyViewport(0, 0, 0.5, persist: false);
        return Board.Items.OfType<PanelElementViewModel>().Single();
    }

    private async Task<PanelElementViewModel> PanelAsync(string title, double x, double y, double width, double height) =>
        (PanelElementViewModel)(await Board.CreateElementAtAsync(CanvasItemType.Panel, x, y, title: title, size: new Size(width, height), enterEditMode: false))!;

    private async Task<CanvasItemViewModel> CardAsync(string title, double x, double y, double width, double height, CanvasItemType type = CanvasItemType.Text, string? text = null) =>
        (await Board.CreateElementAtAsync(type, x, y, title: title, textContent: text ?? (type == CanvasItemType.Text ? $"text of {title.Split(' ')[^1]}" : null), size: new Size(width, height), enterEditMode: false))!;

    private async Task<(PanelElementViewModel, CanvasItemViewModel[])> FilledAsync(int count)
    {
        PanelElementViewModel panel = await PanelAsync("Backend", 60, 50, 520, 420);
        var cards = new CanvasItemViewModel[count];
        for (int i = 0; i < count; i++)
        {
            cards[i] = await CardAsync($"Card {i + 1}", 80 + (i * 25), 115 + (i * 85), 180, 80);
        }

        Assert.Equal(cards, panel.Cards);
        return (panel, cards);
    }

    private void Select(params CanvasItemViewModel[] cards)
    {
        Board.ClearSelection();
        Array.ForEach(cards, c => Board.SelectItem(c, additive: true));
    }

    private Point Screen(double x, double y) => new((x * Board.Zoom) + Board.PanX, (y * Board.Zoom) + Board.PanY);

    /// <summary>The mouse does not wait for the save, so the test does.</summary>
    private Task StepAsync(string description) => Eventually.TrueAsync(() => _h.History.UndoDescription == description);

    private Task FoldAsync(CanvasItemViewModel card) => ((IElementHost)Board).ToggleElementFoldAsync(card);

    private static Task ArrangeAsync(PanelElementViewModel panel, PanelArrange arrange) => ((AsyncRelayCommand<object>)panel.ArrangeCommand).ExecuteAsync(arrange);

    private async Task<(Window, SpatialCanvasControl)> ShowAsync(string theme = "Light", double width = 1300, double height = 900)
    {
        System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
        var canvas = new SpatialCanvasControl { DataContext = Board };
        var window = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Left = 0, Top = 0, Content = ElementScreen.Host(canvas), Width = width, Height = height };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, canvas);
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
