using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Maswadda.App.Services;

/// <summary>Extracts native Windows Shell icons for executable shortcuts and local folders cleanly on the UI thread or STA bitmap.</summary>
public static class ShellIconExtractor
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;

    public static ImageSource? TryExtractIcon(string? path, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            uint flags = ShgfiIcon | ShgfiLargeIcon;
            uint attrs = 0;

            bool exists = isDirectory ? Directory.Exists(path) : File.Exists(path);
            if (!exists)
            {
                flags |= ShgfiUseFileAttributes;
                attrs = isDirectory ? FileAttributeDirectory : FileAttributeNormal;
            }

            if (SHGetFileInfo(path, attrs, out ShFileInfo shfi, (uint)Marshal.SizeOf<ShFileInfo>(), flags) == IntPtr.Zero ||
                shfi.hIcon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(48, 48));
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(shfi.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>False for a program without an icon of its own: Windows would then give a general one.</summary>
    public static bool HasOwnIcon(string program) => ExtractIconEx(program, -1, IntPtr.Zero, IntPtr.Zero, 0) > 0;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, IntPtr small, uint count);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out ShFileInfo psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }
}
