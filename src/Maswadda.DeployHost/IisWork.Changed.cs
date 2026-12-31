using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>The published files that somebody changed in a deployed version. A deploy of the same version has them as they were published, so the card says it first.</summary>
internal sealed partial class IisWork
{
    private const int MostNamed = 3;

    /// <summary>One look at the folder of the live version. What came after the deploy goes along, and files that are not there any more are nothing that can get lost.</summary>
    public ChangedFiles Changed(Guid projectId, CancellationToken ct)
    {
        InstalledEntry entry = Find(projectId);
        try
        {
            return OwnOf(entry, Live(entry, iis.Read()), ct) is { } own ? new ChangedFiles(true, own.Changed.Count, [.. own.Changed.Take(MostNamed)]) : ChangedFiles.NotKnown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ChangedFiles.NotKnown;
        }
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
