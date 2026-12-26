using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Emoji;

/// <summary>
/// Draws one emoji in colour with Windows' own font, through DirectWrite and Direct2D: WPF's text knows no colour fonts.
/// Used by one background task at a time (<see cref="EmojiPictures"/>), never by the UI thread.
/// </summary>
internal sealed class ColourFont
{
    /// <summary>The picture's size and baseline, in sizes of the text.</summary>
    public const double Width = 1.375;
    public const double Height = 1.34;
    public const double Baseline = 1.08;

    private const string Family = "Segoe UI Emoji";
    private const int InColour = 4;     // D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT
    private const int Greyscale = 2;    // D2D1_TEXT_ANTIALIAS_MODE: ClearType needs an opaque ground

    private readonly IDWriteFactory _write;
    private readonly ID2D1DCRenderTarget _target;
    private readonly nint _brush;
    private readonly nint _dc;

    public ColourFont()
    {
        Marshal.ThrowExceptionForHR(DWriteCreateFactory(0, typeof(IDWriteFactory).GUID, out _write));
        Marshal.ThrowExceptionForHR(D2D1CreateFactory(0, typeof(ID2D1Factory).GUID, 0, out ID2D1Factory factory));
        _target = factory.CreateDCRenderTarget(new TargetProperties { Type = 1, Format = 87, Alpha = 1, DpiX = 96, DpiY = 96 }); // software, BGRA, premultiplied
        _brush = _target.CreateSolidColorBrush(new Colour { A = 1 }, 0);
        _dc = CreateCompatibleDC(0);
    }

    /// <summary>The emoji at a text size of <paramref name="size"/> pixels, or null when the font has no colour for it.</summary>
    public BitmapSource? Draw(string emoji, int size)
    {
        byte[] pixels = DrawPixels(emoji, size, InColour, out int width, out int height);
        if (!HasColour(pixels) && pixels.AsSpan().SequenceEqual(DrawPixels(emoji, size, 0, out _, out _)))
        {
            return null;
        }

        BitmapSource picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }

    private byte[] DrawPixels(string emoji, int size, int options, out int width, out int height)
    {
        width = (int)Math.Ceiling(size * Width);
        height = (int)Math.Ceiling(size * Height);
        nint format = 0, layout = 0, bitmap = 0, before = 0;
        try
        {
            format = _write.CreateTextFormat(Family, 0, 400, 0, 5, size, "en-us");
            layout = _write.CreateTextLayout(emoji, emoji.Length, format, width, height);
            var text = (IDWriteTextLayout)Marshal.GetObjectForIUnknown(layout);
            text.SetTextAlignment(2); // centred: a family is narrower than a face
            text.SetWordWrapping(1);

            var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(_dc, ref header, 0, out nint memory, 0, 0);
            if (bitmap == 0)
            {
                throw new InvalidOperationException("Windows gave no bitmap for an emoji.");
            }

            before = SelectObject(_dc, bitmap);
            _target.BindDC(_dc, new Box { Right = width, Bottom = height });
            _target.BeginDraw();
            _target.Clear(default);
            _target.SetTextAntialiasMode(Greyscale);
            _target.DrawTextLayout(default, layout, _brush, options);
            Marshal.ThrowExceptionForHR(_target.EndDraw(0, 0));

            byte[] pixels = new byte[width * height * 4];
            Marshal.Copy(memory, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            if (bitmap != 0)
            {
                SelectObject(_dc, before);
                DeleteObject(bitmap);
            }

            Release(layout);
            Release(format);
        }
    }

    private static void Release(nint item)
    {
        if (item != 0)
        {
            Marshal.Release(item);
        }
    }

    private static bool HasColour(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != pixels[i + 1] || pixels[i + 1] != pixels[i + 2])
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- Windows. _VtblGap skips the methods that are not used.

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetProperties
    {
        public int Type;
        public int Format;
        public int Alpha;
        public float DpiX;
        public float DpiY;
        public int Usage;
        public int MinLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Colour
    {
        public float R;
        public float G;
        public float B;
        public float A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointF
    {
        public float X;
        public float Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short Bits;
        public int Compression;
        public int SizeImage;
        public int DpiX;
        public int DpiY;
        public int Used;
        public int Important;
    }

    [ComImport, Guid("06152247-6f50-465a-9245-118bfd3b6007"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID2D1Factory
    {
        void _VtblGap1_13();

        ID2D1DCRenderTarget CreateDCRenderTarget(in TargetProperties properties);
    }

    [ComImport, Guid("1c51bc64-de61-46fd-9899-63a5d8f03950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ID2D1DCRenderTarget
    {
        void _VtblGap1_5();

        nint CreateSolidColorBrush(in Colour colour, nint properties);

        void _VtblGap2_19();

        [PreserveSig]
        void DrawTextLayout(PointF origin, nint layout, nint brush, int options);

        void _VtblGap3_5();

        [PreserveSig]
        void SetTextAntialiasMode(int mode);

        void _VtblGap4_12();

        [PreserveSig]
        void Clear(in Colour colour);

        [PreserveSig]
        void BeginDraw();

        [PreserveSig]
        int EndDraw(nint tag1, nint tag2);

        void _VtblGap5_7();

        void BindDC(nint dc, in Box box);
    }

    [ComImport, Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteFactory
    {
        void _VtblGap1_12();

        nint CreateTextFormat([MarshalAs(UnmanagedType.LPWStr)] string family, nint fonts, int weight, int style, int stretch, float size, [MarshalAs(UnmanagedType.LPWStr)] string locale);

        void _VtblGap2_2();

        nint CreateTextLayout([MarshalAs(UnmanagedType.LPWStr)] string text, int length, nint format, float maxWidth, float maxHeight);
    }

    [ComImport, Guid("53737037-6d14-410b-9bfe-0b182bb70961"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDWriteTextLayout
    {
        void SetTextAlignment(int alignment);

        void _VtblGap1_1();

        void SetWordWrapping(int wrapping);
    }

    [DllImport("d2d1.dll")]
    private static extern int D2D1CreateFactory(int type, in Guid id, nint options, out ID2D1Factory factory);

    [DllImport("dwrite.dll")]
    private static extern int DWriteCreateFactory(int type, in Guid id, out IDWriteFactory factory);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint pixels, nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint item);
}
