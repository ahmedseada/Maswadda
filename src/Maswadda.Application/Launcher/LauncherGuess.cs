using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Maswadda.Application.Launcher;

/// <summary>What one dropped, pasted or picked thing can be.</summary>
/// <param name="Apps">One: add it. Several: the user picks. None: <paramref name="Problem"/> says why.</param>
/// <param name="File">Set for a script that only starts other programs: <paramref name="Apps"/> are those, and this is the script itself.</param>
public sealed record LauncherFind(string Path, IReadOnlyList<LauncherApp> Apps, LauncherApp? File = null, string? Problem = null);

/// <summary>
/// The types a new database starts with, and what a folder or file most likely is. It reads only a few known project files
/// (package.json, angular.json, *.csproj, launchSettings.json, a batch file), each up to a size, and never runs anything.
/// Settings and secrets (.env, appsettings, user secrets) are not read.
/// </summary>
public static partial class LauncherGuess
{
    public static readonly Guid DotNet = new("6f1c1b60-0001-4c1e-9a51-3d5b8f0a0001");
    public static readonly Guid Node = new("6f1c1b60-0002-4c1e-9a51-3d5b8f0a0002");
    public static readonly Guid Script = new("6f1c1b60-0003-4c1e-9a51-3d5b8f0a0003");
    public static readonly Guid Program = new("6f1c1b60-0004-4c1e-9a51-3d5b8f0a0004");
    public static readonly Guid WebAddress = new("6f1c1b60-0005-4c1e-9a51-3d5b8f0a0005");

    private const int MaxFile = 1024 * 1024;
    private const int MaxEntries = 20_000;
    private const int MaxDepth = 3;
    private const int MaxApps = 30;

    internal static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "dist", "packages", "vendor", "wwwroot" };

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static IReadOnlyList<LauncherAppType> DefaultTypes { get; } =
    [
        new(DotNet, ".NET", IsProject: true, "dotnet run", "sln", 0),
        new(Node, "Angular / Node", IsProject: true, "npm start", Order: 1),
        new(Script, "Script", IsProject: false, Order: 2),
        new(Program, "Program", IsProject: false, Order: 3),
        new(WebAddress, "Web address", IsProject: false, Order: 4)
    ];

    /// <summary>Reads the disk: not for the UI thread.</summary>
    public static LauncherFind For(string path, IReadOnlyList<LauncherAppType> types, IShortcutReader? shortcuts = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(types);
        path = path.Trim().Trim('"');
        try
        {
            LauncherFind find = Look(path, shortcuts, ct);
            return find with { Apps = [.. find.Apps.Select(Known)], File = find.File is null ? null : Known(find.File) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new LauncherFind(path, [], Problem: $"{path} can't be read.");
        }

        // The user may have removed a default type.
        LauncherApp Known(LauncherApp app) => types.Any(t => t.Id == app.TypeId) ? app : app with { TypeId = null };
    }

    private static LauncherFind Look(string path, IShortcutReader? shortcuts, CancellationToken ct)
    {
        if (LauncherCommand.IsWebAddress(path))
        {
            return One(path, new LauncherApp { Name = new Uri(path).Host, Path = path, TypeId = WebAddress });
        }

        if (Directory.Exists(path))
        {
            return InFolder(path, ct);
        }

        if (!File.Exists(path))
        {
            return new LauncherFind(path, [], Problem: $"Not found: {path}");
        }

        string folder = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        switch (Path.GetExtension(path).ToUpperInvariant())
        {
            case ".LNK":
                // A shortcut that adds nothing is just its target. One with arguments or a folder of its own is a service of its own.
                ShortcutTarget? target = shortcuts?.Read(path);
                bool isPlain = target is not null && target.Arguments.Trim().Length == 0 && (Directory.Exists(target.Path)
                    || (File.Exists(target.Path) && (target.Folder.Length == 0 || SameFolder(target.Folder, Path.GetDirectoryName(target.Path)))));
                if (isPlain && !LauncherCommand.IsShortcut(target!.Path))
                {
                    LauncherFind find = Look(target.Path, shortcuts, ct);
                    return find.Apps.Count == 1 && File.Exists(target.Path) ? find with { Apps = [find.Apps[0] with { Name = name }] } : find;
                }

                return One(path, new LauncherApp { Name = name, Path = path, TypeId = Program });
            case ".URL":
                string? address = Read(path)?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..];
                return address is not null && LauncherCommand.IsWebAddress(address)
                    ? One(path, new LauncherApp { Name = name, Path = address, TypeId = WebAddress })
                    : new LauncherFind(path, [], Problem: $"{Path.GetFileName(path)} has no web address in it.");
            case ".BAT" or ".CMD":
                var script = new LauncherApp { Name = name, Path = path, TypeId = Script };
                IReadOnlyList<LauncherApp> started = StartedBy(Read(path) ?? string.Empty, folder);
                return started.Count > 0 ? new LauncherFind(path, started, script) : One(path, script);
            case ".PS1":
                return One(path, new LauncherApp { Name = name, Path = path, TypeId = Script });
            case ".EXE" or ".COM":
                return One(path, new LauncherApp { Name = name, Path = path, TypeId = Program });
            case ".CSPROJ" or ".FSPROJ" or ".VBPROJ":
                return One(path, DotNetApp(path));
            case ".SLN" or ".SLNX":
                return InFolder(folder, ct);
            default:
                return Path.GetFileName(path).Equals("package.json", StringComparison.OrdinalIgnoreCase) && NodeApp(path) is { } node
                    ? One(path, node)
                    : One(path, new LauncherApp { Name = name, Path = path });
        }
    }

    private static LauncherFind One(string path, LauncherApp app) => new(path, [app]);

    private static bool SameFolder(string a, string? b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b ?? string.Empty), StringComparison.OrdinalIgnoreCase);

    private static LauncherFind InFolder(string folder, CancellationToken ct)
    {
        List<LauncherApp> apps = ProjectsIn(folder, depth: 0, ct);
        if (apps.Count == 0)
        {
            apps = ProjectsIn(folder, MaxDepth, ct);
        }

        if (apps.Count > 0)
        {
            return new LauncherFind(folder, apps);
        }

        // Nothing certain. A script with a telling name is a guess; else the row asks for a command.
        string? script = new[] { "start.cmd", "start.bat", "run.cmd", "run.bat" }.FirstOrDefault(n => File.Exists(Path.Combine(folder, n)));
        string command = script ?? (new[] { "docker-compose.yml", "compose.yaml", "compose.yml" }.Any(n => File.Exists(Path.Combine(folder, n))) ? "docker compose up" : string.Empty);
        return One(folder, new LauncherApp { Name = NameOf(folder), Path = folder, StartCommand = command, IsUnsure = command.Length > 0 });
    }

    private static List<LauncherApp> ProjectsIn(string root, int depth, CancellationToken ct)
    {
        var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry e) => e.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = depth > 0, MaxRecursionDepth = depth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint })
        {
            // Every entry is counted through here, so a huge folder ends too.
            ShouldRecursePredicate = (ref FileSystemEntry e) => !e.FileName.StartsWith(".") && !SkippedFolders.Contains(e.FileName.ToString())
        };
        List<LauncherApp> apps = [];
        foreach (string file in files.Take(MaxEntries))
        {
            ct.ThrowIfCancellationRequested();
            LauncherApp? app = Path.GetFileName(file).Equals("package.json", StringComparison.OrdinalIgnoreCase) ? NodeApp(file)
                : IsDotNetProject(file) && CanRun(file) ? DotNetApp(file) : null;
            if (app is not null)
            {
                apps.Add(app);
                if (apps.Count == MaxApps)
                {
                    break;
                }
            }
        }

        return [.. apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    internal static string NameOf(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    internal static bool IsDotNetProject(string file) => Path.GetExtension(file).ToUpperInvariant() is ".CSPROJ" or ".FSPROJ" or ".VBPROJ";

    /// <summary>A program or a web app, and not a project of tests.</summary>
    private static bool CanRun(string project)
    {
        if (Read(project) is not { } text || text.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XElement root = XElement.Load(reader);
            string? output = root.Descendants().LastOrDefault(e => e.Name.LocalName == "OutputType")?.Value.Trim();
            return output is null
                ? root.Attribute("Sdk")?.Value is "Microsoft.NET.Sdk.Web" or "Microsoft.NET.Sdk.Worker" or "Microsoft.NET.Sdk.BlazorWebAssembly"
                : output.Equals("Exe", StringComparison.OrdinalIgnoreCase) || output.Equals("WinExe", StringComparison.OrdinalIgnoreCase);
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static LauncherApp DotNetApp(string project)
    {
        string folder = Path.GetDirectoryName(project)!;
        bool isAlone = Directory.EnumerateFiles(folder, "*.*proj").Count(IsDotNetProject) == 1;
        return new LauncherApp
        {
            Name = Path.GetFileNameWithoutExtension(project),
            Path = folder,
            TypeId = DotNet,
            StartCommand = isAlone ? string.Empty : $"dotnet run --project \"{Path.GetFileName(project)}\"",
            Port = PortOfDotNet(folder)
        };
    }

    /// <summary>The address of the profile that <c>dotnet run</c> uses: the first one that starts the project.</summary>
    private static string PortOfDotNet(string folder)
    {
        string file = Path.Combine(folder, "Properties", "launchSettings.json");
        return File.Exists(file) ? InJson(file, root =>
        {
            foreach (JsonProperty profile in root.GetProperty("profiles").EnumerateObject())
            {
                if (profile.Value.TryGetProperty("commandName", out JsonElement kind) && kind.GetString() == "Project")
                {
                    string[] addresses = profile.Value.TryGetProperty("applicationUrl", out JsonElement value) ? (value.GetString() ?? string.Empty).Split(';') : [];
                    return Uri.TryCreate(addresses.FirstOrDefault(a => a.StartsWith("http:", StringComparison.OrdinalIgnoreCase)) ?? addresses.FirstOrDefault(), UriKind.Absolute, out Uri? address)
                        ? address.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : string.Empty;
                }
            }

            return string.Empty;
        }) ?? string.Empty : string.Empty;
    }

    /// <summary>Null when it has no script that starts something.</summary>
    private static LauncherApp? NodeApp(string packageFile)
    {
        string folder = Path.GetDirectoryName(packageFile)!;
        return InJson(packageFile, root =>
        {
            if (!root.TryGetProperty("scripts", out JsonElement scripts) || scripts.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? script = new[] { "start", "dev", "serve" }.FirstOrDefault(s => scripts.TryGetProperty(s, out _));
            if (script is null)
            {
                return null;
            }

            string runs = scripts.GetProperty(script).GetString() ?? string.Empty;
            return new LauncherApp
            {
                Name = NameOf(folder),
                Path = folder,
                TypeId = Node,
                StartCommand = script == "start" ? string.Empty : $"npm run {script}",
                Port = PortOption().Match(runs) is { Success: true } port ? port.Groups[1].Value
                    : AngularServe().IsMatch(runs) ? PortOfAngular(folder) : string.Empty,
                IsUnsure = script == "serve"
            };
        });
    }

    private static string PortOfAngular(string folder)
    {
        string file = Path.Combine(folder, "angular.json");
        return (File.Exists(file) ? InJson(file, root => root.GetProperty("projects").EnumerateObject()
            .Select(p => p.Value.TryGetProperty("architect", out JsonElement architect) && architect.TryGetProperty("serve", out JsonElement serve)
                && serve.TryGetProperty("options", out JsonElement options) && options.TryGetProperty("port", out JsonElement port) ? port.ToString() : null)
            .FirstOrDefault(p => p is not null)) : null) ?? "4200";
    }

    /// <summary>
    /// The services in a batch file whose lines are like <c>start "Vault" cmd /k "D: &amp;&amp; cd D:\Tools\Vault &amp;&amp; start.cmd"</c>.
    /// Any other line is left alone: it is only read, never run.
    /// </summary>
    internal static IReadOnlyList<LauncherApp> StartedBy(string script, string scriptFolder)
    {
        List<LauncherApp> apps = [];
        foreach (string line in script.Split('\n').Take(1_000))
        {
            if (StartLine().Match(line.Trim()) is not { Success: true } match || match.Groups["name"].Value.Trim() is not { Length: > 0 } name)
            {
                continue;
            }

            string folder = scriptFolder;
            List<string> commands = [];
            foreach (string part in match.Groups["inner"].Value.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (ChangeFolder().Match(part) is { Success: true } change && commands.Count == 0)
                {
                    folder = Path.Combine(folder, change.Groups["folder"].Value.Trim());
                }
                else if (!DriveOnly().IsMatch(part))
                {
                    commands.Add(part);
                }
            }

            // A %name% has its value only inside the running script.
            if (commands.Count > 0 && !match.Value.Contains('%', StringComparison.Ordinal) && apps.Count < MaxApps)
            {
                apps.Add(new LauncherApp { Name = name, Path = folder, TypeId = Script, StartCommand = string.Join(" && ", commands) });
            }
        }

        return apps;
    }

    internal static string? Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxFile)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Null when the file is not as expected.</summary>
    internal static T? InJson<T>(string file, Func<JsonElement, T?> read)
        where T : class
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(Read(file) ?? "{}", Lenient);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"--port[ =](\d{2,5})\b")]
    private static partial Regex PortOption();

    [GeneratedRegex(@"\bng (?:s|serve)\b")]
    private static partial Regex AngularServe();

    [GeneratedRegex("""^@?start\s+"(?<name>[^"]*)"\s+(?:/(?:min|max|wait|b)\s+)*"?(?:[^"\s]*\\)?cmd(?:\.exe)?"?\s+/[kc]\s+(?:"(?<inner>.+)"|(?<inner>[^"].*))$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StartLine();

    [GeneratedRegex("""^(?:cd|chdir|pushd)\s+(?:/d\s+)?"?(?<folder>[^"]+)"?$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangeFolder();

    [GeneratedRegex("^[a-z]:$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DriveOnly();
}
