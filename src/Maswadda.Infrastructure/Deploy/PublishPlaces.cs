using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>Where a path really leads, and which places never get published files.</summary>
internal static class PublishPlaces
{
    private const int LongestName = 255;

    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. "0123456789¹²³".SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })], StringComparer.OrdinalIgnoreCase);

    /// <summary>Why Windows does not take the text as the name of one folder; null when it does.</summary>
    public static string? ProblemOfName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "The folder of the project needs a name."
        : name.Length > LongestName ? $"The name of a folder can have {LongestName} characters at most."
        : name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? $"“{name}” can't be the name of a folder: \\ / : * ? \" < > | are not allowed."
        : name != name.Trim() || name.EndsWith('.') ? $"“{name}” can't be the name of a folder: it starts or ends with a space, or ends with a dot."
        : Devices.Contains(name.Split('.')[0].TrimEnd()) ? $"“{name}” can't be the name of a folder: Windows keeps it for itself."
        : null;

    /// <summary>Why a typed root can't be used, from its text alone; null with the clean path when it can.</summary>
    public static string? ProblemOfRoot(string? text, out string root)
    {
        root = string.Empty;
        string typed = (text ?? string.Empty).Trim();
        if (typed.Contains('\0') || !Path.IsPathFullyQualified(typed))
        {
            return typed.Length == 0 ? "Choose a folder for the published files." : $"“{typed}” is not a full path. Choose a folder such as D:\\Published.";
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(typed));
        string start = Path.GetPathRoot(root)!;
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal) || root.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return $"“{typed}” is a device path. Choose a folder such as D:\\Published.";
        }

        if (IsNetwork(root) && start.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
        {
            return $"“{typed}” is only a computer. Choose a shared folder of it, such as \\\\server\\share.";
        }

        return IsDrive(root) ? OnDrive(root)
            : root[start.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(ProblemOfName).FirstOrDefault(p => p is not null);
    }

    /// <summary>Why the files can't go to this place; null when they can. Links, short names and other drive letters are looked through.</summary>
    /// <param name="source">The project's folder or project file, or null.</param>
    public static string? ProblemOfPlace(string root, string target, string data, string? source)
    {
        if (IsLink(target))
        {
            return $"{target} is a link to another place. Remove the link, or choose another name.";
        }

        if (RealOf(root) is not { } realRoot || RealOf(target) is not { } real)
        {
            return $"Windows does not tell where {target} really is. Choose another folder.";
        }

        if (IsDrive(realRoot))
        {
            return OnDrive(realRoot);
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0 && (IsSame(realRoot, profile) || IsSameOrInside(profile, real)))
        {
            return $"{root} is your user folder or holds it. Choose a folder of its own in it.";
        }

        foreach ((Environment.SpecialFolder folder, string what) in new[]
        {
            (Environment.SpecialFolder.Windows, "the folder of Windows"),
            (Environment.SpecialFolder.ProgramFiles, "the folder of installed programs"),
            (Environment.SpecialFolder.ProgramFilesX86, "the folder of installed programs")
        })
        {
            string path = Environment.GetFolderPath(folder);
            if (path.Length > 0 && Overlap(real, path))
            {
                return $"{target} is in {what}. Choose another folder.";
            }
        }

        if (RealOf(data) is { } realData && Overlap(real, realData))
        {
            return $"{target} is in Maswadda's own data folder, or holds it. Choose another folder.";
        }

        return source is { Length: > 0 } && FolderOf(source) is { } project && RealOf(project) is { } realProject && Overlap(real, realProject)
            ? $"{target} is in the project's own source folder {project}, or holds it. Choose another folder or name."
            : null;
    }

    /// <summary>A symbolic link or a junction. Files of OneDrive are none.</summary>
    public static bool IsLink(string path)
    {
        var info = new DirectoryInfo(path);
        return (int)info.Attributes != -1 && info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null;
    }

    /// <summary>The bytes this user can still write there, or null when Windows does not say. For network folders too.</summary>
    public static long? FreeAt(string folder) => GetDiskFreeSpaceEx(Path.TrimEndingDirectorySeparator(folder) + "\\", out ulong free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : null;

    private static string OnDrive(string drive) => $"{drive} is a whole drive. Choose a folder on it.";

    private static bool IsNetwork(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    private static bool IsDrive(string path) => !IsNetwork(path) && Path.GetPathRoot(path) is { } start && start.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? FolderOf(string source) =>
        !Path.IsPathFullyQualified(source) ? null
        : File.Exists(source) || (!Directory.Exists(source) && source.EndsWith("proj", StringComparison.OrdinalIgnoreCase)) ? Path.GetDirectoryName(source)
        : source;

    private static bool Overlap(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);

    private static bool IsSame(string a, string b) => IsSameOrInside(a, b) && IsSameOrInside(b, a);

    /// <summary>By the text, and by the folders themselves: a share of this computer has another path for the same folder.</summary>
    private static bool IsSameOrInside(string inner, string outer)
    {
        string start = outer.TrimEnd('\\');
        if (inner.TrimEnd('\\').Equals(start, StringComparison.OrdinalIgnoreCase) || inner.StartsWith(start + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IdOf(outer) is not { } id)
        {
            return false;
        }

        for (string? at = inner; at is not null; at = Path.GetDirectoryName(at))
        {
            if (IdOf(at) == id)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The path with every link in it followed. What is not there yet is added to the last folder that is.</summary>
    private static string? RealOf(string path)
    {
        string there = path;
        while (!Path.Exists(there))
        {
            if (Path.GetDirectoryName(there) is not { } parent)
            {
                return null;
            }

            there = parent;
        }

        using SafeFileHandle handle = Open(there);
        var text = new char[32_768];
        uint length = handle.IsInvalid ? 0 : GetFinalPathNameByHandle(handle, text, (uint)text.Length, 0);
        if (length == 0 || length >= text.Length)
        {
            return null;
        }

        string real = new(text, 0, (int)length);
        real = real.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + real[8..] : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..] : real;
        return there.Length == path.Length ? real : Path.Combine(real, path[there.Length..].TrimStart('\\'));
    }

    private static FileIdInfo? IdOf(string path)
    {
        using SafeFileHandle handle = Open(path);
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, FileIdInfoClass, out FileIdInfo id, (uint)Marshal.SizeOf<FileIdInfo>()) ? id : null;
    }

    /// <summary>Asks for no rights, so that it never stands in another program's way.</summary>
    private static SafeFileHandle Open(string path) => CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, BackupSemantics, 0);

    private const uint BackupSemantics = 0x0200_0000;
    private const int FileIdInfoClass = 18;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdInfo(ulong Volume, ulong Low, ulong High);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string folder, out ulong free, out ulong total, out ulong allFree);
}
