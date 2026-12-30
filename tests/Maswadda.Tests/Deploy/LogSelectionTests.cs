using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Deploy;

/// <summary>Selecting lines in the log of the Deploy card and the output of the Environment card, with their real templates and mouse messages.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class LogSelectionTests(ITestOutputHelper output)
{
    private const string OwnProcess = "MASWADDA_LOG_SELECTION";
    private const string Deploy = "DeployLogTemplate", EnvironmentCard = "EnvironmentOutputTemplate";

    [Theory]
    [InlineData(Deploy)]
    [InlineData(EnvironmentCard)]
    public void Dragging_SelectsTheRange_AndGoingBackMakesItSmaller(string template) => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(template, 40, follow: false);
        await stage.Mouse.DownAsync(stage.Line(2));
        Assert.Equal([2], stage.Selected);
        await stage.Mouse.MoveAsync(stage.Line(6));
        Assert.Equal([2, 3, 4, 5, 6], stage.Selected);
        await stage.Mouse.MoveAsync(stage.Line(4));
        Assert.Equal([2, 3, 4], stage.Selected);
        await stage.Mouse.MoveAsync(stage.Line(0));
        Assert.Equal([0, 1, 2], stage.Selected);
        await stage.Mouse.MoveAsync(stage.Line(3));
        Assert.Equal([2, 3], stage.Selected);
        await stage.Mouse.UpAsync(stage.Line(3));
        await stage.Mouse.MoveAsync(stage.Line(7));
        Assert.Equal([2, 3], stage.Selected);
        Assert.False(stage.List.IsMouseCaptured);

        // Shift goes on from where the drag began.
        await stage.Mouse.ClickAsync(stage.Line(5), ModifierKeys.Shift);
        Assert.Equal([2, 3, 4, 5], stage.Selected);
    });

    [Fact]
    public void Clicks_DoWhatTheyDid_AndCtrlDragAdds() => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(Deploy, 40, follow: false);
        await stage.Mouse.ClickAsync(stage.Line(1));
        await stage.Mouse.ClickAsync(stage.Line(4), ModifierKeys.Shift);
        Assert.Equal([1, 2, 3, 4], stage.Selected);
        await stage.Mouse.ClickAsync(stage.Line(2), ModifierKeys.Control);
        Assert.Equal([1, 3, 4], stage.Selected);
        await stage.Mouse.ClickAsync(stage.Line(6), ModifierKeys.Control);
        Assert.Equal([1, 3, 4, 6], stage.Selected);
        await stage.Mouse.DownAsync(stage.Line(8), ModifierKeys.Control);
        await stage.Mouse.MoveAsync(stage.Line(5));
        Assert.Equal([1, 3, 4, 5, 6, 7, 8], stage.Selected);
        await stage.Mouse.MoveAsync(stage.Line(9));
        Assert.Equal([1, 3, 4, 6, 8, 9], stage.Selected);
        await stage.Mouse.UpAsync(stage.Line(9));
        await stage.Mouse.ClickAsync(stage.Line(3));
        Assert.Equal([3], stage.Selected);
    });

    /// <summary>The window has shortcuts of its own for these keys, and sees them first.</summary>
    [Fact]
    public void Keys_SelectAll_Copy_AndEscape() => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(Deploy, 300, follow: false);
        await stage.Mouse.DownAsync(stage.Line(5));
        await stage.Mouse.MoveAsync(stage.Line(3));
        await stage.Mouse.KeyAsync(Key.Escape);
        await stage.Mouse.MoveAsync(stage.Line(8));
        Assert.Equal([3, 4, 5], stage.Selected);
        Assert.False(stage.List.IsMouseCaptured);
        await stage.Mouse.UpAsync(stage.Line(8));
        await stage.Mouse.KeyAsync(Key.C, ModifierKeys.Control);
        Assert.Equal(["line 3", "line 4", "line 5"], stage.Log.Copied);
        await stage.Mouse.KeyAsync(Key.A, ModifierKeys.Control);
        Assert.Equal(300, stage.Selected.Length);
        await stage.Mouse.KeyAsync(Key.Escape);
        Assert.Empty(stage.Selected);
        Assert.Empty(stage.KeysOfTheWindow);
        await stage.Mouse.KeyAsync(Key.Escape);
        Assert.Equal([Key.Escape], stage.KeysOfTheWindow);
    });

    [Theory]
    [InlineData(Deploy)]
    [InlineData(EnvironmentCard)]
    public void ARightClick_HasCopyAndSelectAll_AndKeepsTheSelection(string template) => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(template, 40, follow: false);
        await stage.Mouse.DownAsync(stage.Line(2));
        await stage.Mouse.MoveAsync(stage.Line(4));
        await stage.Mouse.UpAsync(stage.Line(4));
        ContextMenu menu = await stage.MenuAsync(3);
        Assert.Equal([2, 3, 4], stage.Selected);
        Assert.Equal(["Copy", "Select All"], menu.Items.OfType<MenuItem>().Select(i => i.Header));
        await stage.ChooseAsync(menu, 0);
        Assert.Equal(["line 2", "line 3", "line 4"], stage.Log.Copied);
        menu = await stage.MenuAsync(6);
        Assert.Equal([6], stage.Selected);
        await stage.ChooseAsync(menu, 1);
        Assert.Equal(40, stage.Selected.Length);
    });

    [Fact]
    public void AboveAndBelowTheList_ItScrollsByItself() => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(EnvironmentCard, 20_000, follow: false);
        stage.Scroller.ScrollToVerticalOffset(1000);
        await HiddenDesktop.SettleAsync();
        await stage.Mouse.DownAsync(stage.Line(1003));
        await stage.Mouse.MoveAsync(stage.Below(60));
        await Eventually.TrueAsync(() => stage.Scroller.VerticalOffset > 1040);
        int[] selected = stage.Selected;
        Assert.Equal(Enumerable.Range(1003, selected.Length), selected);
        Assert.InRange(selected[^1], stage.Scroller.VerticalOffset, stage.Scroller.VerticalOffset + stage.Scroller.ViewportHeight + 8);
        await stage.Mouse.MoveAsync(stage.Above(60));
        await Eventually.TrueAsync(() => stage.Scroller.VerticalOffset < 960);
        selected = stage.Selected;
        Assert.Equal(Enumerable.Range(1004 - selected.Length, selected.Length), selected);

        // The wheel moves the lines and not the pad, and the selection goes with it.
        await stage.Mouse.MoveAsync(stage.PlaceOf(stage.List.Items[(int)stage.Scroller.VerticalOffset + 3]));
        double here = stage.Scroller.VerticalOffset;
        await stage.Mouse.WheelAsync(stage.Above(-30), 120);
        Assert.Equal(here - SystemParameters.WheelScrollLines, stage.Scroller.VerticalOffset);
        selected = stage.Selected;
        Assert.Equal(((int)stage.Scroller.VerticalOffset, 1003), (selected[0], selected[^1]));
        Assert.Equal(0, stage.WheelsOfTheWindow);
        await stage.Mouse.UpAsync(stage.Above(60));
        double stopped = stage.Scroller.VerticalOffset;
        await Task.Delay(200);
        Assert.Equal(stopped, stage.Scroller.VerticalOffset);

        // The line that had the keyboard is far away.
        await stage.Mouse.KeyAsync(Key.C, ModifierKeys.Control);
        Assert.Equal(selected.Select(i => $"line {i}"), stage.Log.Copied);
    });

    [Fact]
    public void NewLines_LeaveTheSelectionWhereItIs_AndThenItFollowsAgain() => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(EnvironmentCard, 1000);
        Assert.True(stage.IsAtEnd);
        double top = stage.Scroller.VerticalOffset;
        int first = (int)top + 2;
        await stage.Mouse.DownAsync(stage.Line(first));
        await stage.Mouse.MoveAsync(stage.Line(first + 3));
        await AddAsync(10); // while dragging
        Assert.Equal((top, 4), (stage.Scroller.VerticalOffset, stage.Selected.Length));
        await stage.Mouse.MoveAsync(stage.Line(first + 5));
        await stage.Mouse.UpAsync(stage.Line(first + 5));
        await AddAsync(10);
        await AddAsync(500); // comes as one change of the whole list
        Assert.Equal(top, stage.Scroller.VerticalOffset);
        Assert.Equal(Enumerable.Range(first, 6), stage.Selected);

        // The oldest go: the same lines are on the screen, at other places of the list.
        stage.Log.Lines.Replace(stage.Log.Lines.Skip(200).ToArray());
        await HiddenDesktop.SettleAsync();
        Assert.Equal(top - 200, stage.Scroller.VerticalOffset);
        Assert.Equal(Enumerable.Range(first, 6), stage.Selected);
        Assert.True(stage.Log.Follow);
        await stage.Mouse.KeyAsync(Key.C, ModifierKeys.Control);
        Assert.Equal(6, stage.Log.Copied.Length);

        await stage.Mouse.KeyAsync(Key.Escape);
        Assert.Empty(stage.Selected);
        Assert.True(stage.IsAtEnd);
        await AddAsync(100);
        Assert.True(stage.IsAtEnd);

        // Also when the oldest go in the middle of a drag.
        object line = stage.List.Items[(int)stage.Scroller.VerticalOffset + 2];
        await stage.Mouse.DownAsync(stage.PlaceOf(line));
        await stage.Mouse.MoveAsync(stage.PlaceOf(stage.List.Items[stage.List.Items.IndexOf(line) + 3]));
        stage.Log.Lines.Replace(stage.Log.Lines.Skip(300).ToArray());
        await HiddenDesktop.SettleAsync();
        await stage.Mouse.MoveAsync(stage.PlaceOf(stage.List.Items[stage.List.Items.IndexOf(line) + 1]));
        Assert.Equal(2, stage.Selected.Length);
        Assert.Contains(line, stage.List.SelectedItems.Cast<object>());
        await stage.Mouse.UpAsync(stage.PlaceOf(line));

        async Task AddAsync(int count)
        {
            stage.Log.Say(count);
            await HiddenDesktop.SettleAsync();
        }
    });

    /// <summary>The numbers are in the output of the test.</summary>
    [Fact]
    public void TwentyThousandLines_NeverHoldTheWindow() => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(EnvironmentCard, 20_000, follow: false);
        var pauses = new List<(string What, TimeSpan Pause)>();
        await stage.Mouse.DownAsync(stage.Line(0));
        await MeasureAsync("dragging down for 2 s", async () =>
        {
            await stage.Mouse.MoveAsync(stage.Below(400));
            await Task.Delay(2000);
        });
        int passed = stage.Selected.Length;
        output.WriteLine($"{passed} lines");
        Assert.InRange(passed, 200, 20_000);
        await stage.Mouse.UpAsync(stage.Below(400));
        stage.Scroller.ScrollToVerticalOffset(19_000);
        await HiddenDesktop.SettleAsync();
        await MeasureAsync("Shift+click on line 19,003", () => stage.Mouse.DownAsync(stage.Line(19_003), ModifierKeys.Shift));
        Assert.Equal(19_004, stage.Selected.Length);
        await MeasureAsync("and dragging on, 30 steps up and down", async () =>
        {
            for (int i = 0; i < 30; i++)
            {
                await stage.Mouse.MoveAsync(stage.Line(19_002 + (i % 5)));
            }
        });
        Assert.Empty(Enumerable.Range(0, 19_007).Except(stage.Selected));
        await MeasureAsync("and scrolling down by itself", async () =>
        {
            await stage.Mouse.MoveAsync(stage.Below(400));
            await Task.Delay(1000);
        });
        output.WriteLine($"{stage.Selected.Length} lines");
        Assert.InRange(stage.Selected.Length, 19_100, 20_000);
        await MeasureAsync("and up", async () =>
        {
            await stage.Mouse.MoveAsync(stage.Above(400));
            await Task.Delay(1000);
        });

        // More than the mouse can do: the first line is 19,000 lines away.
        stage.Scroller.ScrollToHome();
        await HiddenDesktop.SettleAsync();
        await MeasureAsync("back to the start", async () =>
        {
            await stage.Mouse.MoveAsync(stage.Line(1));
            await stage.Mouse.UpAsync(stage.Line(1)); // before it is done
            await Eventually.TrueAsync(() => stage.List.SelectedItems.Count == 2);
        });
        Assert.Equal([0, 1], stage.Selected);
        await MeasureAsync("Ctrl+A", () => stage.Mouse.KeyAsync(Key.A, ModifierKeys.Control));
        Assert.Equal(20_000, stage.List.SelectedItems.Count);
        await MeasureAsync("Ctrl+C", () => stage.Mouse.KeyAsync(Key.C, ModifierKeys.Control));
        Assert.Equal(20_000, stage.Log.Copied.Length);
        await MeasureAsync("10 new lines", () => SayAsync(10));
        await MeasureAsync("500 new lines", () => SayAsync(500));
        await MeasureAsync("the oldest 2,000 go", async () =>
        {
            stage.Log.Lines.Replace(stage.Log.Lines.Skip(2000).ToArray());
            await HiddenDesktop.SettleAsync();
        });
        Assert.Equal(18_000, stage.List.SelectedItems.Count);
        await MeasureAsync("a click on one", () => stage.Mouse.ClickAsync(stage.PlaceOf(stage.List.Items[2])));
        Assert.Single(stage.List.SelectedItems);
        stage.Scroller.ScrollToEnd();
        await HiddenDesktop.SettleAsync();
        await MeasureAsync("Shift+click at the end", () => stage.Mouse.ClickAsync(stage.PlaceOf(stage.List.Items[^2]), ModifierKeys.Shift));
        Assert.Equal(stage.List.Items.Count - 3, stage.List.SelectedItems.Count);
        await MeasureAsync("Escape", () => stage.Mouse.KeyAsync(Key.Escape));
        Assert.Empty(stage.List.SelectedItems);
        Assert.All(pauses, p => Assert.True(p.Pause < TimeSpan.FromMilliseconds(100), p.What));

        async Task MeasureAsync(string what, Func<Task> work)
        {
            TimeSpan pause = await UiPause.LongestAsync(work);
            pauses.Add((what, pause));
            output.WriteLine($"{what}: {pause.TotalMilliseconds:F0} ms");
        }

        async Task SayAsync(int count)
        {
            stage.Log.Say(count);
            await HiddenDesktop.SettleAsync();
        }
    });

    /// <summary>The real card on a real pad. It needs the app's resources, and a process can have one app only.</summary>
    [Fact]
    public async Task OnThePad_DraggingInTheLog_MovesNeitherCardNorPad()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) == "1")
        {
            HiddenDesktop.Run(OnThePadAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(LogSelectionTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(OnThePad_DraggingInTheLog_MovesNeitherCardNorPad) })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = "1";
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await errors);
    }

    private static async Task OnThePadAsync()
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        string folder = Directory.CreateTempSubdirectory("MaswaddaLogSelection_").FullName;
        var iis = new PretendIis();
        DeployRuns runs = null!;
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(appServices: made =>
        {
            var rewriter = new CardGraphRewriter(made.Items, made.Connections, made.Vault, made.Clock, made.History, DefaultCardPlainTextProvider.Instance);
            runs = new DeployRuns(made.Items, rewriter, made.History, made.Clock, NullLogger<DeployRuns>.Instance, iis, new PretendFiles(folder), new PretendPublisher(), new PretendWindows(), false);
            return new DictionaryServiceProvider(made.Services).Add(runs).Add<IClipboardPort>(made.Clipboard);
        });
        Board board = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(board.Id);
        CanvasItem item = CanvasItem.Create(board.Id, CanvasItemType.Deploy, "Deploy", CanvasRect.Create(40, 40, 480, 320), StorageMode.Inline, h.Clock.UtcNow,
            new DeployElementCore(new DeployElementData { Projects = [new DeployProject { Name = "shop" }] }).Save());
        await h.Items.SaveAsync(item);
        h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        DeployElementViewModel card = Assert.Single(h.Board.Items.OfType<DeployElementViewModel>());
        await ((AsyncRelayCommand)card.ConnectCommand).ExecuteAsync(null);
        DateTimeOffset at = DateTimeOffset.Now;
        SayLines(0, 40);
        card.Rows[0].LogCommand.Execute(null);
        await Eventually.TrueAsync(() => card.Log is { Lines.Count: >= 40 });

        var pad = new SpatialCanvasControl { DataContext = h.Board };
        var window = new Window { Content = pad, Left = 0, Top = 0, Width = 1000, Height = 700, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
        window.Show();
        window.Activate();
        await Eventually.TrueAsync(() => SmallCard.In<EnvironmentOutputList>(pad).Any(l => l.IsVisible));
        await HiddenDesktop.SettleAsync();
        EnvironmentOutputList list = SmallCard.In<EnvironmentOutputList>(pad).Single(l => l.IsVisible);
        ScrollViewer scroller = SmallCard.In<ScrollViewer>(list).First();
        await HiddenDesktop.SettleAsync();
        var mouse = new LogMouse(window);
        (double, double, double, double, double) before = (card.X, card.Y, h.Board.PanX, h.Board.PanY, h.Board.Zoom);
        double top = scroller.VerticalOffset;
        Assert.True(top > 0);

        await mouse.DownAsync(PlaceOf((int)top + 1));
        await mouse.MoveAsync(PlaceOf((int)top + 4));
        Assert.Equal(4, list.SelectedItems.Count);
        Assert.False(Marquee().IsVisible);
        object[] selected = [.. list.SelectedItems.Cast<object>()];

        // The log is read again every two seconds.
        SayLines(40, 20);
        await Eventually.TrueAsync(() => card.Log!.Lines.Count >= 60);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(top, scroller.VerticalOffset);
        Point corner = list.TranslatePoint(new Point(list.ActualWidth / 2, -200), window);
        await mouse.MoveAsync(corner);
        await Eventually.TrueAsync(() => scroller.VerticalOffset < top);
        await mouse.MoveAsync(PlaceOf((int)scroller.VerticalOffset + 2));
        await mouse.UpAsync(PlaceOf((int)scroller.VerticalOffset + 2));
        Assert.Equal(before, (card.X, card.Y, h.Board.PanX, h.Board.PanY, h.Board.Zoom));
        Assert.False(Marquee().IsVisible);
        Assert.Contains(selected[0], list.SelectedItems.Cast<object>());

        // A line of Windows' log comes late and goes in between: all are shown anew, but those that were there are still the same.
        object[] kept = [.. card.Log!.Lines.TakeLast(3)];
        list.SelectedItems.Clear();
        foreach (object line in kept)
        {
            list.SelectedItems.Add(line);
        }

        iis.Say(new(at.AddMilliseconds(10.5), DeployLogSource.Windows, false, "late"));
        await Eventually.TrueAsync(() => card.Log!.Lines.Any(l => l.Text.EndsWith("late", StringComparison.Ordinal)));
        await HiddenDesktop.SettleAsync();
        Assert.False(card.Log!.Lines[^1].Text.EndsWith("late", StringComparison.Ordinal));
        Assert.Equal(kept, list.SelectedItems.Cast<object>());

        await mouse.KeyAsync(Key.C, ModifierKeys.Control);
        Assert.Equal(3, h.Clipboard.LastSetText!.Split(Environment.NewLine).Length);
        window.Close();
        runs.Dispose();
        await h.DisposeAsync();
        Directory.Delete(folder, recursive: true);

        Border Marquee() => (Border)pad.FindName("MarqueeBorder");

        void SayLines(int from, int count)
        {
            for (int i = from; i < from + count; i++)
            {
                iis.Say(new(at.AddMilliseconds(i), DeployLogSource.Project, i % 9 == 0, $"line {i}"));
            }
        }

        Point PlaceOf(int index)
        {
            var line = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(index);
            return line.TranslatePoint(new Point(40, line.ActualHeight / 2), window);
        }
    }

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        await using Stage stage = await Stage.OpenAsync(Deploy, 40, follow: false, theme);
        await stage.Mouse.DownAsync(stage.Line(2));
        await stage.Mouse.MoveAsync(stage.Line(7));
        await stage.Mouse.UpAsync(stage.Line(7));
        CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(stage.Window, 0), $"selected-{theme}", 1.5);
        Assert.Equal(6, stage.Selected.Length);
    });

    /// <summary>What both templates show.</summary>
    private sealed class PretendLog : ObservableObject
    {
        private bool _follow;
        private int _said;

        public PretendLog(int count, bool follow)
        {
            _follow = follow;
            Say(count);
            CopyCommand = new RelayCommand<IList>(selected => Copied = Lines.TextOf(selected).Split(Environment.NewLine));
        }

        public EnvironmentOutputLines Lines { get; } = [];

        public ICommand CopyCommand { get; }

        public string[] Copied { get; private set; } = [];

        public bool Follow
        {
            get => _follow;
            set => SetProperty(ref _follow, value);
        }

        public bool IsEmpty => false;

        public bool IsLoading => false;

        public string EmptyText => string.Empty;

        public bool ShowsProject { get; set; } = true;

        public bool ShowsWindows { get; set; } = true;

        public bool OnlyErrors { get; set; }

        public string Filter { get; set; } = string.Empty;

        public object? Row => null;

        public object? Service => null;

        public void Say(int count)
        {
            Lines.Append([.. Enumerable.Range(_said, count).Select(i => new EnvironmentOutputLine($"line {i}"))]);
            _said += count;
        }
    }

    private sealed class Stage : IAsyncDisposable
    {
        public required Window Window { get; init; }

        public required PretendLog Log { get; init; }

        public required LogMouse Mouse { get; init; }

        public required EnvironmentOutputList List { get; init; }

        public required ScrollViewer Scroller { get; init; }

        public List<Key> KeysOfTheWindow { get; } = [];

        public int WheelsOfTheWindow { get; private set; }

        public bool IsAtEnd => Scroller.VerticalOffset >= Scroller.ScrollableHeight - 0.5;

        /// <summary>The numbers in the texts of the selected lines, in the order of the list.</summary>
        public int[] Selected => [.. List.SelectedItems.Cast<EnvironmentOutputLine>().Select(l => int.Parse(l.Text[5..], System.Globalization.CultureInfo.InvariantCulture)).Order()];

        public static async Task<Stage> OpenAsync(string template, int count, bool follow = true, string theme = "Light")
        {
            var log = new PretendLog(count, follow);
            ResourceDictionary resources = ElementScreen.LoadResources(theme);
            var content = new ContentControl { Content = log, Margin = new Thickness(60, 90, 60, 90), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var window = new Window { Resources = resources, Content = content, Width = 560, Height = 460, Left = 20, Top = 10, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Background = (Brush)resources["CanvasBackgroundBrush"] };
            content.ContentTemplate = (DataTemplate)window.FindResource(template);
            window.Show();
            window.Activate();
            await HiddenDesktop.SettleAsync();
            EnvironmentOutputList list = SmallCard.In<EnvironmentOutputList>(window).Single();
            var stage = new Stage { Window = window, Log = log, Mouse = new LogMouse(window), List = list, Scroller = SmallCard.In<ScrollViewer>(list).First() };
            window.PreviewKeyDown += (_, e) => stage.KeysOfTheWindow.AddRange(e.Key is Key.LeftCtrl ? [] : [e.Key]);
            window.MouseWheel += (_, _) => stage.WheelsOfTheWindow++;
            return stage;
        }

        public Point Line(int number) => PlaceOf(List.Items[number]);

        public Point PlaceOf(object line)
        {
            var row = (FrameworkElement)List.ItemContainerGenerator.ContainerFromItem(line);
            return row.TranslatePoint(new Point(30, row.ActualHeight / 2), Window);
        }

        public Point Above(double by) => List.TranslatePoint(new Point(30, -by), Window);

        public Point Below(double by) => List.TranslatePoint(new Point(30, List.ActualHeight + by), Window);

        public async Task<ContextMenu> MenuAsync(int number)
        {
            await HiddenDesktop.RightClickAsync((FrameworkElement)List.ItemContainerGenerator.ContainerFromIndex(number));
            return Assert.Single(PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(SmallCard.In<ContextMenu>), m => m.IsOpen);
        }

        public async Task ChooseAsync(ContextMenu menu, int index)
        {
            var item = (MenuItem)menu.Items[index]!;
            Assert.True(item.IsEnabled);
            item.Command.Execute(item.CommandParameter);
            menu.IsOpen = false;
            await Eventually.TrueAsync(() => PresentationSource.FromVisual(menu) is null);
        }

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await HiddenDesktop.SettleAsync();
        }
    }

    /// <summary>Mouse and keys for one window on the hidden desktop, with Ctrl and Shift: messages posted to that window only.</summary>
    private sealed class LogMouse(Window window)
    {
        private bool _isDown;

        public Task MoveAsync(Point to) => PostAsync(0x0200, to, ModifierKeys.None);

        public async Task DownAsync(Point at, ModifierKeys held = ModifierKeys.None)
        {
            await MoveAsync(at);
            _isDown = true;
            await PostAsync(0x0201, at, held);
        }

        public Task UpAsync(Point at, ModifierKeys held = ModifierKeys.None)
        {
            _isDown = false;
            return PostAsync(0x0202, at, held);
        }

        public async Task ClickAsync(Point at, ModifierKeys held = ModifierKeys.None)
        {
            await DownAsync(at, held);
            await UpAsync(at, held);
        }

        /// <summary>Windows gives the place of the wheel on the screen.</summary>
        public Task WheelAsync(Point at, int delta) => PostAsync(0x020A, (Point)(window.PointToScreen(at) - new Point()), ModifierKeys.None, delta << 16);

        public async Task KeyAsync(Key key, ModifierKeys held = ModifierKeys.None)
        {
            Hold(held);
            _ = PostMessageW(Handle, 0x0100, KeyInterop.VirtualKeyFromKey(key), 1);
            await HiddenDesktop.SettleAsync();
            _ = PostMessageW(Handle, 0x0101, KeyInterop.VirtualKeyFromKey(key), unchecked((nint)0xC0000001));
            await HiddenDesktop.SettleAsync();
            Hold(ModifierKeys.None);
        }

        private nint Handle => new WindowInteropHelper(window).Handle;

        private void Hold(ModifierKeys held)
        {
            var keys = new byte[256];
            keys[0x01] = Down(_isDown);
            keys[0x10] = keys[0xA0] = Down(held.HasFlag(ModifierKeys.Shift));
            keys[0x11] = keys[0xA2] = Down(held.HasFlag(ModifierKeys.Control));
            _ = SetKeyboardState(keys);

            static byte Down(bool isDown) => (byte)(isDown ? 0x80 : 0);
        }

        private async Task PostAsync(uint message, Point at, ModifierKeys held, int wheel = 0)
        {
            Hold(held);
            DpiScale dpi = wheel == 0 ? VisualTreeHelper.GetDpi(window) : new DpiScale(1, 1);
            _ = SetCapture(Handle); // or WPF asks Windows whose window is under the user's mouse
            nint place = (((int)Math.Round(at.Y * dpi.DpiScaleY) & 0xFFFF) << 16) | ((int)Math.Round(at.X * dpi.DpiScaleX) & 0xFFFF);
            _ = PostMessageW(Handle, message, wheel | (_isDown ? 1 : 0) | (held.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (held.HasFlag(ModifierKeys.Control) ? 8 : 0), place);
            await HiddenDesktop.SettleAsync();
        }

        [DllImport("user32.dll")]
        private static extern nint SetCapture(nint window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetKeyboardState(byte[] keys);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    }
}
