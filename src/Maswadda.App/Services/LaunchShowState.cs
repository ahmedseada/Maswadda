using System.Runtime.InteropServices;

namespace Maswadda.App.Services;

/// <summary>
/// How the process was asked to show its first window (a shortcut's "Run: Minimized", or a launcher starting it
/// minimized). The main window opens maximized by default; when the launch asked for minimized, it starts minimized.
/// </summary>
public static class LaunchShowState
{
    private const int StartfUseShowWindow = 0x00000001;
    private const short SwShowMinimized = 2;
    private const short SwMinimize = 6;
    private const short SwShowMinNoActive = 7;
    private const short SwForceMinimize = 11;

    /// <summary>True when the process was started with a minimized show state.</summary>
    public static bool RequestedMinimized()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var info = new StartupInfo { Cb = Marshal.SizeOf<StartupInfo>() };
            GetStartupInfo(ref info);
            return (info.Flags & StartfUseShowWindow) != 0
                && info.ShowWindow is SwShowMinimized or SwMinimize or SwShowMinNoActive or SwForceMinimize;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetStartupInfoW", CharSet = CharSet.Unicode)]
    private static extern void GetStartupInfo(ref StartupInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Count;
        public IntPtr Reserved2;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
    }
}
