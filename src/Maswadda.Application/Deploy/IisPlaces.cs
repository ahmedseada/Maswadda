using System.Globalization;
using System.Text;

namespace Maswadda.Application.Deploy;

/// <summary>Plain rules for names, paths and addresses in IIS, for the windows of the Deploy card. The helper checks again for itself.</summary>
public static class IisPlaces
{
    public const string DefaultSite = "Default Web Site";

    /// <summary>IIS puts an application into it that is made without a pool, so it is never deleted.</summary>
    public const string DefaultPool = "DefaultAppPool";

    /// <summary>The longest name IIS takes for a pool.</summary>
    public const int MaxName = 64;

    private const int FirstPort = 8080;
    private const int LastPort = 65_535;

    /// <summary>A name that IIS takes for a website or a pool.</summary>
    public static string NameFrom(string text)
    {
        string name = new([.. (text ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')')]);
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Project" : name.Length > MaxName ? name[..MaxName].Trim() : name;
    }

    /// <summary>Why IIS would refuse the name; null when it takes it.</summary>
    public static string? ProblemOfName(string text, string what)
    {
        string name = (text ?? string.Empty).Trim();
        return name.Length == 0 ? $"{what} needs a name."
            : name.Length > MaxName ? $"The name can have {MaxName} characters at most."
            : NameFrom(name) != name ? "A name has letters, digits, spaces and . - _ ( ) only."
            : null;
    }

    /// <summary>The first path that is offered: "/my-shop".</summary>
    public static string PathFrom(string text)
    {
        var path = new StringBuilder("/");
        foreach (char c in (text ?? string.Empty).Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                path.Append(char.ToLowerInvariant(c));
            }
            else if (path[^1] is not ('-' or '/'))
            {
                path.Append('-');
            }
        }

        string made = path.ToString().TrimEnd('-', '.');
        return made.Length > 1 ? made : "/app";
    }

    /// <summary>What was typed as a path of IIS: one slash before each part and none at the end.</summary>
    public static string CleanPath(string text) =>
        "/" + string.Join('/', (text ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Why a cleaned path can't be used; null when it can.</summary>
    public static string? ProblemOfPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path == "/")
        {
            return "Type a path, for example /shop or /shop/api.";
        }

        if (path.Length > 200)
        {
            return "The path is too long.";
        }

        return path[1..].Split('/').Any(part => part.Trim('.').Length == 0 || part.EndsWith('.') || !part.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'))
            ? "A path has letters, digits, - and _, with a / between its parts."
            : null;
    }

    /// <summary>The port, or null when the text is none.</summary>
    public static int? PortFrom(string text) =>
        int.TryParse((text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= LastPort ? port : null;

    /// <summary>A port that no website uses.</summary>
    public static int FreePort(IisPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        HashSet<int> used = [.. picture.Sites.SelectMany(s => s.Bindings).Select(b => b.Port)];
        return Enumerable.Range(FirstPort, 1000).FirstOrDefault(p => !used.Contains(p), FirstPort);
    }

    /// <summary>A host name of letters, digits, dots and hyphens. Empty is right too: every name.</summary>
    public static bool IsHostName(string text)
    {
        string host = (text ?? string.Empty).Trim();
        return host.Length == 0 || (host.Length <= 253 && host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') && Uri.CheckHostName(host) == UriHostNameType.Dns);
    }

    /// <summary>The website that already answers at the port and host name, or null.</summary>
    public static IisSite? SiteAt(IisPicture picture, int port, string hostName, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return picture.Sites.FirstOrDefault(s => !Same(s.Name, except) && s.Bindings.Any(b => b.Port == port && Same(b.HostName, (hostName ?? string.Empty).Trim())));
    }

    /// <summary>What a browser on this computer opens.</summary>
    public static string AddressOf(IReadOnlyList<IisBinding> bindings, string path)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        IisBinding? binding = bindings.FirstOrDefault(b => b.Protocol == "https" && b.HostName.Length > 0) ?? bindings.FirstOrDefault(b => b.Protocol == "http") ?? bindings.FirstOrDefault(b => b.Protocol == "https");
        if (binding is null)
        {
            return string.Empty;
        }

        string host = binding.HostName.Length > 0 ? binding.HostName : binding.Address is { Length: > 0 } address && address is not ("*" or "0.0.0.0" or "::" or "[::]") ? address : "localhost";
        bool isUsual = binding.Port == (binding.Protocol == "https" ? 443 : 80);
        return $"{binding.Protocol}://{host}{(isUsual ? string.Empty : $":{binding.Port.ToString(CultureInfo.InvariantCulture)}")}{path}";
    }

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>"port" or "name:port", one per line, as the bindings window shows them; bindings with a certificate are not in it.</summary>
    public static string BindingsText(IReadOnlyList<IisBinding> bindings) =>
        string.Join('\n', bindings.Where(b => b.Protocol == "http").Select(b => b.HostName.Length > 0 ? $"{b.HostName}:{b.Port}" : b.Port.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// The bindings with the typed http ones. All others stay as they are, and an http one that is still there keeps its address.
    /// </summary>
    /// <returns>Null with a problem, when a line is none.</returns>
    public static IReadOnlyList<IisBinding>? BindingsFrom(string text, IReadOnlyList<IisBinding> before, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(before);
        List<IisBinding> all = [];
        foreach (string line in (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = line.LastIndexOf(':');
            string host = colon < 0 ? string.Empty : line[..colon].Trim();
            if (PortFrom(line[(colon + 1)..]) is not { } port || !IsHostName(host) || (colon >= 0 && host.Length == 0))
            {
                problem = $"“{line}” is no address. Write a port, or a name and a port such as shop.example.com:80.";
                return null;
            }

            IisBinding? old = before.FirstOrDefault(b => b.Protocol == "http" && b.Port == port && Same(b.HostName, host));
            if (!all.Any(b => b.Port == port && Same(b.HostName, host)))
            {
                all.Add(old ?? new IisBinding("http", "*", port, host));
            }
        }

        all.AddRange(before.Where(b => b.Protocol != "http"));
        problem = all.Count == 0 ? "A website needs at least one address." : null;
        return problem is null ? all : null;
    }
}
