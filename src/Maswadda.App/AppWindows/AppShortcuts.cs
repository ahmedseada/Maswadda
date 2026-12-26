using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Maswadda.App.AppWindows;

/// <summary>The folders for shortcuts. Tests give their own; the app uses the user's desktop and Startup folder.</summary>
public sealed record AppShortcutFolders(string Desktop, string Startup, string Program)
{
    public static AppShortcutFolders OfUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Maswadda.App.exe"));
}

/// <summary>Writes the shortcuts of app windows with Windows' own shell object. They hold the program and which card or pad, nothing else.</summary>
public sealed class AppShortcuts(AppShortcutFolders folders)
{
    private static readonly Guid ShellLink = new("00021401-0000-0000-C000-000000000046");

    public string Program => folders.Program;

    public Task<string> CreateOnDesktopAsync(AppTarget target, string name, string icon) => Task.Run(() => Create(folders.Desktop, target, name, icon));

    public Task<string> CreateInStartupAsync(AppTarget target, string name, string icon) => Task.Run(() => Create(folders.Startup, target, name, icon));

    public static Task DeleteAsync(string path) => Task.Run(() => File.Delete(path));

    /// <summary>A file name Windows takes, made of the window's name.</summary>
    public static string FileNameOf(string name)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string clean = new string([.. (name ?? string.Empty).Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c)]).Trim().TrimEnd('.');
        clean = clean.Length > 80 ? clean[..80].Trim() : clean;
        string first = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool isReserved = first is "CON" or "PRN" or "AUX" or "NUL" || (first.Length == 4 && (first.StartsWith("COM", StringComparison.Ordinal) || first.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(first[3]));
        return clean.Length == 0 || isReserved ? "Maswadda " + (clean.Length == 0 ? "card" : clean) : clean;
    }

    private string Create(string folder, AppTarget target, string name, string icon)
    {
        Directory.CreateDirectory(folder);
        string arguments = $"{AppTarget.Argument} {target}";
        string file = FileNameOf(name);
        string path = Path.Combine(folder, file + ".lnk");

        // Never over a file that is not this window's shortcut.
        for (int number = 2; File.Exists(path) && ArgumentsOf(path) != arguments; number++)
        {
            path = Path.Combine(folder, $"{file} ({number}).lnk");
        }

        WithLink(link =>
        {
            var shell = (IShellLink)link;
            shell.SetPath(folders.Program);
            shell.SetArguments(arguments);
            shell.SetWorkingDirectory(Path.GetDirectoryName(folders.Program) ?? string.Empty);
            shell.SetDescription("Opens in Maswadda");
            shell.SetIconLocation(icon, 0);

            // The same identity as the window: the pinned shortcut and the window share one taskbar button.
            TaskbarIdentity.SetId((IPropertyStore)link, target);
            ((IPersistFile)link).Save(path, true);
            return true;
        });
        return path;
    }

    public static string? ArgumentsOf(string path)
    {
        try
        {
            return WithLink(link =>
            {
                ((IPersistFile)link).Load(path, 0);
                var text = new StringBuilder(1024);
                ((IShellLink)link).GetArguments(text, text.Capacity);
                return text.ToString();
            });
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static T WithLink<T>(Func<object, T> work)
    {
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLink, throwOnError: true)!)!;
        try
        {
            return work(link);
        }
        finally
        {
            _ = Marshal.FinalReleaseComObject(link);
        }
    }

    // The order is the interface's.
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

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short key);

        void SetHotkey(short key);

        void GetShowCmd(out int show);

        void SetShowCmd(int show);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int max, out int index);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
