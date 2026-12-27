using System.Runtime.InteropServices;

namespace Maswadda.App.ScreenTools;

/// <summary>The Windows calls of the screen tools.</summary>
internal static class ScreenNative
{
    public const uint WmDestroy = 0x0002;
    public const uint WmActivate = 0x0006;
    public const uint WmEraseBackground = 0x0014;
    public const uint WmSetCursor = 0x0020;
    public const uint WmDisplayChange = 0x007E;
    public const uint WmKeyDown = 0x0100;
    public const uint WmMouseMove = 0x0200;
    public const uint WmLeftDown = 0x0201;
    public const uint WmLeftUp = 0x0202;
    public const uint WmRightUp = 0x0205;

    public const uint StylePopup = 0x80000000;
    public const int ExTopmost = 0x00000008;
    public const int ExTransparent = 0x00000020;
    public const int ExToolWindow = 0x00000080;
    public const int ExLayered = 0x00080000;
    public const int ExNoActivate = 0x08000000;

    public const uint NoSize = 0x0001;
    public const uint NoZOrder = 0x0004;
    public const uint NoActivate = 0x0010;

    /// <summary>The window is on the screen, and in no picture or recording of it.</summary>
    public const uint ExcludedFromCapture = 0x11;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly PixelRect ToPixels() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WindowClass
    {
        public int Size;
        public uint Style;
        public nint Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? Menu;
        public string Name;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPerMeter;
        public int YPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
        public uint FirstColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CursorInfo
    {
        public int Size;
        public int Flags;
        public nint Cursor;
        public Point At;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IconInfo
    {
        public int IsIcon;
        public int HotX;
        public int HotY;
        public nint Mask;
        public nint Color;
    }

    public delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    /// <summary>Every screen together, in the pixels of <see cref="RealPixels"/>.</summary>
    public static PixelRect AllScreens() => new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    /// <summary>The screen that shows <paramref name="at"/>, or the nearest one; without the taskbar when <paramref name="work"/> is true.</summary>
    public static PixelRect ScreenAt(PixelPoint at, bool work)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(MonitorFromPoint(new Point { X = at.X, Y = at.Y }, 2), ref info) ? (work ? info.Work : info.Monitor).ToPixels() : AllScreens();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(Point at, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern ushort RegisterClassExW(ref WindowClass windowClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern nint CreateWindowExW(int exStyle, string className, string? title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint SetFocus(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint SetCapture(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern nint LoadCursorW(nint instance, nint name);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint SetCursor(nint cursor);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    public static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    public static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int FillRect(nint dc, ref Rect rect, nint brush);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern nint GetDC(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    public static extern int ReleaseDC(nint window, nint dc);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetIconInfo(nint icon, out IconInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern nint CreateSolidBrush(uint color);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern nint CreatePolygonRgn([In] Point[] points, int count, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int CombineRgn(nint target, nint a, nint b, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint item);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    public static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern nint SelectObject(nint dc, nint item);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int SetStretchBltMode(nint dc, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetBrushOrgEx(nint dc, int x, int y, nint before);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool StretchBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int fromWidth, int fromHeight, uint operation);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GdiFlush();
}

/// <summary>
/// Maswadda is told one scaling for all screens, and Windows converts every place for it. Until this is disposed the thread sees
/// the real pixels of each screen; windows it makes meanwhile keep seeing them. Never keep it over an await.
/// </summary>
internal readonly ref struct RealPixels
{
    private readonly nint _before;

    private RealPixels(nint before) => _before = before;

    public static RealPixels Use() => new(ScreenNative.SetThreadDpiAwarenessContext(-4)); // per monitor, version 2

    public void Dispose()
    {
        if (_before != 0)
        {
            _ = ScreenNative.SetThreadDpiAwarenessContext(_before);
        }
    }
}
