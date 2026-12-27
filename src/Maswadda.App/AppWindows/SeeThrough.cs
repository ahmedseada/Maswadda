using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Maswadda.App.AppWindows;

/// <summary>
/// Lets Windows mix a whole window with what is behind it. WPF's own way (<c>AllowsTransparency</c>) has to be chosen before the window
/// opens, draws it without the graphics card and shows no web page in it.
/// </summary>
public static class SeeThrough
{
    private const int ExStyle = -20;
    private const nint Layered = 0x00080000;
    private const uint Alpha = 2;
    private const int StyleChanging = 0x007C;

    /// <summary>
    /// WPF takes the style off every window it does not draw transparent itself, whenever a style changes (WM_STYLECHANGING). This runs
    /// before that and keeps it for a window that is see-through.
    /// </summary>
    public static void Allow(IntPtr window, Func<bool> isSeeThrough) => HwndSource.FromHwnd(window)?.AddHook((IntPtr _, int message, IntPtr which, IntPtr styles, ref bool isDone) =>
    {
        if (message == StyleChanging && which == ExStyle && isSeeThrough())
        {
            Marshal.WriteInt32(styles, sizeof(int), Marshal.ReadInt32(styles, sizeof(int)) | (int)Layered); // STYLESTRUCT: the old one, the new one
            isDone = true;
        }

        return IntPtr.Zero;
    });

    /// <param name="opacity">1 gives the window back its usual drawing.</param>
    public static void Apply(IntPtr window, double opacity)
    {
        nint style = GetWindowLongPtr(window, ExStyle);
        if (opacity >= 1)
        {
            if ((style & Layered) != 0)
            {
                _ = SetWindowLongPtr(window, ExStyle, style & ~Layered);
            }

            return;
        }

        _ = SetWindowLongPtr(window, ExStyle, style | Layered);
        _ = SetLayeredWindowAttributes(window, 0, (byte)Math.Round(opacity * 255), Alpha);
    }

    /// <summary>What Windows has for the window now, 1 for a solid one.</summary>
    public static double Of(IntPtr window) =>
        GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags) && (flags & Alpha) != 0 ? alpha / 255.0 : 1;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true)]
    private static extern nint SetWindowLongPtr(IntPtr window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint colorKey, out byte alpha, out uint flags);
}
