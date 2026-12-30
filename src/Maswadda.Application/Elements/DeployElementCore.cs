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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeployCopy? CopyOf { get; init; }
}

/// <summary>
/// Core of the Deploy card: its projects with their versions and the place each one goes to. Its text is the names of the projects:
/// folders, accounts and addresses belong in no copy, search or answer to an agent.
/// </summary>
public sealed class DeployElementCore : ElementCoreBase<DeployElementData>
{
    /// <summary>The newest one and two to go back to.</summary>
    public const int KeptVersions = 3;

    public DeployElementCore(DeployElementData? data = null)
        : base(Clean(data ?? new DeployElementData()))
    {
    }

    public static DeployElementCore Load(string? stored) => new(LoadData(stored, () => new DeployElementData()));

    public DeployProject? Find(Guid project) => Data.Projects.FirstOrDefault(p => p.Id == project);

    /// <summary>The project that is published from <paramref name="source"/>; a folder that was added already published has no source.</summary>
    public DeployProject? FindSource(string source) =>
        source.Length == 0 ? null : Data.Projects.FirstOrDefault(p => string.Equals(TrimEnd(p.Source), TrimEnd(source), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds a version. A project that is there, by its id or its source, keeps its id, name, place and other versions; otherwise
    /// <paramref name="project"/> is added. Only the newest versions stay.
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
    /// copied by whoever finds <see cref="DeployElementData.CopyOf"/>.
    /// </summary>
    public static string? TextOfCopy(Guid card, string? stored)
    {
        DeployElementData data = Load(stored).Data;
        if (data.Projects.Count == 0)
        {
            return stored;
        }

        DeployProject[] projects = [.. data.Projects.Select(p => p with { Id = Guid.NewGuid() })];
        return new DeployElementCore(data with
        {
            Projects = projects,
            CopyOf = new DeployCopy(card, projects.Zip(data.Projects).ToDictionary(p => p.First.Id, p => p.Second.Id))
        }).Save();
    }

    /// <summary>The card as it goes to another computer: nothing that belongs to this one.</summary>
    public static string TextForExport(string? stored)
    {
        DeployElementData data = Load(stored).Data;
        return new DeployElementCore(data with { CopyOf = null, Projects = [.. data.Projects.Select(p => p with { Source = string.Empty })] }).Save();
    }

    public override string ToPlainText() => string.Join('\n', Data.Projects.Select(p => p.Name));

    private static string TrimEnd(string path) => path.Trim().TrimEnd('\\', '/');

    /// <summary>Stored text can come from anywhere: what is missing in it becomes empty.</summary>
    private static DeployElementData Clean(DeployElementData data) => data with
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
