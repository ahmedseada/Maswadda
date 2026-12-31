using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>
/// Where the versions of a project go: under Default Web Site into its own folder, <c>C:\inetpub\wwwroot\Shop</c>, and with another
/// website into <c>C:\inetpub\Shop</c>, because files in wwwroot are also below Default Web Site. The output of the apps, copies of
/// what was there before Maswadda, and what was deployed before this rule are in the project's folder in <see cref="DeployPlaces.Installed"/>.
/// </summary>
internal sealed partial class IisWork
{
    /// <summary>The folder for the next version. One that is there already and is not the project's own is never used.</summary>
    private string HomeFor(string name, Guid id, DeployTarget target, StoredSite? site, InstalledEntry? before, bool isUpdate)
    {
        if (isUpdate && before!.Homes?.GetValueOrDefault(before.Project.LiveVersion) is { } same)
        {
            return same;
        }

        string above = target.Path != "/" && site is not null && Names.Same(site.Name, IisPlaces.DefaultSite) && site.At("/") is { } root && IsPlainFolder(root.Folder)
            ? Path.TrimEndingDirectorySeparator(root.Folder) : Path.GetDirectoryName(places.Installed)!;
        return Names.PlainFolder(name) is { } plain && !Path.Exists(Path.Combine(above, plain)) ? Path.Combine(above, plain) : NewFolder(above, Names.ProjectFolder(name, id));
    }

    /// <summary>A folder of this computer that is no link and has nothing to do with what Deploy cards installed.</summary>
    private bool IsPlainFolder(string folder) =>
        Path.IsPathFullyQualified(folder) && !folder.StartsWith(@"\\", StringComparison.Ordinal) && Path.GetDirectoryName(folder) is not null
        && new DirectoryInfo(folder) is { Exists: true, LinkTarget: null } && !Names.IsIn(folder, places.Installed) && !Names.IsIn(places.Installed, folder)
        && !_list.All().SelectMany(HomesOf).Any(h => Names.IsIn(folder, h));

    private static IEnumerable<string> HomesOf(InstalledEntry entry) => entry.Homes?.Values.Distinct(StringComparer.OrdinalIgnoreCase) ?? [];

    private IEnumerable<string> FoldersOf(InstalledEntry? entry) => entry?.Folders.Keys.Select(v => FolderOf(entry, v)) ?? [];

    private bool Holds(InstalledEntry entry, string folder) => HomesOf(entry).Append(ProjectOf(entry)).Any(h => Names.IsIn(folder, h));

    private static void DeleteIfEmpty(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Something is in it, so it stays.
        }
    }
}
