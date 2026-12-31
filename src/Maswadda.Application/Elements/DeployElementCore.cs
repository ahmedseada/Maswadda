using System.Text.Json.Serialization;
using Maswadda.Application.Deploy;

namespace Maswadda.Application.Elements;

/// <summary>Whom an application pool runs as. A password is never part of it.</summary>
public sealed record DeployPoolAccount(string Pool, IisIdentity Identity, string UserName);

/// <summary>Of a copied card: whose published files it gets, and which of its projects was which.</summary>
public sealed record DeployCopy(Guid Card, IReadOnlyDictionary<Guid, Guid> OldProjectOf);

/// <summary>Stored data of a Deploy card. What runs is asked from IIS each time and is never in it.</summary>
public sealed record DeployElementData
{
    public IReadOnlyList<DeployProject> Projects { get; init; } = [];

    /// <summary>The accounts the user chose, for the next computer.</summary>
    public IReadOnlyList<DeployPoolAccount> Accounts { get; init; } = [];

    /// <summary>IIS runs each app of the card from a folder of its own in this one. Null for the usual place of each: in the folder of its website.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IisFolder { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeployCopy? CopyOf { get; init; }

    /// <summary>Null for the one list that every card has; see <see cref="DeployElementCore.Lists"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DeployList>? Lists { get; init; }

    /// <summary>The list that the card shows.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid Shown { get; init; }

    /// <summary>How the card shows IIS; null for the usual way.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeployIisLook? Iis { get; init; }
}

/// <summary>
/// Core of the Deploy card: its projects with their versions and the place each one goes to. Its text is the names of the projects:
/// folders, accounts and addresses belong in no copy, search or answer to an agent.
/// </summary>
public sealed class DeployElementCore : ElementCoreBase<DeployElementData>
{
    /// <summary>Only the newest publish. What there is to go back to is the backup in IIS.</summary>
    public const int KeptVersions = 1;

    private const string FirstList = "My apps";

    /// <summary>What it was called on older cards.</summary>
    private const string OldFirstList = "Projects";

    public DeployElementCore(DeployElementData? data = null)
        : base(Clean(data ?? new DeployElementData()))
    {
    }

    public static DeployElementCore Load(string? stored) => new(LoadData(stored, () => new DeployElementData()));

    /// <summary>Never empty.</summary>
    public IReadOnlyList<DeployList> Lists => Data.Lists ?? [new DeployList(Guid.Empty, FirstList)];

    /// <summary>The list that the card shows.</summary>
    public DeployList Current => Lists.FirstOrDefault(l => l.Id == Data.Shown) ?? Lists[0];

    /// <summary>The projects of the list that the card shows.</summary>
    public IReadOnlyList<DeployProject> Shown => ProjectsOf(Current.Id);

    public IReadOnlyList<DeployProject> ProjectsOf(Guid list) => [.. Data.Projects.Where(p => p.List == list)];

    public DeployProject? Find(Guid project) => Data.Projects.FirstOrDefault(p => p.Id == project);

    /// <summary>The shown project that is published from <paramref name="source"/>; a folder that was added already published has no source.</summary>
    public DeployProject? FindSource(string source) =>
        source.Length == 0 ? null : Shown.FirstOrDefault(p => string.Equals(TrimEnd(p.Source), TrimEnd(source), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds a version. A project that is there, by its id or its source, keeps its id, name and place; otherwise
    /// <paramref name="project"/> is added. Only the newest version stays.
    /// </summary>
    public void AddVersion(DeployProject project, DeployVersion version)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(version);
        DeployProject old = Find(project.Id) ?? FindSource(project.Source) ?? project;
        Put(old with
        {
            Kind = project.Kind,
            Source = project.Source.Length > 0 ? project.Source : old.Source,
            Environment = project.Environment.Length > 0 ? project.Environment : old.Environment,
            Versions = [.. old.Versions.Where(v => v.Id != version.Id).Append(version).OrderByDescending(v => v.PublishedAt).ThenByDescending(v => v.Id, StringComparer.Ordinal).Take(KeptVersions)]
        });
    }

    /// <summary>Replaces the project with the same id, or adds it at the end.</summary>
    public void Put(DeployProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Data = Data with
        {
            Projects = Find(project.Id) is null ? [.. Data.Projects, project] : [.. Data.Projects.Select(p => p.Id == project.Id ? project : p)]
        };
    }

    public void Remove(Guid project) => Data = Data with { Projects = [.. Data.Projects.Where(p => p.Id != project)] };

    /// <summary>Puts the project at a place of its list; the other lists stay as they are.</summary>
    public void Move(Guid project, int to)
    {
        if (Find(project) is not { } moved)
        {
            return;
        }

        List<DeployProject> list = [.. ProjectsOf(moved.List).Where(p => p.Id != project)];
        list.Insert(Math.Clamp(to, 0, list.Count), moved);
        var next = new Queue<DeployProject>(list);
        Data = Data with { Projects = [.. Data.Projects.Select(p => p.List == moved.List ? next.Dequeue() : p)] };
    }

    public void Show(Guid list) => Data = Data with { Shown = list };

    public void Look(DeployIisLook look) => Data = Data with { Iis = look == new DeployIisLook() ? null : look };

    /// <summary>
    /// Adds a list and shows it. With <paramref name="from"/> it gets that list's projects, as new ones without versions and places: IIS
    /// never takes them for the first ones, and each can go elsewhere.
    /// </summary>
    /// <returns>The old project of each new one.</returns>
    public IReadOnlyDictionary<Guid, Guid> AddList(string name, Guid? from = null)
    {
        var list = new DeployList(Guid.NewGuid(), name);
        (DeployProject New, Guid Old)[] copies = [.. from is { } old ? ProjectsOf(old).Where(p => p.Source.Length > 0).Select(p => (Again(p) with { List = list.Id }, p.Id)) : []];
        Data = Data with
        {
            Lists = [.. Lists, list],
            Shown = list.Id,
            Projects = [.. Data.Projects, .. copies.Select(c => c.New)]
        };
        return copies.ToDictionary(c => c.New.Id, c => c.Old);
    }

    /// <summary>
    /// The project is the one that IIS has under another id from now on: it keeps its own name and version and gets the place there.
    /// </summary>
    public void TakeOver(Guid project, InstalledProject installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        if (Find(installed.ProjectId) is null)
        {
            Data = Data with { Projects = [.. Data.Projects.Select(p => p.Id == project ? p with { Id = installed.ProjectId, Target = installed.Target } : p)] };
        }
    }

    /// <summary>The same project once more, to publish and deploy it apart from the first.</summary>
    public static DeployProject Again(DeployProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project with { Id = Guid.NewGuid(), Versions = [], Target = null, Folder = null, IisFolder = null };
    }

    public void ChangeList(Guid id, Func<DeployList, DeployList> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Data = Data with { Lists = [.. Lists.Select(l => l.Id == id ? change(l) : l)] };
    }

    /// <summary>Takes the list with its projects off the card; the last one stays.</summary>
    public void RemoveList(Guid id)
    {
        if (Lists.Count > 1)
        {
            Data = Data with { Lists = [.. Lists.Where(l => l.Id != id)], Projects = [.. Data.Projects.Where(p => p.List != id)] };
        }
    }

    /// <summary>Somebody else in the project's list has this name.</summary>
    public bool IsTaken(string name, Guid list, Guid? except = null) => ProjectsOf(list).Any(p => p.Id != except && IisPlaces.Same(p.Name, name));

    /// <summary>A new project of the list can't have this name, because of a project in it or the folder that its files would go to.</summary>
    public bool IsUsed(string name, Guid list) => IsTaken(name, list)
        || (FolderFor(null, Lists.FirstOrDefault(l => l.Id == list)?.PublishFolder ?? string.Empty, name) is { } folder && UserOf(folder.Path, []) is not null);

    /// <summary>Where a copy of the project's published files goes; null for nowhere.</summary>
    public DeployFolder? FolderOf(DeployProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return FolderFor(project.Folder, (Lists.FirstOrDefault(l => l.Id == project.List) ?? Current).PublishFolder, project.Name);
    }

    /// <param name="own">See <see cref="DeployProject.Folder"/>.</param>
    public static DeployFolder? FolderFor(string? own, string ofList, string name) =>
        own is null ? ofList.Length == 0 ? null : new DeployFolder(ofList, DeployNames.FolderFrom(name))
        : own.Length == 0 ? null
        : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(own)) is { Length: > 0 } above ? new DeployFolder(above, Path.GetFileName(Path.TrimEndingDirectorySeparator(own)))
        : new DeployFolder(own, DeployNames.FolderFrom(name));

    public void SetIisFolder(string? folder) => Data = Data with { IisFolder = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim() };

    /// <summary>What a deploy says for <see cref="DeployRequest.Folder"/>: the project's own folder, or one with its name in that of the card.</summary>
    public string? IisFolderOf(DeployProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.IisFolder ?? (Data.IisFolder is { } above ? Path.Combine(above, DeployNames.FolderFrom(project.Name)) : null);
    }

    /// <summary>
    /// The text of a cleared card. Its list is a new one, so that the environment variables of the list before are not those of projects
    /// that are added now; an undo brings the old list back, and its variables with it.
    /// </summary>
    public static string Cleared() => new DeployElementCore(new DeployElementData { Lists = [new DeployList(Guid.NewGuid(), FirstList)] }).Save();

    /// <summary>Nothing on it is the user's.</summary>
    public bool IsCleared => Data.Projects.Count == 0 && Data.Accounts.Count == 0 && Data.IisFolder is null && Lists is [{ Name: FirstList or OldFirstList, PublishFolder: "" }];

    /// <summary>The project whose files go to this folder already, or to one in it or around it.</summary>
    public DeployProject? UserOf(string folder, IReadOnlyCollection<Guid> except) =>
        Data.Projects.FirstOrDefault(p => !except.Contains(p.Id) && FolderOf(p) is { } other && Overlap(other.Path, folder));

    public static bool Overlap(string a, string b)
    {
        (a, b) = (TrimEnd(a) + '\\', TrimEnd(b) + '\\');
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    public void RemoveVersion(Guid project, string version)
    {
        if (Find(project) is { } found)
        {
            Put(found with { Versions = [.. found.Versions.Where(v => v.Id != version)] });
        }
    }

    public DeployPoolAccount? AccountOf(string pool) => Data.Accounts.FirstOrDefault(a => string.Equals(a.Pool, pool, StringComparison.OrdinalIgnoreCase));

    /// <summary>Remembers whom a pool runs as, without a password.</summary>
    public void SetAccount(string pool, IisIdentity identity, string userName) =>
        Data = Data with
        {
            Accounts =
            [
                .. Data.Accounts.Where(a => !string.Equals(a.Pool, pool, StringComparison.OrdinalIgnoreCase)),
                new DeployPoolAccount(pool, identity, identity == IisIdentity.ServiceAccount ? userName : string.Empty)
            ]
        };

    /// <summary>
    /// The text of a copied card. Its projects are new ones, so that IIS never takes the copy's for the first card's, and the files are
    /// copied by whoever finds <see cref="DeployElementData.CopyOf"/>: only those of the newest version. It has no publish folders: two cards would fill the same ones.
    /// </summary>
    public static string? TextOfCopy(Guid card, string? stored)
    {
        DeployElementData data = Load(stored).Data;
        if (data.Projects.Count == 0)
        {
            return stored;
        }

        DeployProject[] projects = [.. WithoutFolders(data).Projects.Select(p => p with { Id = Guid.NewGuid(), Versions = [.. p.Versions.OrderByDescending(v => v.PublishedAt).Take(KeptVersions)] })];
        return new DeployElementCore(WithoutFolders(data) with
        {
            Projects = projects,
            CopyOf = new DeployCopy(card, projects.Zip(data.Projects).ToDictionary(p => p.First.Id, p => p.Second.Id))
        }).Save();
    }

    /// <summary>The card as it goes to another computer: nothing that belongs to this one.</summary>
    public static string TextForExport(string? stored)
    {
        DeployElementData data = WithoutFolders(Load(stored).Data);
        return new DeployElementCore(data with { CopyOf = null, IisFolder = null, Projects = [.. data.Projects.Select(p => p with { Source = string.Empty, IisFolder = null })] }).Save();
    }

    /// <summary>The folders in IIS are for the server that the card goes to, so they go along. Null of <paramref name="mayGo"/> means the usual one there.</summary>
    public static string WithIisFolders(string exported, string? stored, Func<string?, string?> mayGo)
    {
        ArgumentNullException.ThrowIfNull(mayGo);
        DeployElementCore card = Load(exported), from = Load(stored);
        return new DeployElementCore(card.Data with
        {
            IisFolder = mayGo(from.Data.IisFolder),
            Projects = [.. card.Data.Projects.Select(p => p with { IisFolder = mayGo(from.Find(p.Id)?.IisFolder) })]
        }).Save();
    }

    public override string ToPlainText() => string.Join('\n', Data.Projects.Select(p => p.Name).Distinct());

    private static DeployElementData WithoutFolders(DeployElementData data) => data with
    {
        Projects = [.. data.Projects.Select(p => p with { Folder = null })],
        Lists = data.Lists is { } lists ? [.. lists.Select(l => l with { PublishFolder = string.Empty })] : null
    };

    private static string TrimEnd(string path) => path.Trim().TrimEnd('\\', '/');

    /// <summary>Stored text can come from anywhere: what is missing in it becomes empty.</summary>
    private static DeployElementData Clean(DeployElementData data)
    {
        DeployList[] lists = [.. (data.Lists ?? []).Where(l => l is not null).DistinctBy(l => l.Id).Select(l => l with { Name = string.IsNullOrWhiteSpace(l.Name) ? FirstList : l.Name, PublishFolder = l.PublishFolder ?? string.Empty })];
        return CleanParts(data) is var clean && lists.Length == 0
            ? clean with { Lists = null, Shown = Guid.Empty, Projects = [.. clean.Projects.Select(p => p with { List = Guid.Empty })] }
            : clean with { Lists = lists, Projects = [.. clean.Projects.Select(p => lists.Any(l => l.Id == p.List) ? p : p with { List = lists[0].Id })] };
    }

    private static DeployElementData CleanParts(DeployElementData data) => data with
    {
        Projects = [.. (data.Projects ?? []).Where(p => p is not null && p.Id != Guid.Empty).DistinctBy(p => p.Id).Select(p => p with
        {
            Name = p.Name ?? string.Empty,
            Source = p.Source ?? string.Empty,
            Environment = p.Environment ?? string.Empty,
            Versions = [.. (p.Versions ?? []).Where(v => v is not null && IsVersionId(v.Id)).Select(v => v with { Environment = v.Environment ?? string.Empty })],
            Target = p.Target is { Site.Length: > 0, Path.Length: > 0, Pool.Length: > 0 } target ? target with { HostName = target.HostName ?? string.Empty } : null
        })],
        Accounts = [.. (data.Accounts ?? []).Where(a => a is { Pool.Length: > 0 }).Select(a => a with { UserName = a.UserName ?? string.Empty })],
        CopyOf = data.CopyOf is { OldProjectOf: not null } copy ? copy : null
    };

    /// <summary>A version's id is the name of its folder, so it can't lead anywhere else.</summary>
    private static bool IsVersionId(string? id) =>
        id is { Length: > 0 and <= 100 } && id.IndexOfAny(['\\', '/', ':']) < 0 && id.Trim('.').Length > 0;
}
