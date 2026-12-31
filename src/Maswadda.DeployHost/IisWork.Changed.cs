using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>What somebody changed or added in a deployed version. A deploy of the same version makes a clean folder, so the card says it first.</summary>
internal sealed partial class IisWork
{
    private const int MostNamed = 3;

    /// <summary>One look at the folder of the live version. Files that are not there any more are nothing that can get lost.</summary>
    public ChangedFiles Changed(Guid projectId, CancellationToken ct)
    {
        InstalledEntry entry = Find(projectId);
        if (Live(entry, iis.Read()) is not { } live || entry.IsTheirs(live) || entry.Times?.GetValueOrDefault(live) is not { } times)
        {
            return ChangedFiles.NotKnown;
        }

        string folder = FolderOf(entry, live), config = Path.Combine(folder, WebConfig.FileName);
        List<string> some = [];
        int count = 0;
        try
        {
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
            {
                ct.ThrowIfCancellationRequested();

                if (LastOf(file) > (Names.Same(file.FullName, config) ? times.Config : times.Files))
                {
                    count++;
                    if (some.Count < MostNamed)
                    {
                        some.Add(Path.GetRelativePath(folder, file.FullName));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ChangedFiles.NotKnown;
        }

        return new ChangedFiles(true, count, some);
    }

    /// <summary>A file that was copied there later can have an older date of writing.</summary>
    private static DateTime LastOf(FileInfo file) => file.CreationTimeUtc > file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;

    /// <summary>The versions whose web.config nobody else changed. Asked before the helper writes one, so that a change by hand stays known.</summary>
    private string[] WithOwnConfig(InstalledEntry entry) =>
        [.. entry.Times?.Where(t => entry.Folders.ContainsKey(t.Key) && LastOf(ConfigOf(entry, t.Key)) <= t.Value.Config).Select(t => t.Key) ?? []];

    private FileInfo ConfigOf(InstalledEntry entry, string version) => new(Path.Combine(FolderOf(entry, version), WebConfig.FileName));

    /// <summary>The helper itself changed the web.config of these versions.</summary>
    private InstalledEntry WithConfigTimes(InstalledEntry entry, IEnumerable<string> versions)
    {
        if (entry.Times is not { } times)
        {
            return entry;
        }

        Dictionary<string, VersionTimes> all = times.ToDictionary();
        foreach (string version in versions.Where(all.ContainsKey))
        {
            all[version] = all[version] with { Config = LastOf(ConfigOf(entry, version)) };
        }

        return entry with { Times = all };
    }
}
