using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.TestServers;

/// <summary>A file of a published folder, with its path from that folder.</summary>
public sealed record SiteFile(string Path, long Length);

/// <summary>What a published folder is: an ASP.NET Core app, or files that nginx gives out as they are.</summary>
/// <param name="Files">Every file; none is left out silently.</param>
/// <param name="App">The app's name (<c>Shop</c> of <c>Shop.runtimeconfig.json</c>); null for a static site.</param>
/// <param name="AppFile">The program or library that starts it.</param>
/// <param name="Root">For a static site the folder in it that nginx gives out; empty for the folder itself.</param>
public sealed partial record PublishedSite(string Folder, IReadOnlyList<SiteFile> Files, long Bytes, string? App, string? AppFile, string Root)
{
    public const long MaxBytes = 1024L * 1024 * 1024;
    public const int MaxFiles = 50_000;

    private const long MaxSettings = 1024 * 1024;
    private const string Runtime = ".runtimeconfig.json";

    private static readonly string[] Indexes = ["index.html", "index.htm"];
    private static readonly string[] CommonNames = ["publish", "published", "wwwroot", "dist", "build", "out", "output", "html", "public", "www", "release", "debug", "bin", "artifacts", "browser"];
    private static readonly string[] SecretEndings = ["connectionstring", "connectionstr", "dbconnection", "databaseurl", "redisurl", "mongourl", "mongouri", "amqpurl", "dsn", "passphrase", "salt"];
    private static readonly string[] SettingTypes = [".json", ".config", ".xml", ".ini", ".yml", ".yaml", ".toml", ".properties", ".env", ".txt"];

    /// <summary>Looks at every file of the folder. It changes nothing and can take a while: call it in the background.</summary>
    /// <exception cref="TestServerException">It can't be tested, with the reason.</exception>
    public static PublishedSite Read(string folder, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (!Directory.Exists(folder))
        {
            throw new TestServerException("The folder is not there any more. Choose it again.");
        }

        List<SiteFile> files = Look(folder, ct);
        HashSet<string> top = files.Where(f => !f.Path.Contains(Path.DirectorySeparatorChar)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long bytes = files.Sum(f => f.Length);
        string[] apps = [.. top.Where(f => f.EndsWith(Runtime, StringComparison.OrdinalIgnoreCase) && IsWebApp(Path.Combine(folder, f))).Select(f => f[..^Runtime.Length])];
        if (apps.Length > 1)
        {
            throw new TestServerException($"The folder holds several apps: {string.Join(", ", apps.Order(StringComparer.OrdinalIgnoreCase).Take(5))}. Choose a folder with one.");
        }

        if (apps is [var app])
        {
            string? file = new[] { app + ".exe", app + ".dll" }.FirstOrDefault(top.Contains)
                ?? throw new TestServerException($"The folder has the settings of {app}, but not its program. Publish it again.");
            return new PublishedSite(folder, files, bytes, app, file, string.Empty);
        }

        if (top.FirstOrDefault(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)) is not null)
        {
            throw new TestServerException("This is the source of a project. Publish it first (dotnet publish), then choose the published folder.");
        }

        HashSet<string> all = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Indexes.Any(all.Contains) ? new PublishedSite(folder, files, bytes, null, null, string.Empty)
            : Indexes.Any(i => all.Contains(Path.Combine("wwwroot", i))) ? new PublishedSite(folder, files, bytes, null, null, "wwwroot")
            : throw new TestServerException("There is no website in it: no index.html and no published ASP.NET Core app.");
    }

    /// <summary>A name for the site: its app's, else that of the first folder that is not called "publish" or the like. It asks the disk.</summary>
    public static string? NameOf(string folder)
    {
        try
        {
            if (Directory.EnumerateFiles(folder, "*" + Runtime).FirstOrDefault() is { } app)
            {
                return Path.GetFileName(app)[..^Runtime.Length];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Start tells what is wrong with it.
        }

        DirectoryInfo? at = new(folder);
        while (at is { Parent: not null } && (CommonNames.Contains(at.Name, StringComparer.OrdinalIgnoreCase) || at.Name.StartsWith("net", StringComparison.OrdinalIgnoreCase) && at.Name.Contains('.')))
        {
            at = at.Parent;
        }

        return at?.Parent is null ? null : at.Name;
    }

    /// <summary>
    /// Settings that look like passwords or keys, as "file › name" and never with a value. It tells too much rather than too little.
    /// </summary>
    public IReadOnlyList<string> FindSecrets(CancellationToken ct = default)
    {
        var found = new List<string>();
        foreach (SiteFile file in Files)
        {
            ct.ThrowIfCancellationRequested();
            found.AddRange(SecretsIn(file.Path, file.Length, App is not null, () => File.ReadAllText(Path.Combine(Folder, file.Path))));
        }

        return found;
    }

    /// <summary>What <see cref="FindSecrets"/> says about one file.</summary>
    /// <param name="path">From the published folder.</param>
    /// <param name="isOfApp">Of an ASP.NET Core app, whose settings are at the top.</param>
    /// <param name="read">Its text; only asked when it can be a settings file.</param>
    public static IReadOnlyList<string> SecretsIn(string path, long length, bool isOfApp, Func<string> read)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(read);
        if (CredentialFileDetector.Detect(path) is not null)
        {
            return [path];
        }

        string name = Path.GetFileName(path);
        if (length is 0 or > MaxSettings || !SettingTypes.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
            || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(Runtime, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        string text = read();
        List<string> names = isOfApp && !path.Contains(Path.DirectorySeparatorChar) && Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase) ? SecretNames(text) : [];
        return names.Count > 0 ? [.. names.Select(n => $"{path} › {n}")] : CredentialFileDetector.Detect(path, text) is not null ? [path] : [];
    }

    /// <summary>
    /// The one look at a setting or variable: a name such as DB_PASSWORD, API_KEY or CONNECTION_STRING, or a value that is a key or
    /// holds a password. It says yes too often rather than too rarely.
    /// </summary>
    public static bool LooksSecret(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        string plain = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return ApiRequestRules.IsSecretName(name) || ApiRequestRules.IsSecretName(name.Split('_', ':', '.', '-')[^1]) || SecretEndings.Any(e => plain.EndsWith(e, StringComparison.Ordinal)) || plain.StartsWith("connectionstrings", StringComparison.Ordinal)
            || CredentialFileDetector.Detect("settings", value) is not null || HoldsPassword().IsMatch(value);
    }

    private static List<string> SecretNames(string json)
    {
        var names = new List<string>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            Walk(document.RootElement, string.Empty, string.Empty);
        }
        catch (JsonException)
        {
            // Not a settings file that can be read; its text is looked at as a whole.
        }

        return names;

        void Walk(JsonElement element, string path, string name)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        Walk(property.Value, path.Length == 0 ? property.Name : $"{path}:{property.Name}", property.Name);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        Walk(item, path, name);
                    }

                    break;
                case JsonValueKind.String when element.GetString() is { Length: > 0 } value
                    && (ApiRequestRules.IsSecretName(name) || CredentialFileDetector.Detect("settings", value) is not null) && !names.Contains(path):
                    names.Add(path);
                    break;
            }
        }
    }

    private static List<SiteFile> Look(string folder, CancellationToken ct)
    {
        var files = new List<SiteFile>();
        long bytes = 0;
        var open = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
        while (open.TryPop(out DirectoryInfo? next))
        {
            try
            {
                foreach (FileSystemInfo entry in next.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    ct.ThrowIfCancellationRequested();
                    string path = Path.GetRelativePath(folder, entry.FullName);
                    if (entry.LinkTarget is not null)
                    {
                        throw new TestServerException($"“{path}” is a link to another place, which is not copied. Put the files themselves there, then start again.");
                    }

                    if (entry is DirectoryInfo inner)
                    {
                        open.Push(inner);
                        continue;
                    }

                    files.Add(new SiteFile(path, ((FileInfo)entry).Length));
                    bytes += files[^1].Length;
                    if (bytes > MaxBytes || files.Count > MaxFiles)
                    {
                        throw new TestServerException($"The folder is too large: the card copies up to {MaxBytes / 1024 / 1024 / 1024} GB and {MaxFiles:N0} files. Choose only the published folder.");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new TestServerException($"“{Path.GetRelativePath(folder, next.FullName)}” could not be read: {ex.Message}", ex);
            }
        }

        return files;
    }

    private static bool IsWebApp(string file)
    {
        try
        {
            return File.ReadAllText(file).Contains("Microsoft.AspNetCore.App", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TestServerException($"“{Path.GetFileName(file)}” could not be read: {ex.Message}", ex);
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]*://[^\s/:@]*:[^\s/@]+@|(?:^|;)\s*(?:password|pwd|accountkey|sharedaccesskey)\s*=\s*[^;\s]", RegexOptions.IgnoreCase)]
    private static partial Regex HoldsPassword();
}
