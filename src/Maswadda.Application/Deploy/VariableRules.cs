using System.Text.RegularExpressions;
using System.Xml;
using Maswadda.Application.TestServers;

namespace Maswadda.Application.Deploy;

/// <summary>What may be an environment variable of an app, and which ones are not offered. The window and the helper use the same rules.</summary>
public static partial class VariableRules
{
    public const string Environment = "ASPNETCORE_ENVIRONMENT";
    public const int MaxName = 200;
    public const int MaxValue = 8_000;
    public const int MaxAtOnce = 200;
    private const int MaxPasted = 1024 * 1024;

    /// <summary>What Windows itself always has.</summary>
    private static readonly HashSet<string> OfWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALLUSERSPROFILE", "APPDATA", "CD", "CLIENTNAME", "COMMONPROGRAMFILES", "COMMONPROGRAMFILES(X86)", "COMMONPROGRAMW6432", "COMPUTERNAME", "COMSPEC", "DATE", "DRIVERDATA", "ERRORLEVEL",
        "HOME", "HOMEDRIVE", "HOMEPATH", "HOMESHARE", "LOCALAPPDATA", "LOGONSERVER", "NUMBER_OF_PROCESSORS", "ONEDRIVE", "ONEDRIVECOMMERCIAL", "OS", "PATH", "PATHEXT", "PROGRAMDATA",
        "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMW6432", "PROMPT", "PSMODULEPATH", "PUBLIC", "RANDOM", "SESSIONNAME", "SYSTEMDRIVE", "SYSTEMROOT", "TEMP", "TIME", "TMP", "USERDNSDOMAIN",
        "USERDOMAIN", "USERDOMAIN_ROAMINGPROFILE", "USERNAME", "USERPROFILE", "WINDIR"
    };

    /// <summary>What IIS and its module give to every app.</summary>
    private static readonly HashSet<string> OfIis = new(StringComparer.OrdinalIgnoreCase)
    {
        "ASPNETCORE_PORT", "ASPNETCORE_TOKEN", "ASPNETCORE_APPL_PATH", "ASPNETCORE_URLS", "ASPNETCORE_HTTPS_PORT", "ASPNETCORE_ANCM_HTTPS_PORT", "ASPNETCORE_AUTO_RELOAD_WS_ENDPOINT", "APP_POOL_ID", "APP_POOL_CONFIG"
    };

    /// <summary>With one of these for the whole computer, code can be put into every program of it.</summary>
    private static readonly string[] LoadsCode = ["COR_", "CORECLR_", "COMPLUS_", "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE", "ASPNETCORE_HOSTINGSTARTUP", "NODE_OPTIONS", "__COMPAT_LAYER"];

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool IsOfWindows(string name) => OfWindows.Contains(name) || name.StartsWith("PROCESSOR_", StringComparison.OrdinalIgnoreCase);

    public static bool IsOfIis(string name) => OfIis.Contains(name) || name.StartsWith("ASPNETCORE_IIS_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LAUNCHER_", StringComparison.OrdinalIgnoreCase);

    /// <summary>A name that is worth a row by itself.</summary>
    public static bool IsOffered(string name) => ProblemOfName(name) is null && !IsOfWindows(name);

    public static string? ProblemOfName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Give the variable a name."
        : name.Length > MaxName || name != name.Trim() || name.Contains('=') || name.Any(c => char.IsControl(c) || !XmlConvert.IsXmlChar(c)) ? "A name can't hold “=” or a line break, or begin or end with a space."
        : IsOfIis(name) ? $"IIS gives {name} to the app itself."
        : null;

    /// <summary>For a variable of the whole computer or of a user.</summary>
    public static string? ProblemOfNameInWindows(string name) => ProblemOfName(name)
        ?? (IsOfWindows(name) ? $"{name} belongs to Windows. It can only be set for an app." : LoadsCode.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ? $"{name} can load code into every program. It can only be set for an app." : null);

    /// <summary>Never repeats the value.</summary>
    public static string? ProblemOfValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length > MaxValue ? $"The value is too long: up to {MaxValue:N0} characters are possible."
            : value.Where((c, i) => !XmlConvert.IsXmlChar(c) && !(char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) && !(char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(value[i - 1]))).Any() ? "The value holds a character that can't be written."
            : null;
    }

    public static bool LooksSecret(string name, string? value) => PublishedSite.LooksSecret(name, value ?? string.Empty);

    /// <summary>A value of another computer that hardly means the same here: this computer itself, that computer's name, or a folder that is not here.</summary>
    /// <param name="isThere">Whether a folder or file is on this computer.</param>
    public static bool MeansOtherComputer(string value, string computer, Func<string, bool> isThere)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(isThere);
        return ItselfAsServer().IsMatch(value)
            || (computer.Length > 0 && Regex.IsMatch(value, $@"(?<![\w-]){Regex.Escape(computer)}(?![\w-])", RegexOptions.IgnoreCase))
            || (Folder().Match(value) is { Success: true } folder && !isThere(folder.Value.Trim()));
    }

    /// <summary>ASPNETCORE_ENVIRONMENT for a server: what was published, when that is one, else Production.</summary>
    public static string EnvironmentFor(string published, IReadOnlyList<string> known) =>
        known.FirstOrDefault(k => Same(k, published)) is { } one && !Same(one, "Development") ? one
        : published.Length > 0 && published.ToUpperInvariant() is not ("RELEASE" or "DEBUG" or "DEVELOPMENT" or "PRODUCTION" or "PROD") && PublishPlan.IsPlainName(published) ? published
        : "Production";

    /// <summary>The names and values of NAME=value lines, as in an .env file. Lines that are none are left out.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text.Length > MaxPasted ? text[..MaxPasted] : text).Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            int at = line.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0 || line[0] == '#' || !Name().IsMatch(line[..at].TrimEnd()))
            {
                continue;
            }

            string value = line[(at + 1)..].Trim();
            if (value.Length > 1 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) is > 0 and var end)
            {
                value = value[1..end];
            }
            else if (value.IndexOf(" #", StringComparison.Ordinal) is >= 0 and var comment)
            {
                value = value[..comment].TrimEnd();
            }

            found[line[..at].TrimEnd()] = value;
            if (found.Count >= MaxAtOnce)
            {
                break;
            }
        }

        return [.. found];
    }

    [GeneratedRegex(@"\blocalhost\b|\b127\.0\.0\.1\b|\[::1\]|\(local\)|\(localdb\)|(?:server|data source|host)\s*=\s*\.(?:[\\;,]|\s*$)|\bhost\.docker\.internal\b", RegexOptions.IgnoreCase)]
    private static partial Regex ItselfAsServer();

    [GeneratedRegex(@"(?<![A-Za-z])[A-Za-z]:[\\/][^;,""<>|?*]*")]
    private static partial Regex Folder();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.:()\-]*\z")]
    private static partial Regex Name();
}
