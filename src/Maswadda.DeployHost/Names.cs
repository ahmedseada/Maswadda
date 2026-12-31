using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>What may be used as a name, a path or a folder. The helper checks this itself: the window is not trusted.</summary>
internal static partial class Names
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Folders that IIS never gives out.</summary>
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "App_Code", "App_GlobalResources", "App_LocalResources", "App_WebReferences", "App_Data", "App_Browsers", "web.config"
    };

    /// <summary>IIS makes these beside wwwroot, some of them later.</summary>
    private static readonly HashSet<string> OfInetpub = new(StringComparer.OrdinalIgnoreCase)
    {
        "wwwroot", "Maswadda", "history", "logs", "temp", "custerr", "ftproot", "mailroot", "AdminScripts", "bin", "App_Data", "App_Code", "aspnet_client"
    };

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A name for a new website or pool.</summary>
    public static string New(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name != name.Trim() || name.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')')) || IsDots(name))
        {
            throw new DeployException($"This name cannot be used for {what}. Letters, digits, spaces and . - _ ( ) are possible, up to 64.");
        }

        return name;
    }

    /// <summary>The path of an application: "/" or "/shop/api".</summary>
    public static string ApplicationPath(string path)
    {
        if (path == "/")
        {
            return path;
        }

        const string Problem = "This path cannot be used. Write it like /shop/api, with letters, digits and . - _ only.";
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path.Length > 200)
        {
            throw new DeployException(Problem);
        }

        foreach (string part in path[1..].Split('/'))
        {
            if (part.Length == 0 || part.Any(c => !(char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) || IsDots(part) || part[^1] == '.' || Reserved.Contains(part.Split('.')[0]))
            {
                throw new DeployException(Problem);
            }

            if (Hidden.Contains(part))
            {
                throw new DeployException($"IIS never shows a path with “{part}”. Choose another one.");
            }
        }

        return path;
    }

    /// <summary>For a new website: http, because a certificate cannot be chosen here.</summary>
    public static IisBinding Binding(IisBinding binding, bool mayBeHttps = false)
    {
        if (binding.Protocol != "http" && !(mayBeHttps && binding.Protocol == "https"))
        {
            throw new DeployException("Only http is possible here: https needs a certificate.");
        }

        if (binding.Port is < 1 or > 65535)
        {
            throw new DeployException("Give the website a port from 1 to 65535.");
        }

        string address = binding.Address is "" or "*" ? "*" : IPAddress.TryParse(binding.Address.Trim('[', ']'), out IPAddress? ip) ? ip.ToString() : throw new DeployException("That is not the address of a network card.");
        return binding with { Address = address, HostName = HostName(binding.HostName) };
    }

    public static string HostName(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        string? ascii = null;
        try
        {
            ascii = name.StartsWith("*.", StringComparison.Ordinal) ? "*." + new IdnMapping().GetAscii(name[2..]) : new IdnMapping().GetAscii(name);
        }
        catch (ArgumentException)
        {
        }

        return ascii is not null && ascii.Length <= 253 && Host().IsMatch(ascii) ? ascii.ToLowerInvariant() : throw new DeployException("This is not a host name. Write it like shop.example.com.");
    }

    public static string Version(string id) =>
        id.Length is > 0 and <= 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && !IsDots(id) && id[^1] != '.' && !Reserved.Contains(id.Split('.')[0])
            ? id : throw new DeployException("This version has a name that cannot be a folder.");

    /// <summary>The folder of a project: readable, harmless, and never the same for two projects.</summary>
    public static string ProjectFolder(string name, Guid id) => $"{SafeFolder(name)}-{id.ToString("N")[..12]}";

    /// <summary>The same without its number; null when Windows or IIS keeps this name for itself.</summary>
    public static string? PlainFolder(string name) => SafeFolder(name) is var safe && !Reserved.Contains(safe) && !OfInetpub.Contains(safe) ? safe : null;

    private static string SafeFolder(string name)
    {
        var safe = new StringBuilder();
        foreach (char c in name.Take(40))
        {
            safe.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-');
        }

        return safe.ToString().Trim('-') is { Length: > 0 } s ? s : "project";
    }

    /// <summary>A folder of a disk or a share, without tricks: no device path, no "..", no second stream.</summary>
    public static string Folder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.Length > 400 || folder.Any(char.IsControl) || !Path.IsPathFullyQualified(folder)
            || folder.StartsWith(@"\\?\", StringComparison.Ordinal) || folder.StartsWith(@"\\.\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)
            || folder.IndexOfAny(['"', '<', '>', '|', '*', '?', '%']) >= 0 || folder.LastIndexOf(':') > 1
            || folder.Split('\\', '/').Any(p => p is "." or ".." || Reserved.Contains(p.Split('.')[0])))
        {
            throw new DeployException("This is not a folder that can be used.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    /// <summary>With the whole names of folders that are there: "PROGRA~1" is Program Files.</summary>
    public static string LongFolder(string folder)
    {
        if (!folder.Contains('~', StringComparison.Ordinal) || Path.GetDirectoryName(folder) is not { } above)
        {
            return folder;
        }

        above = LongFolder(above);
        string name = Path.GetFileName(folder);
        return Path.Combine(above, Directory.Exists(Path.Combine(above, name)) ? new DirectoryInfo(above).EnumerateFileSystemInfos(name).FirstOrDefault()?.Name ?? name : name);
    }

    /// <summary>The name of a folder in <c>C:\inetpub</c> that IIS or Maswadda uses.</summary>
    public static bool IsOfInetpub(string name) => OfInetpub.Contains(name);

    public static bool IsIn(string path, string folder) =>
        (Path.TrimEndingDirectorySeparator(path) + "\\").StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool IsDots(string name) => name.All(c => c is '.' or ' ');

    [GeneratedRegex(@"^(\*\.)?[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*\z")]
    private static partial Regex Host();
}
