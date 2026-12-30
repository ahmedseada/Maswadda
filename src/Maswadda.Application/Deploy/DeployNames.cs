namespace Maswadda.Application.Deploy;

/// <summary>Names for the projects of a Deploy card and for their folders. It asks no disk.</summary>
public static class DeployNames
{
    public const int MaxName = 100;

    private const int MaxLevels = 8;

    /// <summary>Names that many projects have, so they say nothing of this one.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "host", "api", "web", "webapi", "webapp", "server", "app", "application", "site", "website", "client", "ui", "frontend", "backend", "service", "main", "program", "startup", "presentation"
    };

    /// <summary>Folders that only hold others, or a published result.</summary>
    private static readonly HashSet<string> Between = new(StringComparer.OrdinalIgnoreCase)
    {
        "src", "source", "sources", "code", "apps", "projects", "packages", "services", "bin", "release", "debug", "publish", "published", "dist", "build", "out", "output", "www", "wwwroot", "browser", "html", "public", "artifacts"
    };

    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })], StringComparer.OrdinalIgnoreCase);

    private static readonly char[] NotInAFolder = [.. "<>:\"/\\|?*", .. Enumerable.Range(0, 32).Select(c => (char)c)];

    /// <summary>
    /// The first name that is offered: the project's own, or one with the folders above it when that says nothing ("Host" in
    /// Dalil\src\Host is "Dalil Host") or is taken.
    /// </summary>
    /// <param name="folder">The project's folder.</param>
    public static string Suggest(string name, string folder, Func<string, bool> isTaken)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        name = Clean(name);
        if (name.Length > 0 && !Common.Contains(name) && !isTaken(name))
        {
            return name;
        }

        string? at = Path.TrimEndingDirectorySeparator(folder ?? string.Empty);
        for (int level = 0; level < MaxLevels && !string.IsNullOrEmpty(at); level++, at = Path.GetDirectoryName(at))
        {
            string above = Path.GetFileName(at);
            if (above.Length == 0 || Common.Contains(above) || Between.Contains(above) || IisPlaces.Same(above, name) || (above.StartsWith("net", StringComparison.OrdinalIgnoreCase) && above.Contains('.', StringComparison.Ordinal)))
            {
                continue;
            }

            string offer = Clean(name.Length == 0 || above.EndsWith(name, StringComparison.OrdinalIgnoreCase) || above.Split('.', '-', '_', ' ').Contains(name, StringComparer.OrdinalIgnoreCase) ? above : $"{above} {name}");
            if (!isTaken(offer))
            {
                return offer;
            }
        }

        return Unique(name.Length == 0 ? "Project" : name, isTaken);
    }

    /// <summary>The name, or with a number behind it when it is taken.</summary>
    public static string Unique(string name, Func<string, bool> isTaken)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        name = Clean(name);
        return !isTaken(name) ? name : Enumerable.Range(2, int.MaxValue - 2).Select(n => $"{(name.Length > MaxName - 8 ? name[..(MaxName - 8)] : name)} {n}").First(n => !isTaken(n));
    }

    /// <summary>The folder of a project that is named by its folder or by its file.</summary>
    public static string FolderOfSource(string source) =>
        Path.GetExtension(source).ToUpperInvariant() is ".CSPROJ" or ".FSPROJ" or ".VBPROJ" or ".SLN" or ".SLNX" or ".JSON" ? Path.GetDirectoryName(source) ?? source : source;

    public static string Clean(string? name) => (name ?? string.Empty).Trim() is { Length: > MaxName } trimmed ? trimmed[..MaxName].Trim() : (name ?? string.Empty).Trim();

    /// <summary>The name as Windows takes it for a folder.</summary>
    public static string FolderFrom(string name)
    {
        string folder = new string([.. Clean(name).Select(c => NotInAFolder.Contains(c) ? '-' : c)]).Trim().TrimEnd('.', ' ');
        return folder.Length == 0 ? "Project" : Reserved.Contains(folder.Split('.')[0].Trim()) ? $"_{folder}" : folder;
    }
}

/// <summary>Where a copy of a project's published files goes on this PC.</summary>
public sealed record DeployFolder(string Root, string Name)
{
    public string Path => System.IO.Path.Combine(Root, Name);
}
