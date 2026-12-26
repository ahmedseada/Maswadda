using System.IO;
using System.Text.RegularExpressions;

namespace Maswadda.App.Terminal;

/// <summary>Turns folders reported by shells (OSC 9;9, OSC 7, OSC 633) into Windows paths.</summary>
public static partial class TerminalPaths
{
    /// <summary>
    /// Normalizes a reported folder: strips quotes, decodes <c>file://host/path</c> URLs, and maps MSYS
    /// (<c>/c/Users</c>), WSL (<c>/mnt/c/Users</c>) and URL (<c>/C:/Users</c>) forms to <c>C:\Users</c>.
    /// Returns null for empty input or Linux-only paths (e.g. <c>/home/me</c>), which have no Windows folder.
    /// </summary>
    public static string? NormalizeReportedDirectory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string path = raw.Trim().Trim('"').Trim();
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            string rest = path["file://".Length..];
            int slash = rest.IndexOf('/');
            path = slash >= 0 ? rest[slash..] : string.Empty;
            try
            {
                path = Uri.UnescapeDataString(path);
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        if (path.Length == 0)
        {
            return null;
        }

        Match match = UrlDrivePath().Match(path);
        if (!match.Success)
        {
            match = WslDrivePath().Match(path);
        }

        if (!match.Success)
        {
            match = MsysDrivePath().Match(path);
        }

        if (match.Success)
        {
            string drive = match.Groups["drive"].Value.ToUpperInvariant();
            string tail = match.Groups["rest"].Value.Replace('/', '\\').TrimStart('\\');
            return drive + ":\\" + tail;
        }

        if (path.StartsWith('/'))
        {
            return null;
        }

        return path.Replace('/', '\\');
    }

    /// <summary>
    /// A network folder on another share than <paramref name="start"/>. Any program can print a folder report, and only looking at such
    /// a folder would sign the user in at the computer it names.
    /// </summary>
    public static bool IsOtherComputer(string directory, string start) =>
        directory.StartsWith(@"\\", StringComparison.Ordinal) && !string.Equals(Path.GetPathRoot(directory), Path.GetPathRoot(start), StringComparison.OrdinalIgnoreCase);

    /// <summary>The last folder name, for tab captions ("C:\" stays "C:\").</summary>
    public static string LeafName(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return string.Empty;
        }

        string trimmed = directory.TrimEnd('\\', '/');
        if (trimmed.Length == 0 || trimmed.EndsWith(':'))
        {
            return directory;
        }

        string leaf = Path.GetFileName(trimmed);
        return leaf.Length > 0 ? leaf : directory;
    }

    [GeneratedRegex(@"^/(?<drive>[A-Za-z]):(?<rest>/.*)?$")]
    private static partial Regex UrlDrivePath();

    [GeneratedRegex(@"^/mnt/(?<drive>[A-Za-z])(?<rest>/.*)?$")]
    private static partial Regex WslDrivePath();

    [GeneratedRegex(@"^/(?<drive>[A-Za-z])(?<rest>/.*)?$")]
    private static partial Regex MsysDrivePath();
}
