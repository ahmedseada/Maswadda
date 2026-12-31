using System.IO.Enumeration;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>Compares the times of a project's files with the time of its publish.</summary>
public sealed class SourceChangeFinder : ISourceChanges
{
    /// <summary>Files and folders in all; a project with more is counted as far as this.</summary>
    internal const int MaxEntries = 60_000;

    private const int MaxDepth = 24;
    private const int MaxProjects = 60;
    private const int MaxNamed = 6;
    private const int MaxProjectFile = 2_000_000;

    /// <summary>What a program or an editor writes beside the source.</summary>
    private static readonly HashSet<string> NoSource = new(StringComparer.OrdinalIgnoreCase) { ".user", ".suo", ".log", ".tmp", ".bak", ".db", ".db-shm", ".db-wal", ".sqlite", ".mdf", ".ldf" };

    /// <summary>What builds and package managers make. "wwwroot" is source here.</summary>
    private static readonly HashSet<string> Made = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "dist", "TestResults", "coverage" };

    /// <summary>Files above a .NET project that its build reads.</summary>
    private static readonly string[] Shared = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", "nuget.config"];

    public Task<SourceChanges?> FindAsync(string source, DateTimeOffset since, CancellationToken ct = default) => Task.Run(() => Find(source, since.UtcDateTime, ct), ct);

    private static SourceChanges? Find(string source, DateTime since, CancellationToken ct)
    {
        try
        {
            PublishPlan plan = PublishPlan.For(source, ct);
            if (plan.Tool == PublishTool.None)
            {
                return null; // it is published already
            }

            HashSet<string> outputs = new(plan.Ways.SelectMany(w => w.Outputs ?? []), StringComparer.OrdinalIgnoreCase);
            string[] projects = plan.Tool == PublishTool.DotNet ? [.. ProjectsOf(plan.Project, ct)] : [];
            string[] folders = Outermost(projects.Length == 0 ? [plan.Folder] : projects.Select(p => Path.GetDirectoryName(p)!));
            Dictionary<string, DateTime> changed = new(StringComparer.OrdinalIgnoreCase);
            int seen = 0;
            foreach ((string path, DateTime at) in folders.SelectMany(f => FilesIn(f, outputs)).Concat(projects.Length == 0 ? [] : SharedOf(projects[0])))
            {
                ct.ThrowIfCancellationRequested();
                if (++seen > MaxEntries)
                {
                    return changed.Count == 0 ? null : Of(changed, isMore: true);
                }

                if (at > since && !NoSource.Contains(Path.GetExtension(path)))
                {
                    changed[path] = at;
                }
            }

            return changed.Count == 0 ? SourceChanges.None : Of(changed, isMore: false);
        }
        catch (Exception ex) when (ex is DeployException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SourceChanges Of(Dictionary<string, DateTime> changed, bool isMore) =>
        new(changed.Count, [.. changed.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Take(MaxNamed).Select(c => Path.GetFileName(c.Key))], isMore);

    private static FileSystemEnumerable<(string Path, DateTime At)> FilesIn(string folder, HashSet<string> outputs) => new(folder,
        (ref FileSystemEntry e) => (e.IsDirectory ? string.Empty : e.ToFullPath(), e.IsDirectory ? DateTime.MinValue : e.LastWriteTimeUtc.UtcDateTime),
        new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = MaxDepth, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint })
    {
        ShouldRecursePredicate = (ref FileSystemEntry e) => !e.FileName.StartsWith(".") && !Made.Contains(e.FileName.ToString()) && !outputs.Contains(e.ToFullPath())
    };

    /// <summary>The project and all that it refers to.</summary>
    private static List<string> ProjectsOf(string project, CancellationToken ct)
    {
        List<string> all = [project];
        for (int i = 0; i < all.Count && all.Count < MaxProjects; i++)
        {
            ct.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(all[i])!;
            all.AddRange(ReferencesOf(all[i]).Select(r => Path.GetFullPath(Path.Combine(folder, r))).Where(r => File.Exists(r) && !all.Contains(r, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        return all;
    }

    private static IEnumerable<string> ReferencesOf(string project)
    {
        if (new FileInfo(project).Length > MaxProjectFile)
        {
            return [];
        }

        try
        {
            using XmlReader reader = XmlReader.Create(project, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return [.. XDocument.Load(reader).Descendants().Where(e => e.Name.LocalName == "ProjectReference").Select(e => e.Attribute("Include")?.Value)
                .Where(i => i is { Length: > 0 } && !i.Contains('$', StringComparison.Ordinal) && !i.Contains('*', StringComparison.Ordinal)).Select(i => i!.Replace('/', '\\'))];
        }
        catch (XmlException)
        {
            return [];
        }
    }

    /// <summary>Up to the folder of the repository, or to the root.</summary>
    private static IEnumerable<(string Path, DateTime At)> SharedOf(string project)
    {
        string? at = Path.GetDirectoryName(project)!;
        do
        {
            foreach (string file in Shared.Select(s => Path.Combine(at, s)).Where(File.Exists))
            {
                yield return (file, File.GetLastWriteTimeUtc(file));
            }

            at = Path.Exists(Path.Combine(at, ".git")) ? null : Path.GetDirectoryName(at);
        }
        while (at is not null);
    }

    /// <summary>Without folders that are in another one.</summary>
    private static string[] Outermost(IEnumerable<string> folders)
    {
        string[] all = [.. folders.Distinct(StringComparer.OrdinalIgnoreCase)];
        return [.. all.Where(f => !all.Any(o => f.Length > o.Length && f.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))];
    }
}
