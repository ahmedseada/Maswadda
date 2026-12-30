using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Launcher;

namespace Maswadda.Application.Deploy;

public enum PublishTool
{
    DotNet,

    /// <summary>The project's own ng.</summary>
    Angular,

    /// <summary>A build script of package.json.</summary>
    Script,

    /// <summary>The folder is published already.</summary>
    None
}

/// <summary>One environment, and how it is built.</summary>
/// <param name="Script">The script of package.json.</param>
/// <param name="Mode">Handed to that script as <c>--mode</c>; empty for a script that is for this environment alone.</param>
/// <param name="Outputs">Folders where the result can be, the likeliest first.</param>
public sealed record PublishWay(string Environment, string Script = "", string Mode = "", IReadOnlyList<string>? Outputs = null);

/// <summary>
/// What a folder or project file publishes, and how. It reads the project files (*.csproj, package.json, angular.json, the
/// Vite settings), each up to a size, and of .env files only the names. It runs nothing.
/// </summary>
/// <param name="Folder">Where the command runs.</param>
/// <param name="Project">The project file, or the name of the app in an Angular workspace.</param>
/// <param name="Ways">The usual one first; never empty.</param>
public sealed partial record PublishPlan(PublishTool Tool, string Name, DeployKind Kind, string Folder, string Project, IReadOnlyList<PublishWay> Ways)
{
    private const int MaxEntries = 20_000;
    private const int MaxDepth = 3;
    private const int MaxNamed = 5;

    private static readonly string[] ViteSettings = ["vite.config.ts", "vite.config.js", "vite.config.mts", "vite.config.mjs"];
    private static readonly string[] CommonOutputs = ["dist", "build", "out", Path.Combine(".output", "public"), "www"];

    /// <summary>Endings of build scripts that are no environment.</summary>
    private static readonly HashSet<string> OtherScripts = new(StringComparer.OrdinalIgnoreCase)
    {
        "watch", "types", "type", "lib", "libs", "docs", "storybook", "analyze", "server", "client", "ssr", "css", "icons", "only", "clean", "all", "test", "tests"
    };

    /// <summary>The same for every way to name the same project.</summary>
    public string Key => $"{(Tool == PublishTool.DotNet ? Project : Folder)}|{(Tool == PublishTool.Angular ? Project : string.Empty)}";

    /// <summary>There is a project in it that can be published, or several to choose from. Reads the disk: not for the UI thread.</summary>
    public static bool CanPublish(string source, CancellationToken ct = default)
    {
        try
        {
            return Find(source, ct).Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Reads the disk: not for the UI thread.</summary>
    /// <exception cref="DeployException">It can't be published, with the reason.</exception>
    public static PublishPlan For(string source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        try
        {
            if (!Directory.Exists(source) && !File.Exists(source))
            {
                throw new DeployException($"Not found: {source}");
            }

            List<string> found = Find(source, ct);
            if (found.Count > 1)
            {
                string root = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
                throw new DeployException($"There are several projects in it: {Names(found.Select(f => Path.GetRelativePath(root, f)))}. Add the one to publish by its own folder or project file.");
            }

            if (found is [var one])
            {
                return File.Exists(one) ? OfDotNet(one) : OfNode(one);
            }

            return Directory.Exists(source) && IsPublished(source)
                ? new PublishPlan(PublishTool.None, LauncherGuess.NameOf(source), DeployKind.Static, Full(source), string.Empty, [new PublishWay(string.Empty)])
                : throw new DeployException("There is no project in it that can be published: no ASP.NET Core project and no package.json with a build script.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DeployException($"The project could not be read: {ex.Message}", ex);
        }
    }

    /// <summary>A name that can stand in a command line as it is.</summary>
    public static bool IsPlainName(string name) => PlainName().IsMatch(name);

    /// <summary>Project files of .NET web apps, and folders of npm projects.</summary>
    private static List<string> Find(string source, CancellationToken ct)
    {
        if (File.Exists(source))
        {
            string folder = Path.GetDirectoryName(Full(source))!;
            return LauncherGuess.IsDotNetProject(source) ? WebKindOf(source) is null ? [] : [Full(source)]
                : Path.GetFileName(source).ToUpperInvariant() is "PACKAGE.JSON" or "ANGULAR.JSON" ? CanBuild(folder) ? [folder] : []
                : Path.GetExtension(source).ToUpperInvariant() is ".SLN" or ".SLNX" ? Find(folder, ct)
                : [];
        }

        if (!Directory.Exists(source))
        {
            return [];
        }

        source = Full(source);
        List<string> here = [.. Directory.EnumerateFiles(source, "*.*proj").Where(f => WebKindOf(f) is not null).Order(StringComparer.OrdinalIgnoreCase)];
        return here.Count > 0 ? here
            : CanBuild(source) || WorkspaceOf(source) is not null ? [source]
            : Below(source, ct);
    }

    private static List<string> Below(string source, CancellationToken ct)
    {
        var files = new FileSystemEnumerable<string>(source, (ref FileSystemEntry e) => e.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = MaxDepth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint })
        {
            ShouldRecursePredicate = (ref FileSystemEntry e) => !e.FileName.StartsWith(".") && !LauncherGuess.SkippedFolders.Contains(e.FileName.ToString())
        };
        List<string> found = [];
        foreach (string file in files.Take(MaxEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (WebKindOf(file) is not null)
            {
                found.Add(file);
            }
            else if (Path.GetFileName(file).Equals("package.json", StringComparison.OrdinalIgnoreCase) && CanBuild(Path.GetDirectoryName(file)!))
            {
                found.Add(Path.GetDirectoryName(file)!);
            }
        }

        return [.. found.Order(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool CanBuild(string folder) => File.Exists(Path.Combine(folder, "angular.json")) ? AppsIn(folder).Count > 0 : ScriptsOf(folder).Keys.Any(IsBuild);

    private static bool IsPublished(string folder) =>
        File.Exists(Path.Combine(folder, "index.html")) || File.Exists(Path.Combine(folder, "wwwroot", "index.html")) || Directory.EnumerateFiles(folder, "*.runtimeconfig.json").Any();

    /// <summary>Null for a file that is no .NET project for the web, or one of tests.</summary>
    private static DeployKind? WebKindOf(string file)
    {
        if (!LauncherGuess.IsDotNetProject(file) || LauncherGuess.Read(file) is not { } text || text.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string sdk = Xml(text)?.Attribute("Sdk")?.Value.Split('/')[0] ?? string.Empty;
        return sdk.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) ? DeployKind.AspNetCore
            : sdk.Equals("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase) ? DeployKind.Static
            : null;
    }

    private static PublishPlan OfDotNet(string project)
    {
        string own = Xml(LauncherGuess.Read(project) ?? string.Empty)?.Descendants().LastOrDefault(e => e.Name.LocalName == "Configurations")?.Value ?? string.Empty;
        IEnumerable<string> names = own.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(IsPlainName);
        return new PublishPlan(PublishTool.DotNet, Path.GetFileNameWithoutExtension(project), WebKindOf(project)!.Value, Path.GetDirectoryName(project)!, project,
            [.. names.Append("Release").Append("Debug").Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => Rank(n, "Release", "Debug")).Select(n => new PublishWay(n))]);
    }

    private static PublishPlan OfNode(string folder)
    {
        string? workspace = File.Exists(Path.Combine(folder, "angular.json")) ? folder : WorkspaceOf(folder);
        return workspace is null ? OfScripts(folder) : OfAngular(folder, workspace);
    }

    private static PublishPlan OfAngular(string folder, string workspace)
    {
        IReadOnlyList<AngularApp> apps = AppsIn(workspace);
        AngularApp app = apps.FirstOrDefault(a => Same(a.Root, folder)) ?? (apps.Count == 1 ? apps[0]
            : throw new DeployException($"This Angular workspace has several apps: {Names(apps.Select(a => $"{a.Name} ({Path.GetRelativePath(workspace, a.Root)})"))}. Add the folder of the one to publish."));
        if (!AppName().IsMatch(app.Name))
        {
            throw new DeployException($"The app's name in angular.json can't be used in a command: {app.Name}");
        }

        return new PublishPlan(PublishTool.Angular, app.Name, DeployKind.Static, workspace, app.Name, app.Ways);
    }

    private sealed record AngularApp(string Name, string Root, IReadOnlyList<PublishWay> Ways);

    private static IReadOnlyList<AngularApp> AppsIn(string workspace) => LauncherGuess.InJson(Path.Combine(workspace, "angular.json"), root =>
    {
        List<AngularApp> apps = [];
        foreach (JsonProperty project in root.GetProperty("projects").EnumerateObject())
        {
            if (project.Value.ValueKind != JsonValueKind.Object || Text(project.Value, "projectType") == "library"
                || (Part(project.Value, "architect") ?? Part(project.Value, "targets")) is not { } targets || Part(targets, "build") is not { } build)
            {
                continue;
            }

            JsonElement? options = Part(build, "options");
            List<PublishWay> ways = [];
            foreach (JsonProperty configuration in Part(build, "configurations")?.EnumerateObject() ?? default)
            {
                if (IsPlainName(configuration.Name))
                {
                    ways.Add(new PublishWay(configuration.Name, Outputs: OutputsOf(configuration.Value) ?? OutputsOf(options) ?? OutputsOfTarget(targets, project.Name, configuration.Value)));
                }
            }

            apps.Add(new AngularApp(project.Name, Full(Path.Combine(workspace, Text(project.Value, "root") ?? string.Empty)),
                ways.Count == 0 ? [new PublishWay(string.Empty, Outputs: OutputsOf(options) ?? Default())] : [.. ways.OrderBy(Rank).Select(w => w with { Outputs = w.Outputs ?? Default() })]));

            IReadOnlyList<string> Default() => Browser(Path.Combine("dist", project.Name), "browser");
        }

        return apps;

        // Some builders, such as Native Federation, only wrap another target of the project: "shop:esbuild:staging".
        IReadOnlyList<string>? OutputsOfTarget(JsonElement targets, string project, JsonElement configuration)
        {
            if (configuration.ValueKind != JsonValueKind.Object || Text(configuration, "target")?.Split(':') is not [var of, var name, ..] parts || of != project || Part(targets, name) is not { } target)
            {
                return null;
            }

            JsonElement? chosen = parts.Length > 2 && Part(target, "configurations") is { } all ? Part(all, parts[2]) : null;
            return OutputsOf(chosen) ?? OutputsOf(Part(target, "options"));
        }

        // "dist/shop", or { "base": "dist/shop", "browser": "" }.
        IReadOnlyList<string>? OutputsOf(JsonElement? settings) =>
            settings is not { ValueKind: JsonValueKind.Object } set || !set.TryGetProperty("outputPath", out JsonElement path) ? null
            : path.ValueKind == JsonValueKind.String ? Browser(path.GetString()!, "browser")
            : Text(path, "base") is { } to ? Browser(to, Text(path, "browser") ?? "browser") : null;

        IReadOnlyList<string> Browser(string to, string browser) => [Full(Path.Combine(workspace, to, browser)), Full(Path.Combine(workspace, to))];
    }) ?? [];

    /// <summary>The Angular workspace that has an app in exactly this folder.</summary>
    private static string? WorkspaceOf(string folder)
    {
        for (string? at = Path.GetDirectoryName(folder); at is not null; at = Directory.Exists(Path.Combine(at, ".git")) ? null : Path.GetDirectoryName(at))
        {
            if (File.Exists(Path.Combine(at, "angular.json")))
            {
                return AppsIn(at).Any(a => Same(a.Root, folder)) ? at : null;
            }
        }

        return null;
    }

    private static PublishPlan OfScripts(string folder)
    {
        Dictionary<string, string> scripts = ScriptsOf(folder);
        List<PublishWay> ways = [];
        foreach (string name in scripts.Keys.Where(n => IsBuild(n) && n != "build"))
        {
            ways.Add(new PublishWay(name["build".Length..].Trim(':', '-', '.'), name));
        }

        if (scripts.TryGetValue("build", out string? build))
        {
            Add("production", string.Empty);
            foreach (string mode in TakesMode(build) ? ModesIn(folder) : [])
            {
                Add(mode, mode);
            }
        }

        string? settings = ViteSettings.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);
        string? to = settings is null ? null : ViteOutput().Match(LauncherGuess.Read(settings) ?? string.Empty) is { Success: true } match ? match.Groups["to"].Value : null;
        return new PublishPlan(PublishTool.Script, LauncherGuess.NameOf(folder), DeployKind.Static, folder, string.Empty, [.. ways.OrderBy(Rank).ThenBy(w => w.Environment, StringComparer.OrdinalIgnoreCase)
            .Select(w => w with { Outputs = OutputsOf(scripts[w.Script]) })]);

        // A script of its own knows its environment better than a mode.
        void Add(string environment, string mode)
        {
            if (!ways.Any(w => w.Environment.Equals(environment, StringComparison.OrdinalIgnoreCase)))
            {
                ways.Add(new PublishWay(environment, "build", mode));
            }
        }

        IReadOnlyList<string> OutputsOf(string script) =>
        [
            .. new[] { ScriptOutput().Match(script) is { Success: true } own ? own.Groups["to"].Value.Trim('"', '\'') : null, to }.OfType<string>().Concat(CommonOutputs)
                .SelectMany(o => new[] { o, Path.Combine(o, "browser") }).Select(o => Full(Path.Combine(folder, o))).Distinct(StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>What is added to the script reaches its last command only, so that one must know modes, and have none yet.</summary>
    private static bool TakesMode(string script) =>
        !script.Contains("--mode", StringComparison.Ordinal) && ModeTool().IsMatch(script.Contains("{@}", StringComparison.Ordinal) ? script : script.Split(["&&", ";", "||"], StringSplitOptions.None)[^1]);

    /// <summary>From the names .env.staging and .env.staging.local; the files are not opened.</summary>
    private static IEnumerable<string> ModesIn(string folder) => Directory.EnumerateFiles(folder, ".env.*")
        .Select(f => Path.GetFileName(f)).Where(n => n.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)).Select(n => n[".env.".Length..]) // the pattern finds .env too
        .Select(n => n.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? n[..^".local".Length] : n)
        .Where(n => IsPlainName(n) && n.ToUpperInvariant() is not ("LOCAL" or "EXAMPLE" or "SAMPLE" or "TEMPLATE" or "DEFAULTS" or "DIST" or "TEST"));

    private static bool IsBuild(string script) => BuildScript().Match(script) is { Success: true } match && !OtherScripts.Contains(match.Groups["name"].Value);

    private static Dictionary<string, string> ScriptsOf(string folder) => File.Exists(Path.Combine(folder, "package.json"))
        ? LauncherGuess.InJson(Path.Combine(folder, "package.json"), root => Part(root, "scripts") is { } scripts
            ? scripts.EnumerateObject().Where(s => s.Value.ValueKind == JsonValueKind.String).DistinctBy(s => s.Name).ToDictionary(s => s.Name, s => s.Value.GetString()!, StringComparer.Ordinal) : null) ?? []
        : [];

    private static int Rank(PublishWay way) => Rank(way.Environment, "production", "prod");

    private static int Rank(string name, params string[] first) => Array.FindIndex(first, f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at ? at : first.Length;

    private static string Names(IEnumerable<string> all) => all.ToList() is { Count: > MaxNamed } many ? string.Join(", ", many.Take(MaxNamed)) + " …" : string.Join(", ", all);

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool Same(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

    private static JsonElement? Part(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out JsonElement part) && part.ValueKind == JsonValueKind.Object ? part : null;

    private static string? Text(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static XElement? Xml(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XElement.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,99}\z")]
    private static partial Regex PlainName();

    [GeneratedRegex(@"^@?[A-Za-z0-9_][A-Za-z0-9_./\-]{0,199}\z")]
    private static partial Regex AppName();

    [GeneratedRegex(@"^build(?:[:\-.](?<name>[A-Za-z0-9_][A-Za-z0-9_.\-]{0,60}))?\z")]
    private static partial Regex BuildScript();

    [GeneratedRegex(@"\b(?:vite|vue-cli-service|astro)\b(?:\s+build\b)|\bvue-tsc\b.*\bvite\s+build\b|\{@\}")]
    private static partial Regex ModeTool();

    [GeneratedRegex("""\boutDir\s*:\s*(?<quote>["'`])(?<to>[^"'`$]+)\k<quote>""")]
    private static partial Regex ViteOutput();

    [GeneratedRegex("""--(?:outDir|out-dir|output-path|dest)[= ](?<to>"[^"]+"|'[^']+'|\S+)""")]
    private static partial Regex ScriptOutput();
}
