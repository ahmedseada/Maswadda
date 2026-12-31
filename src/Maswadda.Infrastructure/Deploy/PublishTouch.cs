using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <param name="Folders">The library's own folder, and where else it writes its output.</param>
/// <param name="IsWritten">The publish of an app writes into it again, as it does for the web files of a Razor library.</param>
internal sealed record TouchedLibrary(string Name, string File, IReadOnlyList<string> Folders, bool IsWritten);

/// <summary>
/// Which folders a publish reads and writes, so that only those wait for each other that would meet there. It reads project files and runs
/// nothing. What it can't be sure of counts as the whole repository, which then publishes one after another.
/// </summary>
/// <param name="Own">Where nobody else may work meanwhile.</param>
/// <param name="Libraries">The projects that it builds along, also through others.</param>
/// <param name="Reads">Folders that it takes files from.</param>
/// <param name="Workspace">The npm workspace, whose caches and packages belong to all its projects.</param>
/// <param name="Together">Projects with the same text can have their shared libraries built once for all; null for one that can't.</param>
internal sealed partial record PublishTouch(string Name, IReadOnlyList<string> Own, IReadOnlyList<TouchedLibrary> Libraries, IReadOnlyList<string> Reads, string? Workspace = null, string? Together = null)
{
    /// <summary>The project file, for the errors that name it.</summary>
    public string Project { get; init; } = string.Empty;

    public string Configuration { get; init; } = string.Empty;

    private IEnumerable<string> All => Own.Concat(Libraries.SelectMany(l => l.Folders));

    /// <summary>They must not be published at the same time.</summary>
    public bool Meets(PublishTouch other) =>
        (Workspace is not null && IsSame(Workspace, other.Workspace)) || Overlap(All, other.All) || Overlap(Reads, other.All) || Overlap(All, other.Reads);

    /// <summary>After their shared libraries were built once, they can be published at the same time.</summary>
    public bool Joins(PublishTouch other) =>
        Together is not null && Together == other.Together
        && !Overlap(Own, other.All) && !Overlap(other.Own, All) && !Overlap(Reads, other.Own) && !Overlap(other.Reads, Own);

    public IEnumerable<TouchedLibrary> Shared(PublishTouch other) => Libraries.Where(l => other.Libraries.Any(o => IsSame(l.File, o.File)));

    /// <summary>The project, or one that it needs.</summary>
    public bool Uses(string project) => IsSame(project, Project) || Libraries.Any(l => IsSame(l.File, project));

    public static PublishTouch Of(PublishPlan plan, PublishWay way, CancellationToken ct) => plan.Tool switch
    {
        PublishTool.DotNet => new DotNetTouch(plan, way, ct).Read(),
        PublishTool.None => new PublishTouch(plan.Name, [], [], [plan.Folder]),
        _ => OfNode(plan, way)
    };

    private static PublishTouch OfNode(PublishPlan plan, PublishWay way)
    {
        List<string> own = [plan.Folder, .. (way.Outputs ?? []).Where(o => !IsIn(o, plan.Folder))];

        // A script that goes out of its folder can write anywhere, for example into the wwwroot of an API.
        if ((plan.Tool == PublishTool.Script && BuildScriptOutside().IsMatch(TextOf(Path.Combine(plan.Folder, "package.json")) ?? string.Empty))
            || Directory.EnumerateFiles(plan.Folder, "*.config.*").Any(f => OutputOutside().IsMatch(TextOf(f) ?? string.Empty)))
        {
            own.Add(RepositoryOf(plan.Folder));
        }

        return new PublishTouch(plan.Name, own, [], [], WorkspaceOf(plan.Folder));
    }

    /// <summary>The outermost folder that says it holds a workspace, or else the one whose packages the project uses.</summary>
    private static string WorkspaceOf(string folder)
    {
        string[] above = [.. Up(folder)];
        return above.LastOrDefault(f => new[] { "pnpm-workspace.yaml", "nx.json", "turbo.json", "lerna.json" }.Any(n => File.Exists(Path.Combine(f, n))) || Workspaces().IsMatch(TextOf(Path.Combine(f, "package.json")) ?? string.Empty))
            ?? above.FirstOrDefault(f => Directory.Exists(Path.Combine(f, "node_modules"))) ?? folder;
    }

    /// <summary>The folder with .git, or else the outermost one that has something of the solution.</summary>
    internal static string RepositoryOf(string folder)
    {
        string[] above = [.. Up(folder)];
        return Path.Exists(Path.Combine(above[^1], ".git")) ? above[^1]
            : above.LastOrDefault(f => File.Exists(Path.Combine(f, "Directory.Build.props")) || File.Exists(Path.Combine(f, "Directory.Build.targets")) || Directory.EnumerateFiles(f, "*.sln*").Any())
                ?? (above.Length > 2 ? above[1] : folder);
    }

    /// <summary>The folder and those above it, up to the one of the repository.</summary>
    internal static IEnumerable<string> Up(string folder)
    {
        for (string? at = folder; at is not null; at = Path.GetDirectoryName(at))
        {
            yield return at;
            if (Path.Exists(Path.Combine(at, ".git")))
            {
                yield break;
            }
        }
    }

    /// <summary>Null when it is not there, can't be read or is far too long for a settings file.</summary>
    internal static string? TextOf(string file)
    {
        try
        {
            return new FileInfo(file) is { Exists: true, Length: < 2_000_000 } ? File.ReadAllText(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool IsSame(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static bool IsIn(string inner, string outer) => IsSame(inner, outer) || inner.StartsWith(outer.EndsWith('\\') ? outer : outer + "\\", StringComparison.OrdinalIgnoreCase);

    internal static bool Overlap(IEnumerable<string> some, IEnumerable<string> others)
    {
        string[] all = [.. others];
        return some.Any(a => all.Any(b => IsIn(a, b) || IsIn(b, a)));
    }

    [GeneratedRegex(""""(?:pre|post)?build[^"]*"\s*:\s*"(?:[^"\\]|\\.)*\.\.[\\/]"""")]
    private static partial Regex BuildScriptOutside();

    [GeneratedRegex(@"^.*(?:outDir|outputPath|distDir).*\.\.", RegexOptions.Multiline)]
    private static partial Regex OutputOutside();

    [GeneratedRegex("\"workspaces\"\\s*:")]
    private static partial Regex Workspaces();
}
