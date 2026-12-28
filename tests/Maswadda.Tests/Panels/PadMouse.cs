using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Panels;

/// <summary>A mouse for a window on the hidden desktop: messages posted to that window only. The user's mouse is not touched.</summary>
internal sealed class PadMouse(Window window)
{
    private bool _isDown;

    public Task MoveAsync(Point to) => PostAsync(0x0200, to);

    public async Task DownAsync(Point at)
    {
        await MoveAsync(at);
        _isDown = true;
        await PostAsync(0x0201, at);
    }

    public Task UpAsync(Point at)
    {
        _isDown = false;
        return PostAsync(0x0202, at);
    }

    public async Task DragAsync(Point from, Point to)
    {
        await DownAsync(from);
        await MoveAsync(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
        await MoveAsync(to);
        await UpAsync(to);
    }

    /// <summary>Both clicks are posted before the first is handled: Windows counts by the time of the posts.</summary>
    public async Task DoubleClickAsync(Point at)
    {
        await MoveAsync(at);
        foreach (uint message in new uint[] { 0x0201, 0x0202, 0x0201, 0x0202 })
        {
            Post(message, at, message == 0x0201);
        }

        await HiddenDesktop.SettleAsync();
    }

    public void Post(uint message, Point at, bool isDown)
    {
        var keys = new byte[256];
        keys[0x01] = (byte)(isDown ? 0x80 : 0);
        _ = SetKeyboardState(keys);
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        nint handle = new WindowInteropHelper(window).Handle;
        _ = SetCapture(handle); // or WPF asks Windows whose window is under the user's mouse
        _ = PostMessageW(handle, message, isDown ? 1 : 0, (((int)Math.Round(at.Y * dpi.DpiScaleY) & 0xFFFF) << 16) | ((int)Math.Round(at.X * dpi.DpiScaleX) & 0xFFFF));
    }

    private async Task PostAsync(uint message, Point at)
    {
        Post(message, at, _isDown);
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
