using Maswadda.Application.Deploy;
using Maswadda.Application.Validation;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// Finds the results of builds in a project's own folder: "publish" folders below bin for .NET, and the output folders that the
/// project's settings name for npm. A folder that could be source is never one of them, and nothing is reached through a link.
/// </summary>
/// <param name="git">Says which files belong to the repository. Without it a project in a repository keeps its folders.</param>
public sealed class SourceOutputs(IRecycleBin bin, ISandboxedCommandRunner? git = null) : ISourceOutputs
{
    /// <summary>As deep as bin\x64\Release\net10.0\win-x64\publish.</summary>
    private const int MaxDepth = 5;

    private static readonly HashSet<string> SourceFiles = new(StringComparer.OrdinalIgnoreCase) { "package.json", "angular.json", "tsconfig.json", "node_modules", ".git" };
    private static readonly HashSet<string> SourceEndings = new(StringComparer.OrdinalIgnoreCase) { ".tsx", ".jsx", ".vue", ".svelte", ".scss", ".sass", ".less", ".csproj", ".vbproj", ".fsproj", ".sln", ".slnx" };

    public Task<IReadOnlyList<ClearableFolder>> FindAsync(string source, CancellationToken ct = default) => Task.Run(() => LookAsync(source, ct), ct);

    public Task<bool> RecycleAsync(string source, string folder, CancellationToken ct = default) => Task.Run(async () =>
    {
        // Only what a new look finds: the path alone would allow any folder.
        if ((await LookAsync(source, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Path.Equals(folder, StringComparison.OrdinalIgnoreCase)) is not { } found)
        {
            return false;
        }

        if (found.WhyStays is { } why)
        {
            throw new DeployException(why);
        }

        ct.ThrowIfCancellationRequested();
        bin.Put(found.Path);
        return true;
    }, ct);

    private async Task<IReadOnlyList<ClearableFolder>> LookAsync(string source, CancellationToken ct)
    {
        PublishPlan plan = PublishPlan.For(source, ct);
        try
        {
            string own = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
            List<ClearableFolder> found = [];
            foreach (string folder in plan.Tool switch
            {
                PublishTool.DotNet => PublishFoldersIn(Path.Combine(plan.Folder, "bin"), 0, ct),
                PublishTool.None => [], // it was added published: these files are all there is
                _ => ResultsOf(plan, own)
            })
            {
                if (await LookAtAsync(plan, folder, ct).ConfigureAwait(false) is { } one)
                {
                    found.Add(one);
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"The project's folder could not be read: {ex.Message}", ex);
        }
    }

    /// <summary>Through no link, and not into a folder that was found.</summary>
    private static List<string> PublishFoldersIn(string at, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        List<string> found = [];
        if (depth > MaxDepth || !Directory.Exists(at) || PublishPlaces.IsLink(at))
        {
            return found;
        }

        foreach (string below in Directory.EnumerateDirectories(at))
        {
            if (Path.GetFileName(below).Equals("publish", StringComparison.OrdinalIgnoreCase))
            {
                found.Add(below);
            }
            else
            {
                found.AddRange(PublishFoldersIn(below, depth + 1, ct));
            }
        }

        return found;
    }

    /// <summary>A folder with a package.json is a source, not a result: the same rule as for the result of a publish.</summary>
    private static List<string> ResultsOf(PublishPlan plan, string own)
    {
        List<string> found = [];
        foreach (string folder in plan.Ways.SelectMany(w => w.Outputs ?? []).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Length))
        {
            string[] parts = Path.GetRelativePath(plan.Folder, folder).Split('\\');
            if (IsInside(folder, plan.Folder) && !IsSame(own, folder) && !IsInside(own, folder) && !found.Any(f => IsInside(folder, f))
                && !parts[0].Equals("src", StringComparison.OrdinalIgnoreCase) && !parts[0].Equals("public", StringComparison.OrdinalIgnoreCase)
                && !parts.Contains("node_modules", StringComparer.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(folder, "index.html")) && !File.Exists(Path.Combine(folder, "package.json")))
            {
                found.Add(folder);
            }
        }

        return found;
    }

    /// <summary>Null for an empty folder.</summary>
    private async Task<ClearableFolder?> LookAtAsync(PublishPlan plan, string folder, CancellationToken ct)
    {
        for (string at = folder; !IsSame(at, plan.Folder); at = Path.GetDirectoryName(at)!)
        {
            if (PublishPlaces.IsLink(at))
            {
                return new ClearableFolder(folder, 0, 0, $"{at} is a link to another place.");
            }
        }

        int files = 0;
        long bytes = 0;
        string? why = null;
        Add(new DirectoryInfo(folder));
        if (files == 0 && why is null)
        {
            return null;
        }

        return new ClearableFolder(folder, files, bytes, why ?? await WhySourceAsync(folder, ct).ConfigureAwait(false));

        void Add(DirectoryInfo at)
        {
            foreach (FileSystemInfo entry in at.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    why ??= $"“{Path.GetRelativePath(folder, entry.FullName)}” in {folder} is a link to another place.";
                    continue;
                }

                // A .NET publish takes the .json files of the project along, so only a website is judged by them.
                if (plan.Tool != PublishTool.DotNet && (SourceFiles.Contains(entry.Name) || SourceEndings.Contains(entry.Extension) || (entry.Extension.Equals(".ts", StringComparison.OrdinalIgnoreCase) && !entry.Name.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))))
                {
                    why ??= $"“{Path.GetRelativePath(folder, entry.FullName)}” in {folder} looks like source.";
                }

                if (entry is DirectoryInfo inner)
                {
                    Add(inner);
                }
                else
                {
                    (files, bytes) = (files + 1, bytes + ((FileInfo)entry).Length);
                }
            }
        }
    }

    /// <summary>What git keeps was put there by a person, whatever the folder is called.</summary>
    private async Task<string?> WhySourceAsync(string folder, CancellationToken ct)
    {
        bool isInRepository = false;
        for (string? at = folder; at is not null && !isInRepository; at = Path.GetDirectoryName(at))
        {
            isInRepository = Path.Exists(Path.Combine(at, ".git"));
        }

        if (!isInRepository)
        {
            return null;
        }

        SandboxRunResult? kept = git is null ? null : await git.RunAsync(new SandboxCommand("git", ["--no-pager", "-c", "core.fsmonitor=false", "-c", "core.longpaths=true", "ls-files", "--cached", "-z"], folder)
        {
            Timeout = TimeSpan.FromSeconds(30),
            ExtraEnvironment = new Dictionary<string, string> { ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_NO_LAZY_FETCH"] = "1", ["LC_ALL"] = "C" }
        }, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return kept is not { Succeeded: true, OutputIsPartial: false } ? $"Git did not say whether {folder} is source."
            : kept.Output.Trim('\0', '\r', '\n', ' ').Length > 0 ? $"Git keeps files of {folder}, so it is part of the source."
            : null;
    }

    private static bool IsSame(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string inner, string outer) => Path.GetFullPath(inner).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outer)) + "\\", StringComparison.OrdinalIgnoreCase);
}
