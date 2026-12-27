using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Maswadda.App.ScreenTools;

/// <summary>Where the pictures of a recording come from. Tests give made-up ones.</summary>
public interface IScreenSource
{
    /// <summary>Pictures of <paramref name="area"/>, made <paramref name="width"/> × <paramref name="height"/>. Used on one thread.</summary>
    IScreenPictures Open(PixelRect area, int width, int height);
}

public interface IScreenPictures : IDisposable
{
    /// <summary>The picture of now, four bytes a pixel (blue, green, red, nothing), from the top. False when Windows gives none, as on a locked screen.</summary>
    bool TryTake(byte[] pixels);
}

/// <summary>
/// The screen itself, copied by Windows with the pointer on it. Windows that are protected against pictures stay black or are left
/// out, as Windows does it.
/// </summary>
public sealed class GdiScreenSource : IScreenSource
{
    /// <summary>0 for the screen. A test gives a window of its own, so it never sees the user's screen.</summary>
    public nint Window { get; init; }

    public IScreenPictures Open(PixelRect area, int width, int height) => new Pictures(Window, area, width, height);

    private sealed class Pictures : IScreenPictures
    {
        private readonly nint _window;
        private readonly PixelRect _area;
        private readonly int _width;
        private readonly int _height;
        private readonly nint _memory;
        private readonly nint _bitmap;
        private readonly nint _before;
        private readonly nint _bits;

        public Pictures(nint window, PixelRect area, int width, int height)
        {
            (_window, _area, _width, _height) = (window, area, width, height);
            var header = new ScreenNative.BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            _memory = ScreenNative.CreateCompatibleDC(0);
            _bitmap = ScreenNative.CreateDIBSection(_memory, ref header, 0, out _bits, 0, 0);
            if (_bitmap == 0)
            {
                int error = Marshal.GetLastWin32Error();
                _ = ScreenNative.DeleteDC(_memory);
                throw new Win32Exception(error);
            }

            _before = ScreenNative.SelectObject(_memory, _bitmap);
            _ = ScreenNative.SetStretchBltMode(_memory, 4); // averages the pixels when it makes them fewer
            _ = ScreenNative.SetBrushOrgEx(_memory, 0, 0, 0);
        }

        public bool TryTake(byte[] pixels)
        {
            using RealPixels real = RealPixels.Use();
            nint screen = ScreenNative.GetDC(_window);
            if (screen == 0)
            {
                return false;
            }

            bool isCopied = ScreenNative.StretchBlt(_memory, 0, 0, _width, _height, screen, _area.Left, _area.Top, _area.Width, _area.Height, 0x00CC0020);
            _ = ScreenNative.ReleaseDC(_window, screen);
            if (!isCopied)
            {
                return false;
            }

            if (_window == 0)
            {
                DrawPointer();
            }

            _ = ScreenNative.GdiFlush();
            Marshal.Copy(_bits, pixels, 0, _width * _height * 4);
            return true;
        }

        /// <summary>Windows leaves the pointer out of a copy of the screen.</summary>
        private void DrawPointer()
        {
            var info = new ScreenNative.CursorInfo { Size = Marshal.SizeOf<ScreenNative.CursorInfo>() };
            if (!ScreenNative.GetCursorInfo(ref info) || info.Flags != 1 || !ScreenNative.GetIconInfo(info.Cursor, out ScreenNative.IconInfo icon))
            {
                return;
            }

            _ = ScreenNative.DeleteObject(icon.Mask);
            if (icon.Color != 0)
            {
                _ = ScreenNative.DeleteObject(icon.Color);
            }

            double scale = (double)_width / _area.Width;
            _ = ScreenNative.DrawIconEx(_memory, (int)((info.At.X - _area.Left) * scale) - icon.HotX, (int)((info.At.Y - _area.Top) * scale) - icon.HotY, info.Cursor, 0, 0, 0, 0, 3);
        }

        public void Dispose()
        {
            _ = ScreenNative.SelectObject(_memory, _before);
            _ = ScreenNative.DeleteObject(_bitmap);
            _ = ScreenNative.DeleteDC(_memory);
        }
    }
}
