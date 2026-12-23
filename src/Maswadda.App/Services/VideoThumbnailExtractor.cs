using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Services;

/// <summary>Extracts a frozen first-frame poster bitmap for video files via Windows Shell thumbnail API.</summary>
public static class VideoThumbnailExtractor
{
    private const uint SiigbfBiggerSizeOk = 0x00;
    private const uint SiigbfThumbnailOnly = 0x08;
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    /// <summary>Extracts a frozen poster <see cref="ImageSource"/> for a video file, or <c>null</c> if unavailable.</summary>
    public static ImageSource? TryExtractPoster(string? filePath, int width = 480, int height = 320) =>
        TryExtract(filePath, width, height, allowIconFallback: true);

    /// <summary>
    /// The Windows Shell thumbnail of any file (a PDF's first page when a PDF thumbnail handler is installed), never the
    /// file-type icon; <c>null</c> when Windows has no thumbnail for it.
    /// </summary>
    public static ImageSource? TryExtractThumbnailOnly(string? filePath, int width = 480, int height = 320) =>
        TryExtract(filePath, width, height, allowIconFallback: false);

    private static ImageSource? TryExtract(string? filePath, int width, int height, bool allowIconFallback)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        IntPtr hBitmap = IntPtr.Zero;
        object? shellItemObj = null;

        try
        {
            Guid iid = ShellItemImageFactoryGuid;
            int hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, ref iid, out shellItemObj);
            if (hr != 0 || shellItemObj is not IShellItemImageFactory factory)
            {
                return null;
            }

            var size = new NativeSize { Width = width, Height = height };
            hr = factory.GetImage(size, SiigbfThumbnailOnly | SiigbfBiggerSizeOk, out hBitmap);
            if ((hr != 0 || hBitmap == IntPtr.Zero) && allowIconFallback)
            {
                hr = factory.GetImage(size, SiigbfBiggerSizeOk, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                {
                    return null;
                }
            }

            if (hr != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
            {
                DeleteObject(hBitmap);
            }

            if (shellItemObj is not null && Marshal.IsComObject(shellItemObj))
            {
                Marshal.ReleaseComObject(shellItemObj);
            }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, uint flags, out IntPtr phbm);
    }
}
