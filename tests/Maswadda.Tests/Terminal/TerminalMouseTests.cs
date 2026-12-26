using System.Windows;
using System.Windows.Input;
using Maswadda.App.Terminal;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Terminal;

/// <summary>The terminal's mouse with the messages Windows sends, in a window that is never shown.</summary>
[Trait("Category", "Terminal")]
public sealed class TerminalMouseTests
{
    private const string Esc = "\u001b";
    private const string AllMoves = Esc + "[?1003h" + Esc + "[?1006h";
    private static readonly string Lines = string.Concat(Enumerable.Range(1, 100).Select(i => $"line {i}\r\n"));

    /// <summary>Lines one notch moves by Windows' setting, on a view of that many rows.</summary>
    private static int Notch(int rows) => SystemParameters.WheelScrollLines < 0 ? rows - 1 : SystemParameters.WheelScrollLines;

    [Theory]
    [InlineData(TerminalMouseEncoding.Sgr, 0, false, false, 4, 5, ModifierKeys.None, Esc + "[<0;5;6M")]
    [InlineData(TerminalMouseEncoding.Sgr, 2, true, false, 4, 5, ModifierKeys.None, Esc + "[<2;5;6m")]
    [InlineData(TerminalMouseEncoding.Sgr, 1, false, true, 4, 5, ModifierKeys.Alt, Esc + "[<41;5;6M")]
    [InlineData(TerminalMouseEncoding.Sgr, 64, false, false, 299, 5, ModifierKeys.Control | ModifierKeys.Shift, Esc + "[<84;300;6M")]
    [InlineData(TerminalMouseEncoding.Default, 0, false, false, 4, 5, ModifierKeys.None, Esc + "[M %&")]
    [InlineData(TerminalMouseEncoding.Default, 0, true, false, 4, 5, ModifierKeys.None, Esc + "[M#%&")]
    [InlineData(TerminalMouseEncoding.Default, 0, false, false, 95, 5, ModifierKeys.None, null)]
    [InlineData(TerminalMouseEncoding.Utf8, 0, false, false, 199, 5, ModifierKeys.None, Esc + "[M \u00E8&")]
    [InlineData(TerminalMouseEncoding.Urxvt, 65, false, false, 4, 5, ModifierKeys.None, Esc + "[97;5;6M")]
    [InlineData(TerminalMouseEncoding.Urxvt, 0, true, false, 4, 5, ModifierKeys.None, Esc + "[35;5;6M")]
    public void Encoder_WritesReportsAsXterm(TerminalMouseEncoding encoding, int button, bool released, bool moved, int column, int row, ModifierKeys held, string? expected) =>
        Assert.Equal(expected, TerminalMouseEncoder.Encode(encoding, button, released, moved, column, row, held));

    [Fact]
    public void Wheel_AddsSmallTurnsUp_AndForgetsThemWhenItTurnsBack()
    {
        var wheel = new TerminalWheel();

        Assert.Equal([0, 1, 2], new[] { wheel.Add(30, 3), wheel.Add(30, 3), wheel.Add(60, 3) });
        Assert.Equal([0, -1], new[] { wheel.Add(-100, 1), wheel.Add(-20, 1) });
        wheel.Add(110, 1);
        Assert.Equal(0, wheel.Add(-110, 1));
    }

    [Fact]
    public void Program_GetsPressDragReleaseMoveAndWheel_AtAnyZoomAndSize() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(AllMoves);
        stage.Sent();
        foreach (double size in new[] { 13.0, 21.0 })
        {
            stage.View.TerminalFontSize = size;
            stage.Window.Width = 1000 - size * 10;
            await HiddenDesktop.SettleAsync();

            await stage.MoveAsync(stage.Cell(4, 5));
            Assert.Equal(Esc + "[<35;5;6M", stage.Sent());
            await stage.PressAsync(stage.Cell(4, 5), held: ModifierKeys.Control);
            Assert.Equal(Esc + "[<16;5;6M", stage.Sent());
            await stage.MoveAsync(stage.Cell(9, 6));
            Assert.Equal(Esc + "[<32;10;7M", stage.Sent());
            await stage.MoveAsync(stage.Cell(9, 6) + new Vector(1, 1));
            Assert.Equal(string.Empty, stage.Sent()); // the same cell

            // Held outside the terminal it stays with the program, at the nearest cell.
            await stage.MoveAsync(new Point(-20, 5));
            await stage.ReleaseAsync(new Point(-20, 5));
            Assert.Equal(Esc + "[<32;1;1M" + Esc + "[<0;1;1m", stage.Sent());

            await stage.MoveAsync(stage.Cell(2, 2));
            stage.Sent();
            await stage.PressAsync(stage.Cell(2, 2), MouseButton.Right);
            await stage.ReleaseAsync(stage.Cell(2, 2), MouseButton.Right);
            Assert.Equal(Esc + "[<2;3;3M" + Esc + "[<2;3;3m", stage.Sent());

            await stage.WheelAsync(stage.Cell(2, 2), 120);
            await stage.WheelAsync(stage.Cell(2, 2), -60);
            await stage.WheelAsync(stage.Cell(2, 2), -60);
            Assert.Equal(Esc + "[<64;3;3M" + Esc + "[<65;3;3M", stage.Sent());

            int column = stage.Session.Buffer.Columns - 1;
            int row = stage.Session.Buffer.Rows - 1;
            await stage.MoveAsync(stage.Cell(column, row));
            Assert.Equal($"{Esc}[<35;{column + 1};{row + 1}M", stage.Sent());
        }
    });

    [Fact]
    public void Program_ThatAskedOnlyForButtons_GetsNoMoves_AndDragModeOnlyThoseWithAButton() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(Esc + "[?1000;1006h");
        stage.Sent();
        await stage.MoveAsync(stage.Cell(1, 1));
        await stage.PressAsync(stage.Cell(1, 1));
        await stage.MoveAsync(stage.Cell(5, 1));
        await stage.ReleaseAsync(stage.Cell(5, 1));
        Assert.Equal(Esc + "[<0;2;2M" + Esc + "[<0;6;2m", stage.Sent());

        await stage.FeedAsync(Esc + "[?1002h");
        await stage.MoveAsync(stage.Cell(1, 1));
        await stage.PressAsync(stage.Cell(1, 1));
        await stage.MoveAsync(stage.Cell(5, 1));
        Assert.Equal(Esc + "[<0;2;2M" + Esc + "[<32;6;2M", stage.Sent());

        // The program lets the mouse go while a button is down.
        await stage.FeedAsync(Esc + "[?1002l");
        Assert.False(stage.View.IsMouseCaptured);
        await stage.ReleaseAsync(stage.Cell(5, 1));
        Assert.Equal(string.Empty, stage.Sent());
    });

    [Fact]
    public void Shift_SelectsTextInsteadOfGivingTheMouseToTheProgram() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(AllMoves + "hello world");
        stage.Sent();

        await stage.PressAsync(stage.Cell(0, 0), held: ModifierKeys.Shift);
        await stage.MoveAsync(stage.Cell(4, 0), ModifierKeys.Shift);
        await stage.ReleaseAsync(stage.Cell(4, 0), held: ModifierKeys.Shift);

        Assert.Equal("hello", stage.View.SelectedText);
        Assert.Equal(string.Empty, stage.Sent());
    });

    [Fact]
    public void AProgramThatEnds_LetsTheMouseGo() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(AllMoves);
        await stage.PressAsync(stage.Cell(4, 0));
        Assert.True(stage.View.IsMouseCaptured);

        ((QuietPtyFactory.Pty)QuietPtyFactory.Last!).Exit(1);
        await HiddenDesktop.SettleAsync();

        Assert.False(stage.View.IsMouseCaptured);
        Assert.Equal(TerminalMouseTracking.None, stage.Session.Buffer.MouseTracking);
        Assert.Contains("Process exited", stage.Session.Buffer.GetScreenText());
    });

    [Fact]
    public void Wheel_InTheAlternateScreen_SendsArrowsUnlessTheProgramSaysNo() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(Lines + Esc + "[?1049h");
        Assert.Equal(Visibility.Collapsed, stage.ScrollBar.Visibility);
        stage.Sent();
        int notch = Notch(stage.Session.Buffer.Rows);

        await stage.WheelAsync(stage.Cell(1, 1), 120);
        Assert.Equal(Repeat(Esc + "[A", notch), stage.Sent());
        await stage.FeedAsync(Esc + "[?1h");
        await stage.WheelAsync(stage.Cell(1, 1), -120);
        Assert.Equal(Repeat(Esc + "OB", notch), stage.Sent());
        await stage.FeedAsync(Esc + "[?1007l");
        await stage.WheelAsync(stage.Cell(1, 1), -120);
        Assert.Equal(string.Empty, stage.Sent());

        await stage.FeedAsync(Esc + "[?1049l");
        Assert.Equal(Visibility.Visible, stage.ScrollBar.Visibility);
    });

    [Fact]
    public void Wheel_InTheNormalScreen_ScrollsBack_AndCtrlZooms() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(Lines);
        (int top, int end, int rows) = stage.View.ScrollState;
        Assert.Equal(end, top);
        stage.Sent();

        await stage.WheelAsync(stage.Cell(1, 1), 120);
        Assert.Equal(end - Notch(rows), stage.View.ScrollState.Top);
        await stage.WheelAsync(stage.Cell(1, 1), -240);
        Assert.Equal(end, stage.View.ScrollState.Top);

        double size = stage.View.TerminalFontSize;
        await stage.WheelAsync(stage.Cell(1, 1), 120, ModifierKeys.Control);
        Assert.Equal(size + 1, stage.View.TerminalFontSize);
        Assert.Equal(string.Empty, stage.Sent());
    });

    [Fact]
    public void ScrollBar_ShowsOnlyWhenThereIsSomethingToScroll_AndMovesTheView() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync("one line\r\n");
        Assert.Equal(Visibility.Collapsed, stage.ScrollBar.Visibility);
        int columns = stage.Session.Buffer.Columns;

        await stage.FeedAsync(Lines);
        Assert.Equal(Visibility.Visible, stage.ScrollBar.Visibility);
        Assert.Equal(columns, stage.Session.Buffer.Columns);
        Assert.Equal(Visibility.Collapsed, stage.ToEnd.Visibility);
        (_, int end, int rows) = stage.View.ScrollState;
        Point thumb = stage.ScrollBar.Track.Thumb.TranslatePoint(new Point(3, 5), stage.View);
        double right = stage.View.Grid.Origin.X + columns * stage.View.Grid.Cell.Width;
        Assert.True(stage.ScrollBar.TranslatePoint(default, stage.View).X >= right, "The scroll bar covers text.");

        // Beside the thumb: a page. On it: as far as it is dragged.
        await stage.PressAsync(new Point(thumb.X, 8));
        await stage.ReleaseAsync(new Point(thumb.X, 8));
        Assert.Equal(end - rows + 1, stage.View.ScrollState.Top);
        Assert.Equal(Visibility.Visible, stage.ToEnd.Visibility);
        thumb = stage.ScrollBar.Track.Thumb.TranslatePoint(new Point(3, 5), stage.View);
        await stage.PressAsync(thumb);
        await stage.MoveAsync(new Point(thumb.X, thumb.Y - 60));
        await stage.MoveAsync(new Point(thumb.X, -400));
        await stage.ReleaseAsync(new Point(thumb.X, -400));
        Assert.Equal(0, stage.View.ScrollState.Top);

        await stage.WheelAsync(new Point(thumb.X, 40), -120);
        Assert.Equal(Notch(rows), stage.View.ScrollState.Top);

        Point button = stage.ToEnd.TranslatePoint(new Point(stage.ToEnd.ActualWidth / 2, stage.ToEnd.ActualHeight / 2), stage.View);
        await stage.PressAsync(button);
        await stage.ReleaseAsync(button);
        Assert.Equal(end, stage.View.ScrollState.Top);
        Assert.Equal(Visibility.Collapsed, stage.ToEnd.Visibility);
        Assert.True(stage.View.IsKeyboardFocused);
    });

    [Fact]
    public void NewOutput_LeavesTheViewWhereItIs_AlsoWhenOldLinesAreDropped_AndTypingGoesToTheEnd() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(string.Concat(Enumerable.Range(1, 5200).Select(i => $"line {i}\r\n")));
        stage.View.ScrollToLine(1000);
        string first = stage.Session.Buffer.GetLineText(stage.View.ScrollState.Top);

        await stage.FeedAsync(Lines + Lines);

        Assert.True(stage.Session.Buffer.LinesDropped > 0);
        Assert.Equal(first, stage.Session.Buffer.GetLineText(stage.View.ScrollState.Top));
        await HiddenDesktop.TypeAsync(stage.Window, "x");
        Assert.Equal(stage.View.ScrollState.End, stage.View.ScrollState.Top);

        // Cleared by the program while scrolled up: the view follows again.
        stage.View.ScrollToLine(10);
        await stage.FeedAsync(Esc + "[3J");
        await stage.FeedAsync(Lines);
        Assert.Equal(stage.View.ScrollState.End, stage.View.ScrollState.Top);
    });

    [Fact]
    public void Selection_TakesWordsLinesAndPlacesPastTheEdge() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(Lines + "one two-three (x) \u4E2D\u6587");
        int row = stage.Session.Buffer.CursorY;

        await Click(stage, 6, row, 2);
        Assert.Equal("two-three", stage.View.SelectedText);
        await Click(stage, 15, row, 2);
        Assert.Equal("x", stage.View.SelectedText);
        await Click(stage, 21, row, 2); // the right half of a wide character
        Assert.Equal("\u4E2D\u6587", stage.View.SelectedText);
        await Click(stage, 3, row - 1, 3);
        Assert.Equal("line 100", stage.View.SelectedText);
        await Click(stage, 9, row, 1);
        Assert.Equal(string.Empty, stage.View.SelectedText);

        await stage.PressAsync(stage.Cell(2, 3));
        await stage.MoveAsync(new Point(stage.Cell(2, 0).X, -30));
        int top = stage.View.ScrollState.Top;
        for (int i = 0; i < 100 && stage.View.ScrollState.Top > top - 4; i++)
        {
            await Task.Delay(20); // the mouse rests above the terminal
        }

        await stage.ReleaseAsync(new Point(stage.Cell(2, 0).X, -30));
        Assert.True(stage.View.ScrollState.Top <= top - 4, "The view did not scroll.");
        int length = stage.View.SelectedText.Split('\n').Length;
        Assert.True(length > 7, $"{length} lines selected");
        await Task.Delay(120);
        Assert.Equal(length, stage.View.SelectedText.Split('\n').Length);
    });

    [Fact]
    public void Links_OpenWithCtrlClick_AndOnlyWebAddresses() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await stage.FeedAsync(AllMoves + "see (https://example.com/a?b=1). file:///c:/x.exe\r\n" +
            Esc + "]8;id=1;https://example.com/marked" + Esc + "\\marked" + Esc + "]8;;" + Esc + "\\ " +
            Esc + "]8;;file:///c:/windows/system32/calc.exe" + Esc + "\\bad" + Esc + "]8;;" + Esc + "\\");
        stage.Sent();

        await stage.PressAsync(stage.Cell(10, 0)); // without Ctrl it is the program's click
        await stage.ReleaseAsync(stage.Cell(10, 0));
        Assert.Empty(stage.Opened);
        await stage.MoveAsync(stage.Cell(11, 0), ModifierKeys.Control);
        Assert.Same(Cursors.Hand, stage.View.Cursor);
        await stage.PressAsync(stage.Cell(12, 0), held: ModifierKeys.Control);
        await stage.ReleaseAsync(stage.Cell(12, 0));
        await stage.PressAsync(stage.Cell(2, 1), held: ModifierKeys.Control);
        await stage.ReleaseAsync(stage.Cell(2, 1));
        await stage.PressAsync(stage.Cell(40, 0), held: ModifierKeys.Control);
        await stage.ReleaseAsync(stage.Cell(40, 0));
        await stage.PressAsync(stage.Cell(8, 1), held: ModifierKeys.Control);
        await stage.ReleaseAsync(stage.Cell(8, 1));

        Assert.Equal(["https://example.com/a?b=1", "https://example.com/marked"], stage.Opened);
        Assert.Same(Cursors.Arrow, stage.View.Cursor);
    });

    [Fact]
    public void Links_WrittenOverTwoLines_AreOneAddress()
    {
        var buffer = new TerminalScreenBuffer(20, 5);
        buffer.Feed("go https://example.com/one/two/three now\r\nhttps://b.org");

        Assert.Equal(new TerminalLink("https://example.com/one/two/three", 0, 3, 1, 15), TerminalLinks.Find(buffer, 0, 5));
        Assert.Equal("https://example.com/one/two/three", TerminalLinks.Find(buffer, 1, 15)?.Address);
        Assert.Null(TerminalLinks.Find(buffer, 1, 17));
        Assert.Equal("https://b.org", TerminalLinks.Find(buffer, 2, 0)?.Address);
        Assert.Null(TerminalLinks.Find(buffer, 0, 1));
    }

    [Fact]
    public void Focus_IsToldToTheProgramThatAsks() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        Keyboard.ClearFocus();
        await stage.FeedAsync(Esc + "[?1004h");
        stage.Sent();
        stage.View.Focus();
        Assert.Equal(Esc + "[I", stage.Sent());
        Keyboard.ClearFocus();
        Assert.Equal(Esc + "[O", stage.Sent());
        await stage.FeedAsync(Esc + "[?1004l");
        stage.View.Focus();
        Assert.Equal(string.Empty, stage.Sent());
    });

    [Fact]
    public void APictureInParts_IsShownWhenItIsReady_OrAfterAMoment() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle); // what opening it still draws
        int shown = 0;
        stage.View.ViewChanged += (_, _) => shown++;

        var time = System.Diagnostics.Stopwatch.StartNew();
        await stage.FeedAsync(Esc + "[?2026hhalf");
        int early = shown;
        Assert.True(early == 0 || time.ElapsedMilliseconds >= 100, "The half picture was shown at once."); // on a busy computer the moment may be over
        await stage.FeedAsync("whole" + Esc + "[?2026l");
        Assert.Equal(early + 1, shown);
        int whole = shown;

        await stage.FeedAsync(Esc + "[?2026hnever finished");
        for (int i = 0; i < 100 && shown == whole; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(whole + 1, shown);
    });

    private static async Task Click(TerminalStage stage, int column, int row, int times)
    {
        // Elsewhere first, so that it is not counted with the click before.
        await stage.PressAsync(stage.Cell(60, 1));
        await stage.ReleaseAsync(stage.Cell(60, 1));
        for (int i = 0; i < times; i++)
        {
            await stage.PressAsync(stage.Cell(column, row));
            await stage.ReleaseAsync(stage.Cell(column, row));
        }
    }

    private static string Repeat(string text, int times) => string.Concat(Enumerable.Repeat(text, times));
}
