using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Maswadda.App.Behaviors;

/// <summary>
/// Keeps every Maswadda window inside the usable part of its screen, so its title bar and Close button can always be
/// reached. A window asks for a size in 96-dpi units: 880 high is 1100 pixels at 125 % scaling, taller than a 1080p
/// screen, and a centred window then opens with its title bar above the top edge.
/// </summary>
public static class WindowFit
{
    private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached("IsAttached", typeof(bool), typeof(WindowFit), new PropertyMetadata(false));

    private static bool _registered;

    /// <summary>Applies to every window of the app, also ones added later.</summary>
    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        // Loaded is not raised for a class handler alone, so the first layout attaches it to the window itself.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnSizeChanged));
    }

    /// <summary><paramref name="window"/> made no larger than <paramref name="workArea"/> and moved fully inside it.</summary>
    public static Rect Fit(Rect window, Rect workArea)
    {
        double width = Math.Min(window.Width, workArea.Width);
        double height = Math.Min(window.Height, workArea.Height);
        return new Rect(
            Math.Clamp(window.Left, workArea.Left, workArea.Right - width),
            Math.Clamp(window.Top, workArea.Top, workArea.Bottom - height),
            width,
            height);
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }

        if (!(bool)window.GetValue(IsAttachedProperty))
        {
            window.SetValue(IsAttachedProperty, true);
            if (window.IsLoaded)
            {
                OnLoaded(window, e);
            }
            else
            {
                window.Loaded += OnLoaded;
            }
        }
        else if (window is { IsLoaded: true, WindowState: WindowState.Normal } && window.SizeToContent != SizeToContent.Manual)
        {
            Apply(window); // a window sized by its content can grow after it opened
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var window = (Window)sender;
        window.Loaded -= OnLoaded;
        if (window.WindowState == WindowState.Normal)
        {
            Apply(window);
        }
        else
        {
            // Opened maximized or minimized: its normal size is used (and checked) the first time it is restored.
            window.StateChanged += OnFirstRestore;
        }
    }

    private static void OnFirstRestore(object? sender, EventArgs e)
    {
        if (sender is Window { WindowState: WindowState.Normal } window)
        {
            window.StateChanged -= OnFirstRestore;
            Apply(window);
        }
    }

    private static void Apply(Window window)
    {
        if (WorkAreaOf(window) is not { } workArea || window.ActualWidth <= 0 || window.ActualHeight <= 0 || double.IsNaN(window.Left) || double.IsNaN(window.Top))
        {
            return;
        }

        window.MinWidth = Math.Min(window.MinWidth, workArea.Width);
        window.MinHeight = Math.Min(window.MinHeight, workArea.Height);
        var current = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        Rect fitted = Fit(current, workArea);
        if (window.SizeToContent != SizeToContent.Manual)
        {
            window.MaxWidth = Math.Min(window.MaxWidth, workArea.Width);
            window.MaxHeight = Math.Min(window.MaxHeight, workArea.Height);
        }
        else if (fitted.Size != current.Size)
        {
            window.Width = fitted.Width;
            window.Height = fitted.Height;
        }

        if (fitted.Location != current.Location)
        {
            window.Left = fitted.Left;
            window.Top = fitted.Top;
        }
    }

    /// <summary>The screen the window is on, without the taskbar, in the window's own units.</summary>
    private static Rect? WorkAreaOf(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource { CompositionTarget: { } target } source)
        {
            return null;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(source.Handle, MonitorDefaultToNearest), ref info))
        {
            return null;
        }

        Matrix toUnits = target.TransformFromDevice;
        return new Rect(toUnits.Transform(new Point(info.Work.Left, info.Work.Top)), toUnits.Transform(new Point(info.Work.Right, info.Work.Bottom)));
    }

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
