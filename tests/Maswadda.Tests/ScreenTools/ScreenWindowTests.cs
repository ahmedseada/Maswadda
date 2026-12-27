using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Maswadda.App.ScreenTools;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ScreenTools;

/// <summary>
/// The real windows of the screen tools, on a desktop that nobody sees. The mouse and the keys are messages sent to them; the user's
/// mouse is not touched and the user's screen is never read.
/// </summary>
[Collection(PauseTests.Name)]
public sealed class ScreenWindowTests(ITestOutputHelper output)
{
    private const uint Move = 0x0200, Down = 0x0201, Up = 0x0202, RightUp = 0x0205, KeyDown = 0x0100, Activate = 0x0006;
    private const int Left = 0x25, Top = 0x26, Right = 0x27, Escape = 0x1B;

    [Fact]
    public void Measuring_CoversAllScreensInRealPixels_AndGoesOnUntilEscape() => HiddenDesktop.Run(async () =>
    {
        var picker = new ScreenPicker();
        Task<PixelLine?> picking = picker.PickAsync(ScreenPickKind.Measure);
        ScreenPicker.Session open = picker.Open!;
        Assert.True(AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(open.Handle), -4)); // so Windows gives it the pixels of each screen, whatever its scaling
        nint before = SetThreadDpiAwarenessContext(-4);
        Assert.True(GetWindowRect(open.Handle, out Area covered));
        _ = SetThreadDpiAwarenessContext(before);
        Assert.Equal(open.Screens, new PixelRect(covered.Left, covered.Top, covered.Right - covered.Left, covered.Bottom - covered.Top));
        output.WriteLine($"all screens: {open.Screens}");

        Send(open, Move, 50, 60);
        Assert.Contains(Texts(open), t => t.StartsWith("Drag to measure", StringComparison.Ordinal));
        Send(open, Down, 100, 200);
        Send(open, Move, 399, 599);
        Assert.Equal(["300 × 400 px", "Distance 500 px"], Texts(open));
        SendMessageW(open.Handle, KeyDown, Right, 0);
        SendMessageW(open.Handle, KeyDown, Top, 0);
        Assert.Equal("301 × 399 px", Texts(open)[0]);
        Send(open, Up, 399, 599);
        Assert.False(picking.IsCompleted); // it stays on the screen
        SendMessageW(open.Handle, KeyDown, Left, 0);
        SendMessageW(open.Handle, KeyDown, Left, 0);
        Assert.Equal("299 × 399 px", Texts(open)[0]);
        SendMessageW(open.Handle, KeyDown, Escape, 0);
        PixelLine line = (await picking)!.Value;
        Assert.Equal((299, 399), (line.Width, line.Height));
        Assert.Equal(new PixelPoint(open.Screens.Left + 100, open.Screens.Top + 200), line.From);
        Assert.False(IsWindow(open.Handle));
        Assert.Null(picker.Open);
    });

    [Fact]
    public void AnArea_IsTakenWhenTheButtonIsUp_AndCanBeGivenUp() => HiddenDesktop.Run(async () =>
    {
        var picker = new ScreenPicker();
        Task<PixelLine?> picking = picker.PickAsync(ScreenPickKind.Area);
        Assert.Null(await picker.PickAsync(ScreenPickKind.Area)); // one at a time
        Send(picker.Open!, Down, 500, 400);
        Send(picker.Open!, Move, 21, 11);
        Assert.Equal(["480 × 390 px"], Texts(picker.Open!));
        Send(picker.Open!, Up, 21, 11);
        Assert.Equal((480, 390), ((await picking)!.Value.Width, (await picking)!.Value.Height));

        foreach (Action<ScreenPicker.Session> giveUp in (Action<ScreenPicker.Session>[])
        [
            s => SendMessageW(s.Handle, KeyDown, Escape, 0), s => Send(s, RightUp, 5, 5),
            s => { SendMessageW(s.Handle, Activate, 1, 0); SendMessageW(s.Handle, Activate, 0, 0); } // another program comes to the front
        ])
        {
            picking = picker.PickAsync(ScreenPickKind.Area);
            Send(picker.Open!, Down, 10, 10);
            Send(picker.Open!, Move, 200, 200);
            giveUp(picker.Open!);
            Assert.Null(await picking);
        }

        using var stop = new CancellationTokenSource();
        picking = picker.PickAsync(ScreenPickKind.Area, stop.Token);
        await stop.CancelAsync();
        Assert.Null(await picking);
    });

    [Fact]
    public void TheFrameAndTheBar_AreOutsideTheArea_TakeNoFocus_AndStop() => HiddenDesktop.Run(async () =>
    {
        int stops = 0;
        var area = new PixelRect(200, 150, 400, 260);
        var sign = new RecordingSign(area, () => stops++);
        sign.ShowTime(TimeSpan.FromSeconds(7.4), TimeSpan.FromSeconds(30));
        Assert.Contains(SmallCard.In<TextBlock>(sign.BarWindow), t => t.Text == "0:07");
        nint bar = new WindowInteropHelper(sign.BarWindow).Handle;
        PixelRect at = sign.BarWindow.Place;
        Assert.False(area.Touches(at));
        Assert.InRange(at.Width, 100, 400);
        Assert.NotEqual(0, GetWindowLongPtrW(bar, -20) & 0x08000000);
        output.WriteLine($"bar at {at.Left}, {at.Top}; left out of pictures by Windows: {sign.BarWindow.IsLeftOut}");
        SmallCard.In<Button>(sign.BarWindow).Single().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(1, stops);
        await HiddenDesktop.SettleAsync();
        CardPictures.Save((FrameworkElement)sign.BarWindow.Content, "recording-bar", 2);
        sign.Dispose();
        Assert.False(IsWindow(bar));
    });

    /// <summary>The copying itself, with a window of the test in the place of the screen.</summary>
    [Fact]
    public void ACopy_HasTheColoursOfItsSource_AlsoWhenItIsMadeSmaller() => HiddenDesktop.Run(async () =>
    {
        const int Width = 400;
        const int Height = 300;
        using var window = new HwndSource(new HwndSourceParameters("Copied", Width, Height) { WindowStyle = unchecked((int)0x90000000), PositionX = 0, PositionY = 0 });
        await HiddenDesktop.SettleAsync();
        nint paint = GetDC(window.Handle);
        Fill(paint, 0, Width / 2, 0x003C1EC8); // red 200, green 30, blue 60
        Fill(paint, Width / 2, Width, 0x00FA5A14);
        _ = ReleaseDC(window.Handle, paint);
        foreach (int part in (int[])[1, 2])
        {
            int across = Width / part;
            using IScreenPictures pictures = new GdiScreenSource { Window = window.Handle }.Open(new(0, 0, Width, Height), across, Height / part);
            byte[] pixels = new byte[across * (Height / part) * 4];
            Assert.True(pictures.TryTake(pixels));
            Assert.Equal((60, 30, 200), At(pixels, across, 0.25));
            Assert.Equal((250, 90, 20), At(pixels, across, 0.75));
        }

        static void Fill(nint paint, int left, int right, int color)
        {
            nint brush = CreateSolidBrush(color);
            var area = new Area { Left = left, Right = right, Bottom = Height };
            _ = FillRect(paint, ref area, brush);
            _ = DeleteObject(brush);
        }

        static (int, int, int) At(byte[] pixels, int across, double x)
        {
            int at = ((pixels.Length / 4 / across / 2 * across) + (int)(across * x)) * 4;
            return (pixels[at], pixels[at + 1], pixels[at + 2]);
        }
    });

    [Fact]
    public void Measuring_DoesNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        // The user presses Measure in a window, so the first window of the program is not part of it.
        var maswadda = new Window { Content = new TextBlock { Text = "Maswadda" }, Width = 300, Height = 200, ShowInTaskbar = false };
        maswadda.Show();
        await HiddenDesktop.SettleAsync();
        var picker = new ScreenPicker();
        for (int round = 0; round < 3; round++)
        {
            Task<PixelLine?> picking = Task.FromResult<PixelLine?>(null);
            TimeSpan opening = await UiPause.LongestAsync(async () =>
            {
                picking = picker.PickAsync(ScreenPickKind.Measure);
                await Task.Delay(100);
            });
            TimeSpan dragging = await UiPause.LongestAsync(async () =>
            {
                Send(picker.Open!, Down, 10, 10);
                for (int i = 0; i < 100; i++)
                {
                    Send(picker.Open!, Move, 10 + (i * 9), 10 + (i * 6));
                    await Task.Delay(5);
                }

                SendMessageW(picker.Open!.Handle, KeyDown, Escape, 0);
                await picking;
            });
            output.WriteLine($"round {round + 1}: opening {opening.TotalMilliseconds:0} ms, dragging {dragging.TotalMilliseconds:0} ms");
            Assert.True(opening < UiPause.Allowed && dragging < UiPause.Allowed);
        }

        maswadda.Close();
    });

    [Fact]
    public void Pictures() => HiddenDesktop.Run(async () =>
    {
        var picker = new ScreenPicker();
        foreach (ScreenPickKind kind in Enum.GetValues<ScreenPickKind>())
        {
            Task<PixelLine?> picking = picker.PickAsync(kind);
            Send(picker.Open!, Move, 100, 100);
            await SaveAsync($"sign-{kind}-start");
            Send(picker.Open!, Down, 100, 100);
            Send(picker.Open!, Move, 739, 579);
            await SaveAsync($"sign-{kind}-drag");
            if (kind == ScreenPickKind.Measure)
            {
                Send(picker.Open!, Up, 739, 579);
                await SaveAsync($"sign-{kind}-done");
            }

            SendMessageW(picker.Open!.Handle, KeyDown, Escape, 0);
            await picking;
        }

        async Task SaveAsync(string name)
        {
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)picker.Open!.Sign.Content, name, 2);
        }
    });

    private static List<string> Texts(ScreenPicker.Session open) =>
        [.. SmallCard.In<TextBlock>(open.Sign).Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text)];

    /// <summary>As Windows says it: from the corner of the window, 16 bits each.</summary>
    private static void Send(ScreenPicker.Session open, uint message, int x, int y) => SendMessageW(open.Handle, message, 0, (y << 16) | (x & 0xFFFF));

    [StructLayout(LayoutKind.Sequential)]
    private struct Area
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Area area);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int FillRect(nint dc, ref Area area, nint brush);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateSolidBrush(int color);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindowDpiAwarenessContext(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint a, nint b);
}
