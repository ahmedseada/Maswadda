using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// Runs a test with real windows on a Windows desktop of its own, which is never on the screen. Its windows can have the
/// keyboard, and keys are posted to them as Windows does; the user's screen, focus, keyboard and clipboard are not touched.
/// </summary>
internal static class HiddenDesktop
{
    private const uint AllAccess = 0x01FF;
    private const uint KeyDown = 0x0100;
    private const uint KeyUp = 0x0101;
    private const uint SystemKeyDown = 0x0104;
    private const uint Char = 0x0102;

    public static void Run(Func<Task> work)
    {
        ExceptionDispatchInfo? failure = null;
        var over = new ManualResetEventSlim();
        TestThread? test = TestThread.OfThisTest;
        ThreadStart start = parameter =>
        {
            nint desktop = CreateDesktopW($"MaswaddaTests_{Guid.NewGuid():N}", 0, 0, 0, AllAccess, 0);
            try
            {
                // Without a desktop of its own the thread must not open a window: it would be on the user's screen.
                if (desktop == 0 || !SetThreadDesktop(desktop))
                {
                    throw new Win32Exception();
                }

                Marshal.ThrowExceptionForHR(OleInitialize(0));
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                IDisposable? loan = test?.LendTo(dispatcher);

                // The test is over here. Taking the thread's windows apart comes after it, and now and then Windows' text
                // services never come back from that.
                dispatcher.ShutdownStarted += (_, _) =>
                {
                    loan?.Dispose();
                    over.Set();
                };
                _ = RunAsync(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                over.Set();
                if (desktop != 0)
                {
                    _ = CloseDesktop(desktop);
                }
            }

            return 0;
        };
        _ = GCHandle.Alloc(start); // Windows holds it until the thread has ended, which nobody waits for

        // Not a .NET thread: COM gives those a window at once, and a thread with a window can't change its desktop.
        nint thread = CreateThread(0, 0, start, 0, 0, 0);
        if (thread == 0)
        {
            throw new Win32Exception();
        }

        _ = CloseHandle(thread);
        over.Wait();
        failure?.Throw();

        async Task RunAsync(Dispatcher dispatcher)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }
    }

    /// <summary>Ctrl and Shift, held down for the clicks and keys of this thread until it is set back.</summary>
    [field: ThreadStatic]
    public static ModifierKeys Held { get; set; }

    /// <summary>Types into whatever has the keyboard in <paramref name="window"/>.</summary>
    public static async Task TypeAsync(Window window, string text)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        foreach (char c in text)
        {
            ReleaseKeys();
            _ = PostMessageW(handle, Char, c, 1);
            await SettleAsync();
        }
    }

    public static async Task PressAsync(Window window, Key key, bool withAlt = false)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        nint code = KeyInterop.VirtualKeyFromKey(key);
        ReleaseKeys(withAlt);
        _ = PostMessageW(handle, withAlt ? SystemKeyDown : KeyDown, code, withAlt ? 0x20000001 : 1);
        await SettleAsync();
        _ = PostMessageW(handle, KeyUp, code, unchecked((nint)0xC0000001));
        await SettleAsync();
        ReleaseKeys();
    }

    /// <summary>A click of the right button in the middle of <paramref name="on"/>, with the messages that Windows sends.</summary>
    public static Task RightClickAsync(FrameworkElement on) => SendAsync(on, (0x0204, 2), (0x0205, 0));

    /// <summary>A click of the left button in the middle of <paramref name="on"/>, also in an open menu.</summary>
    public static Task ClickAsync(FrameworkElement on) => SendAsync(on, (0x0201, 1), (0x0202, 0));

    public static Task DoubleClickAsync(FrameworkElement on) => SendAsync(on, (0x0201, 1), (0x0202, 0), (0x0203, 1), (0x0202, 0));

    /// <summary>Only moves the mouse there.</summary>
    public static Task HoverAsync(FrameworkElement on) => SendAsync(on);

    private static async Task SendAsync(FrameworkElement on, params (uint Message, nint Held)[] messages)
    {
        var source = (HwndSource)PresentationSource.FromVisual(on)!;
        Point at = on.TranslatePoint(new Point(on.ActualWidth / 2, on.ActualHeight / 2), (UIElement)source.RootVisual);
        DpiScale dpi = VisualTreeHelper.GetDpi(source.RootVisual);
        nint place = ((int)Math.Round(at.Y * dpi.DpiScaleY) << 16) | ((int)Math.Round(at.X * dpi.DpiScaleX) & 0xFFFF);
        Point screen = source.RootVisual.PointToScreen(at);
        for (int i = 0; i < 100 && !source.IsDisposed && WindowFromPoint(((long)(int)screen.Y << 32) | (uint)(int)screen.X) != source.Handle; i++)
        {
            await Task.Delay(20); // clicks go through a menu to what is below while it slides open
        }

        await PostAsync((0x0200, 0)); // the hover first, with what it shows

        // The rest at once: a layout between two of them would make WPF ask Windows where the user's real mouse is.
        await PostAsync([(0x0200, 0), .. messages]);
        ReleaseKeys();

        async Task PostAsync(params (uint Message, nint Held)[] all)
        {
            if (source.IsDisposed)
            {
                return;
            }

            ReleaseKeys(isPressed: all.Any(m => m.Held == 1)); // a button asks Windows whether the mouse is still down
            if (GetCapture() != source.Handle) // an open menu has it, and would lose it
            {
                _ = SetCapture(source.Handle); // or WPF asks Windows whose window is under the user's mouse
            }

            foreach ((uint message, nint held) in all)
            {
                _ = PostMessageW(source.Handle, message, held, place);
            }

            await SettleAsync();
        }
    }

    /// <summary>Windows also tells this thread which keys the user holds at the real keyboard, such as Alt. Only this thread forgets them.</summary>
    private static void ReleaseKeys(bool exceptAlt = false, bool isPressed = false)
    {
        var keys = new byte[256];
        keys[0x01] = isPressed ? (byte)0x80 : (byte)0;
        keys[0x12] = keys[0xA4] = exceptAlt ? (byte)0x80 : (byte)0;
        keys[0x11] = keys[0xA2] = Holds(ModifierKeys.Control);
        keys[0x10] = keys[0xA0] = Holds(ModifierKeys.Shift);
        _ = SetKeyboardState(keys);

        static byte Holds(ModifierKeys key) => Held.HasFlag(key) ? (byte)0x80 : (byte)0;
    }

    public static async Task SettleAsync()
    {
        await Task.Delay(1); // lets the posted message in
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCapture(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetCapture();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint WindowFromPoint(long point);

    private delegate uint ThreadStart(nint parameter);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint CreateThread(nint security, nuint stack, ThreadStart start, nint parameter, uint flags, nint id);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleInitialize(nint reserved);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
