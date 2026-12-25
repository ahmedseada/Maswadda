using System.Runtime.InteropServices;
using System.Text;
using Maswadda.Application.Launcher;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>Reads .lnk files with Windows' own shell object. It only loads the file: nothing is searched or started.</summary>
public sealed class WindowsShortcutReader : IShortcutReader
{
    private const int MaxText = 2_048;
    private static readonly Guid ShellLink = new("00021401-0000-0000-C000-000000000046");

    public ShortcutTarget? Read(string path)
    {
        if (!OperatingSystem.IsWindows() || !LauncherCommand.IsShortcut(path) || !File.Exists(path) || Type.GetTypeFromCLSID(ShellLink) is not { } type)
        {
            return null;
        }

        object? link = null;
        try
        {
            link = Activator.CreateInstance(type);
            ((IPersistFile)link!).Load(path, 0);
            var shell = (IShellLink)link;
            var target = new StringBuilder(MaxText);
            var arguments = new StringBuilder(MaxText);
            var folder = new StringBuilder(MaxText);
            shell.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            shell.GetArguments(arguments, arguments.Capacity);
            shell.GetWorkingDirectory(folder, folder.Capacity);
            return target.Length == 0 ? null : new ShortcutTarget(Environment.ExpandEnvironmentVariables(target.ToString()), arguments.ToString(), Environment.ExpandEnvironmentVariables(folder.ToString()));
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (link is not null)
            {
                Marshal.FinalReleaseComObject(link);
            }
        }
    }

    // Only the methods up to the last one that is used; their order is the interface's.
    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, uint flags);

        void GetIDList(out IntPtr list);

        void SetIDList(IntPtr list);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int max);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int max);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
    }
}
