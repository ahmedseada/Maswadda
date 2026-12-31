using System.Text.Json;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <param name="Folder">The name of the project's folder.</param>
/// <param name="Folders">The name of each version's folder in it, by the version's id.</param>
/// <param name="Before">What was at this place before, when it was not ours; it comes back when the project is removed.</param>
/// <param name="Homes">The folder that a version's folder is in, by the version's id, when that is not the project's folder.</param>
/// <param name="Place">The one folder that IIS is to run the project from; null for what an earlier helper deployed. No other project gets it.</param>
/// <param name="Leftover">There is something of the project in <paramref name="Place"/> that is no version, for example half a copy, and that may be deleted.</param>
/// <param name="Keep">Files of the app are just going into the live version. Only a PC that went off leaves it there.</param>
/// <param name="Times">When the files of a version were complete, by its id. Helpers before did not note it.</param>
internal sealed record InstalledEntry(InstalledProject Project, string Folder, IReadOnlyDictionary<string, string> Folders, StoredApplication? Before = null, IReadOnlyDictionary<string, VersionTimes>? Times = null, IReadOnlyDictionary<string, string>? Homes = null, string? Place = null, bool Leftover = false, KeepNote? Keep = null)
{
    /// <summary>The one version to go back to. Helpers before had no word for it and kept two: then it is the newest that is not live.</summary>
    public string? Backup => Project.Backup is { } backup && backup != Project.LiveVersion && Project.Versions.Any(v => v.Id == backup)
        ? backup : Project.Versions.Where(v => v.Id != Project.LiveVersion).MaxBy(v => v.PublishedAt)?.Id;

    public bool IsTheirs(string version) => Project.IsTheirs(version);
}

/// <param name="Files">Whatever is newer was changed or added by somebody.</param>
/// <param name="Config">The same for its web.config, which the helper writes again when a variable changes.</param>
/// <param name="Has">It got what the app itself wrote into the version before. So where the two differ, this one is right.</param>
/// <param name="Ran">It has started once. What never started may have left a database half changed.</param>
internal sealed record VersionTimes(DateTime Files, DateTime Config, bool Has = false, bool Ran = false);

/// <param name="From">The folder of the version from before.</param>
/// <param name="Since">When its files were complete.</param>
/// <param name="Replaces">Newer files replace those of the live version.</param>
internal sealed record KeepNote(string From, VersionTimes Since, bool Replaces);

/// <param name="ByItself">Made only because a project needed it, so it goes with the last project.</param>
internal sealed record MadeSite(string Name, long Id, bool ByItself);

internal sealed record MadePool(string Name, bool ByItself);

/// <param name="Touched">When a card last started, stopped or changed a pool: older events about it say nothing any more.</param>
internal sealed record Made(IReadOnlyList<MadeSite> Sites, IReadOnlyList<MadePool> Pools, IReadOnlyDictionary<string, DateTimeOffset> Touched)
{
    public static Made Nothing { get; } = new([], [], new Dictionary<string, DateTimeOffset>());

    public bool Has(StoredSite site) => Sites.Any(s => Names.Same(s.Name, site.Name) && s.Id == site.Id);

    public bool HasPool(string name) => Pools.Any(p => Names.Same(p.Name, name));

    public DateTimeOffset TouchedAt(string pool) => Touched.FirstOrDefault(t => Names.Same(t.Key, pool)).Value;

    public Made Touch(string pool, DateTimeOffset now) => this with { Touched = new Dictionary<string, DateTimeOffset>(Touched.Where(t => !Names.Same(t.Key, pool))) { [pool] = now } };

    public Made With(MadeSite site) => this with { Sites = [.. Without(site.Name).Sites, site] };

    public Made With(MadePool pool) => this with { Pools = [.. WithoutPool(pool.Name).Pools, pool] };

    public Made Without(string site) => this with { Sites = [.. Sites.Where(s => !Names.Same(s.Name, site))] };

    public Made WithoutPool(string pool) => this with
    {
        Pools = [.. Pools.Where(p => !Names.Same(p.Name, pool))],
        Touched = new Dictionary<string, DateTimeOffset>(Touched.Where(t => !Names.Same(t.Key, pool)))
    };
}

/// <summary>What is installed on this computer, in a folder that only administrators can change. No secrets: every user can read it.</summary>
internal sealed class InstalledList(DeployPlaces places, IRights rights)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    private string MadeFile => Path.Combine(places.List, "iis.json");

    public IReadOnlyList<InstalledEntry> All()
    {
        lock (_gate)
        {
            if (!Directory.Exists(places.List))
            {
                return [];
            }

            return [.. Directory.EnumerateFiles(places.List, "project-*.json").Select(Read<InstalledEntry>).OfType<InstalledEntry>().Where(IsSound)];
        }
    }

    public InstalledEntry? Find(Guid project) => All().FirstOrDefault(e => e.Project.ProjectId == project);

    public Made Made()
    {
        lock (_gate)
        {
            return File.Exists(MadeFile) ? Read<Made>(MadeFile) ?? DeployHost.Made.Nothing : DeployHost.Made.Nothing;
        }
    }

    public void Save(InstalledEntry entry) => Write(FileOf(entry.Project.ProjectId), entry);

    public void Save(Made made) => Write(MadeFile, made);

    public void Forget(Guid project)
    {
        lock (_gate)
        {
            File.Delete(FileOf(project));
        }
    }

    /// <summary>Makes the folders safe before anything in them is believed.</summary>
    public void Secure()
    {
        // The folder above can be made by any user, who could then exchange everything in it.
        string above = Path.GetDirectoryName(places.List)!;
        bool trusted = rights.Secure(above, everyoneReads: true);
        bool wasThere = Directory.Exists(places.List);
        trusted &= rights.Secure(places.List, everyoneReads: true);
        if (wasThere && !trusted)
        {
            Directory.Move(places.List, $"{places.List}.not-ours-{Guid.NewGuid():N}");
            rights.Secure(places.List, everyoneReads: true);
        }
    }

    private static bool IsSound(InstalledEntry entry) =>
        IsName(entry.Folder) && entry.Folders.Values.All(IsName) && entry.Project.Versions.All(v => entry.Folders.ContainsKey(v.Id)) && entry.Project.Target is not null
        && (entry.Homes?.Values ?? []).Append(entry.Place).Append(entry.Keep?.From).OfType<string>().All(h => Path.IsPathFullyQualified(h) && !h.StartsWith(@"\\", StringComparison.Ordinal));

    private static bool IsName(string name) => name.Length > 0 && Path.GetFileName(name) == name && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static T? Read<T>(string file)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json);
        }
        catch (Exception ex) when (ex is JsonException or FileNotFoundException)
        {
            return null;
        }
    }

    private string FileOf(Guid project) => Path.Combine(places.List, $"project-{project:N}.json");

    private void Write<T>(string file, T content)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(places.List);
            string next = file + ".new";
            File.WriteAllBytes(next, JsonSerializer.SerializeToUtf8Bytes(content, Json));
            File.Move(next, file, overwrite: true);
        }
    }
}
