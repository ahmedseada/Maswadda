using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Maswadda.App.Terminal;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Terminal;

/// <summary>The terminal panel in a window on the hidden desktop, with a mouse and keys of its own. Never copies or pastes: the clipboard is the user's.</summary>
internal sealed class TerminalStage : IDisposable
{
    private readonly TerminalSessionService? _service;
    private readonly TerminalSession? _session;
    private bool _leftIsDown;

    private TerminalStage(Window window, IntegratedTerminalPanel panel, TerminalSessionService service)
        : this(window, (TerminalSurface)panel.FindName("Surface"))
    {
        (Panel, _service, _session) = (panel, service, service.ActiveSession);
    }

    /// <summary>The terminal of a card, whose window and shells are the test's own.</summary>
    public TerminalStage(Window window, TerminalSurface surface)
    {
        Window = window;
        View = surface.View;
        ScrollBar = (ScrollBar)surface.FindName("TerminalScroll");
        ToEnd = (FrameworkElement)surface.FindName("ScrollToEndHost");
    }

    /// <summary>The web addresses that a click would have opened in the browser.</summary>
    public IReadOnlyList<string> Opened { get; private init; } = [];

    public Window Window { get; }

    public IntegratedTerminalPanel Panel { get; } = null!;

    public AnsiTerminalControl View { get; }

    public ScrollBar ScrollBar { get; }

    public FrameworkElement ToEnd { get; }

    public TerminalSession Session => _session ?? View.Session!;

    /// <summary>What starts the quiet shells of the panel; a test that shows another service sets its own.</summary>
    public QuietPtyFactory? Shells { get; set; }

    public QuietPtyFactory.Pty Shell => Shells!.Last!;

    public static async Task<TerminalStage> OpenAsync(IPseudoTerminalFactory? factory = null, string theme = "Dark", double width = 900, double height = 420)
    {
        factory ??= new QuietPtyFactory();
        var environment = new SystemShellEnvironment();
        var service = new TerminalSessionService(new ShellProfileCatalog(environment), factory, _ => null);
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        service.CreateSession(new ShellProfile(TerminalShellKind.Cmd, "Command Prompt", "CMD", cmd, string.Empty), Path.GetTempPath());
        var window = new Window { Left = 0, Top = 0, Resources = ElementScreen.LoadResources(theme), Width = width, Height = height, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = true };
        var opened = new List<string>();
        var panel = new IntegratedTerminalPanel { Visibility = Visibility.Visible, OpenAddress = opened.Add };
        window.Content = panel;
        window.Show();
        window.Activate();
        panel.Initialize(service);
        panel.FocusTerminal();
        await Eventually.TrueAsync(() => factory is not QuietPtyFactory { Last: null }); // a shell starts in the background
        await HiddenDesktop.SettleAsync();
        return new TerminalStage(window, panel, service) { Opened = opened, Shells = factory as QuietPtyFactory };
    }

    public async Task FeedAsync(string output)
    {
        Shell.Show(output);
        await HiddenDesktop.SettleAsync();
    }

    /// <summary>What the program was sent since the last call.</summary>
    public string Sent() => Shell.TakeSent();

    /// <summary>The middle of a cell, in the terminal.</summary>
    public Point Cell(int column, int row) =>
        new(View.Grid.Origin.X + (column + 0.5) * View.Grid.Cell.Width, View.Grid.Origin.Y + (row + 0.5) * View.Grid.Cell.Height);

    public Task MoveAsync(Point to, ModifierKeys held = ModifierKeys.None) => PostAsync(0x0200, to, _leftIsDown ? 1 : 0, held);

    public Task PressAsync(Point at, MouseButton button = MouseButton.Left, ModifierKeys held = ModifierKeys.None)
    {
        _leftIsDown |= button == MouseButton.Left;
        return PostAsync(button == MouseButton.Left ? 0x0201u : button == MouseButton.Right ? 0x0204u : 0x0207u, at, button == MouseButton.Left ? 1 : button == MouseButton.Right ? 2 : 0x10, held);
    }

    public Task ReleaseAsync(Point at, MouseButton button = MouseButton.Left, ModifierKeys held = ModifierKeys.None)
    {
        _leftIsDown &= button != MouseButton.Left;
        return PostAsync(button == MouseButton.Left ? 0x0202u : button == MouseButton.Right ? 0x0205u : 0x0208u, at, 0, held);
    }

    /// <summary>Clicks quickly on the same place. All are posted before the first one is handled: Windows counts by the time of the posts.</summary>
    public async Task ClickAsync(Point at, int times)
    {
        for (int i = 0; i < times; i++)
        {
            Post(0x0201, at, 1, ModifierKeys.None);
            Post(0x0202, at, 0, ModifierKeys.None);
        }

        await HiddenDesktop.SettleAsync();
    }

    public Task WheelAsync(Point at, int delta, ModifierKeys held = ModifierKeys.None) => PostAsync(0x020A, at, delta << 16, held);

    private async Task PostAsync(uint message, Point at, nint wParam, ModifierKeys held)
    {
        Post(message, at, wParam, held);
        await HiddenDesktop.SettleAsync();
        Hold(ModifierKeys.None);
    }

    private void Post(uint message, Point at, nint wParam, ModifierKeys held)
    {
        Hold(held);
        Point client = View.TranslatePoint(at, Window);
        var dpi = VisualTreeHelper.GetDpi(Window);
        var pixel = new NativePoint { X = (int)Math.Round(client.X * dpi.DpiScaleX), Y = (int)Math.Round(client.Y * dpi.DpiScaleY) };
        nint handle = new WindowInteropHelper(Window).Handle;
        _ = SetCapture(handle); // or WPF asks Windows whose window is under the user's mouse
        nint place = ((pixel.Y & 0xFFFF) << 16) | (pixel.X & 0xFFFF);
        if (message == 0x020A)
        {
            // Goes to the place first, and gives its own place on the screen, not in the window.
            _ = PostMessageW(handle, 0x0200, 0, place);
            _ = ClientToScreen(handle, ref pixel);
            place = ((pixel.Y & 0xFFFF) << 16) | (pixel.X & 0xFFFF);
        }

        _ = PostMessageW(handle, message, wParam, place);
    }

    /// <summary>A key as Windows posts it, with modifiers held on this thread only.</summary>
    public async Task KeyAsync(Key key, ModifierKeys held = ModifierKeys.None)
    {
        Hold(held);
        nint handle = new WindowInteropHelper(Window).Handle;
        bool system = held == ModifierKeys.Alt;
        _ = PostMessageW(handle, system ? 0x0104u : 0x0100u, KeyInterop.VirtualKeyFromKey(key), system ? 0x20000001 : 1);
        await HiddenDesktop.SettleAsync();
        Hold(ModifierKeys.None);
    }

    private void Hold(ModifierKeys held)
    {
        var keys = new byte[256];
        keys[0x01] = (byte)(_leftIsDown ? 0x80 : 0);
        void Down(ModifierKeys modifier, int key, int left)
        {
            keys[key] = keys[left] = (byte)((held & modifier) != 0 ? 0x80 : 0);
        }

        Down(ModifierKeys.Shift, 0x10, 0xA0);
        Down(ModifierKeys.Control, 0x11, 0xA2);
        Down(ModifierKeys.Alt, 0x12, 0xA4);
        _ = SetKeyboardState(keys);
    }

    public void Dispose()
    {
        Panel?.Detach();
        _service?.Dispose();
        Window.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCapture(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}

/// <summary>A shell that says only what the test tells it to, and keeps what it is sent.</summary>
internal sealed class QuietPtyFactory : IPseudoTerminalFactory
{
    public Pty? Last { get; private set; }

    public List<Pty> All { get; } = [];

    public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows)
    {
        Last = new Pty { Spec = spec, Columns = columns };
        All.Add(Last);
        return Last;
    }

    internal sealed class Pty : IPseudoTerminal
    {
        private readonly StringBuilder _sent = new();

        public event Action<byte[], int>? OutputReceived;

        public event Action<int>? Exited;

        public int ProcessId => 0;

        public required TerminalLaunchSpec Spec { get; init; }

        public int Columns { get; set; }

        public bool IsDisposed { get; private set; }

        public void StartReading()
        {
        }

        public void Show(string output)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(output);
            OutputReceived?.Invoke(bytes, bytes.Length);
        }

        public void Exit(int code) => Exited?.Invoke(code);

        public string TakeSent()
        {
            string sent = _sent.ToString();
            _sent.Clear();
            return sent;
        }

        public void Write(byte[] data) => _sent.Append(Encoding.UTF8.GetString(data));

        public void Resize(short columns, short rows) => Columns = columns;

        public void Dispose() => IsDisposed = true;
    }
}
