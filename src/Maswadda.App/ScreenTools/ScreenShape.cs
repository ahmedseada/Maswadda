using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Maswadda.App.ScreenTools;

/// <summary>
/// A window of one colour in any shape, placed in real pixels. The lines on the screen are such windows, and so is the nearly
/// invisible one that takes the mouse while the user marks something. WPF would need a picture as large as all screens for them.
/// </summary>
public sealed class ScreenShape : IDisposable
{
    private const string ClassName = "MaswaddaScreenShape";

    private static readonly ScreenNative.WindowProcedure Procedure = OnMessage; // Windows keeps its address
    private static readonly Dictionary<nint, ScreenShape> Shapes = [];
    private static readonly Lock Gate = new();
    private static bool _isRegistered;

    private readonly PixelRect _bounds;
    private readonly nint _brush;
    private readonly bool _takesInput;

    /// <param name="alpha">1 is not seen, but it takes the mouse; 0 would not.</param>
    /// <param name="takesInput">False: the mouse goes through it, and it never gets the focus.</param>
    public ScreenShape(PixelRect bounds, Color color, byte alpha = 255, bool takesInput = false)
    {
        _bounds = bounds;
        _takesInput = takesInput;
        _brush = ScreenNative.CreateSolidBrush((uint)(color.R | (color.G << 8) | (color.B << 16)));
        using RealPixels pixels = RealPixels.Use();
        Register();
        Handle = ScreenNative.CreateWindowExW(
            ScreenNative.ExLayered | ScreenNative.ExTopmost | ScreenNative.ExToolWindow | (takesInput ? 0 : ScreenNative.ExTransparent | ScreenNative.ExNoActivate),
            ClassName, null, ScreenNative.StylePopup, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0, 0, 0, 0);
        if (Handle == 0)
        {
            int error = Marshal.GetLastWin32Error();
            _ = ScreenNative.DeleteObject(_brush);
            throw new Win32Exception(error);
        }

        lock (Gate)
        {
            Shapes[Handle] = this;
        }

        _ = ScreenNative.SetLayeredWindowAttributes(Handle, 0, alpha, 2);
        IsLeftOut = ScreenNative.SetWindowDisplayAffinity(Handle, ScreenNative.ExcludedFromCapture);
    }

    public nint Handle { get; private set; }

    /// <summary>Windows leaves it out of every picture of the screen.</summary>
    public bool IsLeftOut { get; }

    /// <summary>Gets the messages of the mouse and keyboard; true when it was dealt with.</summary>
    public Func<uint, nint, nint, bool>? Input { get; init; }

    public void Show()
    {
        _ = ScreenNative.ShowWindow(Handle, _takesInput ? 5 : 8);
        if (_takesInput)
        {
            _ = ScreenNative.SetForegroundWindow(Handle);
            _ = ScreenNative.SetFocus(Handle);
        }
    }

    /// <summary>A frame around <paramref name="inside"/>, whose own pixels stay free, and a line from corner to corner when there is one.</summary>
    public void ShowFrame(PixelRect inside, int thickness, PixelLine? line = null)
    {
        PixelRect outer = inside.Grown(thickness);
        nint region = Region(outer);
        nint hole = Region(inside);
        _ = ScreenNative.CombineRgn(region, region, hole, 4); // without the hole
        _ = ScreenNative.DeleteObject(hole);
        if (line is { Width: > 1, Height: > 1 } way)
        {
            // One pixel wide: a sliver along the line, moved by a pixel across its longer side.
            (int x, int y) = way.Width > way.Height ? (0, 1) : (1, 0);
            ScreenNative.Point a = Local(way.From);
            ScreenNative.Point b = Local(way.To);
            nint sliver = ScreenNative.CreatePolygonRgn([a, b, new() { X = b.X + x, Y = b.Y + y }, new() { X = a.X + x, Y = a.Y + y }], 4, 2);
            _ = ScreenNative.CombineRgn(region, region, sliver, 2); // both
            _ = ScreenNative.DeleteObject(sliver);
        }

        _ = ScreenNative.SetWindowRgn(Handle, region, true); // Windows owns the region now
    }

    public void ShowNothing() => _ = ScreenNative.SetWindowRgn(Handle, ScreenNative.CreateRectRgn(0, 0, 0, 0), true);

    public void Dispose()
    {
        if (Handle == 0)
        {
            return;
        }

        lock (Gate)
        {
            Shapes.Remove(Handle);
        }

        _ = ScreenNative.DestroyWindow(Handle);
        _ = ScreenNative.DeleteObject(_brush);
        Handle = 0;
    }

    private nint Region(PixelRect rect) => ScreenNative.CreateRectRgn(rect.Left - _bounds.Left, rect.Top - _bounds.Top, rect.Right - _bounds.Left, rect.Bottom - _bounds.Top);

    private ScreenNative.Point Local(PixelPoint at) => new() { X = at.X - _bounds.Left, Y = at.Y - _bounds.Top };

    private static void Register()
    {
        lock (Gate)
        {
            if (_isRegistered)
            {
                return;
            }

            var made = new ScreenNative.WindowClass
            {
                Size = Marshal.SizeOf<ScreenNative.WindowClass>(), Name = ClassName, Procedure = Marshal.GetFunctionPointerForDelegate(Procedure), Cursor = ScreenNative.LoadCursorW(0, 32515)
            };
            if (ScreenNative.RegisterClassExW(ref made) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            _isRegistered = true;
        }
    }

    private static nint OnMessage(nint window, uint message, nint wParam, nint lParam)
    {
        ScreenShape? shape;
        lock (Gate)
        {
            shape = Shapes.GetValueOrDefault(window);
        }

        if (shape is not null)
        {
            if (message == ScreenNative.WmEraseBackground)
            {
                _ = ScreenNative.GetClientRect(window, out ScreenNative.Rect all);
                _ = ScreenNative.FillRect(wParam, ref all, shape._brush);
                return 1;
            }

            if (shape.Input?.Invoke(message, wParam, lParam) == true)
            {
                return 0;
            }
        }

        return ScreenNative.DefWindowProcW(window, message, wParam, lParam);
    }
}
