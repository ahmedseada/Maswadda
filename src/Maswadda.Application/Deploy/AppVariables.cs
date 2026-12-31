using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Launcher;

namespace Maswadda.Application.Deploy;

/// <param name="Where">Where the app reads it, for the user: "Shop.dll", "launchSettings.json".</param>
public sealed record NeededVariable(string Name, IReadOnlyList<string> Where)
{
    /// <summary>The app asks only for Windows' own variable of this name. A value that IIS gives the app does not reach it.</summary>
    public bool OnlyWindows { get; init; }
}

/// <summary>The environment variables that an app reads by name, from its published files. Those of an npm project are from its source.</summary>
/// <param name="Launch">The values of launchSettings.json, for a computer that develops it.</param>
/// <param name="Own">What the web.config that the project brings sets already.</param>
/// <param name="Environments">For which there is a settings file, such as appsettings.Staging.json.</param>
/// <param name="AtBuild">An npm project: its variables are in the result for good.</param>
/// <param name="Note">What the user should know about this app; null when there is nothing to say.</param>
public sealed record AppVariables(
    IReadOnlyList<NeededVariable> Needed, IReadOnlyDictionary<string, string> Launch, IReadOnlyDictionary<string, string> Own, IReadOnlyList<string> Environments, bool AtBuild, string? Note)
{
    /// <summary>Not all of its code could be looked into, so it can read more than <see cref="Needed"/>.</summary>
    public bool IsUnsure { get; init; }

    public const string NotPublished = "Not published yet, so it could not be scanned.";

    public const string PutTogether = "Names that an app puts together while it runs can't be found. Add them below.";

    public override string ToString() => $"{Needed.Count} variables";
}

/// <summary>
/// Finds the environment variables of an app. It runs and loads nothing: programs are read as files. Settings files are looked at only
/// for names of variables in them (%NAME%, ${NAME}); their own keys are no environment variables and are left out.
/// It reads the disk: not for the UI thread.
/// </summary>
public static partial class AppVariableScan
{
    private const int MaxFiles = 20_000;
    private const int MaxDepth = 12;
    private const long MaxText = 1024 * 1024;
    private const long MaxProgram = 64L * 1024 * 1024;
    private const long MaxAll = 256L * 1024 * 1024;
    private const int MaxNames = 500;

    private static readonly HashSet<string> CodeOfNode = new(StringComparer.OrdinalIgnoreCase) { ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".mts", ".cts", ".vue", ".svelte", ".astro" };
    private static readonly HashSet<string> SettingFiles = new(StringComparer.OrdinalIgnoreCase) { ".json", ".config", ".xml", ".ini", ".yml", ".yaml", ".toml", ".properties" };

    /// <summary>What the build tools set themselves.</summary>
    private static readonly HashSet<string> OfBuild = new(StringComparer.OrdinalIgnoreCase) { "NODE_ENV", "MODE", "DEV", "PROD", "SSR", "BASE_URL", "CI", "npm_package_version", "npm_package_name" };

    /// <param name="source">The project's folder or file; empty when it is not on this computer. Of a .NET project only its launchSettings.json is read, for values.</param>
    /// <param name="published">The folder or zip file of the published files; null when there are none yet.</param>
    public static AppVariables Read(DeployKind kind, string source, string? published, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var found = new Found(ct);
        PublishPlan? plan = PlanOf(source, ct);
        if (kind == DeployKind.Static)
        {
            return OfPages(found, plan);
        }

        string? note = AppVariables.NotPublished;
        bool isUnsure = true;
        using PublishedFiles? files = PublishedFiles.Open(published);
        if (files is not null)
        {
            note = Published(found, files);
            isUnsure = note is not null || found.HasLeftOut;
        }

        if (plan is { Tool: PublishTool.DotNet } && Path.Combine(plan.Folder, "Properties", "launchSettings.json") is var file && File.Exists(file) && found.Text(file) is { } launch)
        {
            Launch(found, launch);
        }

        found.Add(VariableRules.Environment, "ASP.NET Core");
        return new AppVariables(found.All(), found.Launch, found.Own, [.. EnvironmentsIn((files?.Top ?? []).Concat(plan is null ? [] : Directory.EnumerateFiles(plan.Folder, "appsettings.*.json"))).Append("Production").Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)], AtBuild: false, note) { IsUnsure = isUnsure };
    }

    private static string? Published(Found found, PublishedFiles files)
    {
        string? note = null;
        string[] apps = [.. files.Top.Where(f => f.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)).Select(f => f[..^".runtimeconfig.json".Length])];
        HashSet<string> programs = new(apps.Select(a => a + ".dll"), StringComparer.OrdinalIgnoreCase);
        foreach (string app in apps)
        {
            programs.UnionWith(ProjectsIn(files, app + ".deps.json"));
        }

        string[] there = [.. programs.Select(p => Path.GetFileName(p)).Where(p => files.LengthOf(p) is not null)];
        if (there.Length == 0)
        {
            note = "Its program is one file, so its code can't be looked into. Add the names below that it reads.";
        }

        string[] small = [.. there.Where(p => found.MayRead(files.LengthOf(p)!.Value, MaxProgram))];
        found.HasLeftOut = small.Length < there.Length;
        foreach (string file in files.Top.Where(IsSetting))
        {
            Setting(found, files, file);
        }

        foreach (ReadName read in ProgramVariables.Read([.. small.Select(p => (p, (Func<Stream>)(() => files.OpenFile(p))))], found.Ct).Where(r => !r.IsKey || !found.Settings.Contains(r.Name)))
        {
            found.Add(read.Name, read.Program, read.OnlyWindows);
        }

        return note;
    }

    /// <summary>The app's own libraries: those that the list beside the program calls projects.</summary>
    private static List<string> ProjectsIn(PublishedFiles files, string file)
    {
        List<string> own = [];
        if (files.LengthOf(file) is null or > 16 * MaxText)
        {
            return own;
        }

        try
        {
            using Stream stream = files.OpenFile(file);
            using JsonDocument document = JsonDocument.Parse(stream);
            HashSet<string> projects = [.. document.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.TryGetProperty("type", out JsonElement type) && type.ValueEquals("project")).Select(l => l.Name)];
            foreach (JsonProperty library in document.RootElement.GetProperty("targets").EnumerateObject().SelectMany(t => t.Value.EnumerateObject()).Where(l => projects.Contains(l.Name)))
            {
                own.AddRange(library.Value.TryGetProperty("runtime", out JsonElement programs) ? programs.EnumerateObject().Select(f => f.Name) : []);
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Then only the app itself is looked into.
        }

        return own;
    }

    /// <summary>The profile that <c>dotnet run</c> takes comes first; another one adds only what it does not have.</summary>
    private static void Launch(Found found, string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (JsonProperty profile in document.RootElement.GetProperty("profiles").EnumerateObject().OrderBy(p => p.Value.TryGetProperty("commandName", out JsonElement command) && command.ValueEquals("Project") ? 0 : 1))
            {
                foreach (JsonProperty variable in profile.Value.TryGetProperty("environmentVariables", out JsonElement all) ? all.EnumerateObject() : default)
                {
                    if (variable.Value.ValueKind == JsonValueKind.String && found.Add(variable.Name, "launchSettings.json"))
                    {
                        found.Launch.TryAdd(variable.Name, variable.Value.GetString()!);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Only a broken file of a tool.
        }
    }

    private static bool IsSetting(string file)
    {
        string name = Path.GetFileName(file);
        return SettingFiles.Contains(Path.GetExtension(name)) && !name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
            && !name.EndsWith(".endpoints.json", StringComparison.OrdinalIgnoreCase) && !VariableRules.Same(name, "launchSettings.json") && !name.StartsWith("package", StringComparison.OrdinalIgnoreCase);
    }

    private static void Setting(Found found, PublishedFiles files, string name)
    {
        if (found.Text(files.LengthOf(name)!.Value, () => files.ReadText(name)) is not { } text)
        {
            return;
        }

        if (VariableRules.Same(name, "web.config"))
        {
            WebConfig(found, text);
        }
        else if (name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase))
        {
            Settings(found, text);
        }

        // Two digits of an address such as %C3%A9 are no name, and log formats have small ones in ${}.
        found.Add(Percent().Matches(text).Select(m => m.Groups["name"].Value).Where(n => !(n.Length == 2 && n.All(char.IsAsciiHexDigit))), name);
        found.Add(Braces().Matches(text).Select(m => m.Groups["name"].Value), name);
    }

    /// <summary>The app's own settings are no environment variables, however they are written.</summary>
    private static void Settings(Found found, string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            found.Settings.UnionWith(document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.EnumerateObject().Select(p => p.Name) : []);
        }
        catch (JsonException)
        {
            // The app says what is wrong with it.
        }
    }

    private static void WebConfig(Found found, string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            foreach (XElement variable in XDocument.Load(reader).Descendants("aspNetCore").Elements("environmentVariables").Elements("environmentVariable"))
            {
                if (variable.Attribute("name")?.Value is { Length: > 0 } name && found.Add(name, "web.config"))
                {
                    found.Own[name] = variable.Attribute("value")?.Value ?? string.Empty;
                }
            }
        }
        catch (XmlException)
        {
            // The deploy says what is wrong with it.
        }
    }

    private static AppVariables OfPages(Found found, PublishPlan? plan)
    {
        if (plan is null or { Tool: PublishTool.None or PublishTool.DotNet })
        {
            return new AppVariables([], found.Launch, found.Own, [], AtBuild: true, "Its variables were fixed when it was built, so only a new publish changes them.");
        }

        bool hasEnvironmentFiles = false;
        foreach (string file in Files(found, plan.Folder))
        {
            string name = Path.GetFileName(file);
            if (VariableRules.Same(name, ".env") || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
            {
                if (VariableRules.Same(Path.GetDirectoryName(file), plan.Folder) && found.Text(file) is { } text)
                {
                    found.Add(VariableRules.Parse(text).Select(v => v.Key), name);
                }
            }
            else if (CodeOfNode.Contains(Path.GetExtension(name)) && found.Text(file) is { } code)
            {
                found.Add(AskedInScript().Matches(code).Select(m => m.Groups["name"].Value).Where(n => !OfBuild.Contains(n)), name);
                hasEnvironmentFiles |= name.StartsWith("environment.", StringComparison.OrdinalIgnoreCase);
            }
        }

        return new AppVariables(found.All(), found.Launch, found.Own, [], AtBuild: true,
            plan.Tool == PublishTool.Angular && hasEnvironmentFiles ? "Angular's own values are in its environment files, and Environment in the menu chooses one. Variables are fixed when it is built."
                : "Its variables are fixed when it is built, and everybody who opens the page can read them. They are used at the next publish.");
    }

    private static PublishPlan? PlanOf(string source, CancellationToken ct)
    {
        try
        {
            return source.Length == 0 ? null : PublishPlan.For(source, ct);
        }
        catch (DeployException)
        {
            return null; // it is not here any more; the published files say what they can
        }
    }

    private static IEnumerable<string> EnvironmentsIn(IEnumerable<string> files) => files.Select(f => Path.GetFileName(f))
        .Where(f => f.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && f.Length > "appsettings..json".Length).Select(f => f["appsettings.".Length..^".json".Length]).Where(PublishPlan.IsPlainName);

    private static IEnumerable<string> Files(Found found, string folder)
    {
        var files = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = MaxDepth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint })
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry e) => !e.FileName.StartsWith(".") && !LauncherGuess.SkippedFolders.Contains(e.FileName.ToString())
        };
        foreach (string file in files.Take(MaxFiles))
        {
            found.Ct.ThrowIfCancellationRequested();
            yield return file;
        }
    }

    /// <summary>What was found, each name once, within the limits.</summary>
    private sealed class Found(CancellationToken ct)
    {
        private readonly Dictionary<string, List<string>> _names = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _onlyWindows = new(StringComparer.OrdinalIgnoreCase);
        private long _read;

        public CancellationToken Ct => ct;

        /// <summary>A program was too big to be read.</summary>
        public bool HasLeftOut { get; set; }

        /// <summary>The keys at the top of the app's settings files.</summary>
        public HashSet<string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Launch { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Own { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="onlyWindows">See <see cref="NeededVariable.OnlyWindows"/>; null when the place says nothing about it.</param>
        public bool Add(string name, string where, bool? onlyWindows = null)
        {
            if (!VariableRules.IsOffered(name) || (_names.Count >= MaxNames && !_names.ContainsKey(name)))
            {
                return false;
            }

            if (!_names.TryGetValue(name, out List<string>? places))
            {
                _names[name] = places = [];
            }

            if (onlyWindows is { } only)
            {
                _onlyWindows[name] = _onlyWindows.GetValueOrDefault(name, true) && only;
            }

            if (places.Count < 5 && !places.Contains(where, StringComparer.OrdinalIgnoreCase))
            {
                places.Add(where);
            }

            return true;
        }

        public void Add(IEnumerable<string> names, string where)
        {
            foreach (string name in names)
            {
                Add(name, where);
            }
        }

        public IReadOnlyList<NeededVariable> All() => [.. _names.Select(n => new NeededVariable(n.Key, n.Value) { OnlyWindows = _onlyWindows.GetValueOrDefault(n.Key) }).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)];

        public bool MayRead(long length, long most)
        {
            ct.ThrowIfCancellationRequested();
            if (length > most || _read + length > MaxAll)
            {
                return false;
            }

            _read += length;
            return true;
        }

        public string? Text(string file) => Text(new FileInfo(file).Length, () => File.ReadAllText(file));

        public string? Text(long length, Func<string> read)
        {
            try
            {
                return MayRead(length, MaxText) ? read() : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    [GeneratedRegex(@"%(?<name>[A-Za-z_][A-Za-z0-9_()]{1,100})%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"\$\{(?:environment:|env:)(?<name>[A-Za-z_][A-Za-z0-9_]{0,100})[:}]|\$\{(?<name>[A-Z][A-Z0-9_]{1,100})(?::?-[^}]*)?\}")]
    private static partial Regex Braces();

    [GeneratedRegex("""\b(?:import\.meta|process|_NGX_ENV_)\.env(?:\.|\?\.|\[\s*['"`])(?<name>[A-Za-z_]\w{0,100})|\b_NGX_ENV_\.(?<name>[A-Z]\w{0,100})|\b(?<name>NG_APP_\w{1,100})""")]
    private static partial Regex AskedInScript();
}
