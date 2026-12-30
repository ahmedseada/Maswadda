namespace Maswadda.Application.Deploy;

/// <param name="Source">The folder or project file.</param>
/// <param name="Environment">One of <see cref="PublishChoices.Environments"/>.</param>
/// <param name="Destination">A new, empty folder that gets only what is published.</param>
/// <param name="Variables">Environment variables for the build. An npm project has them in its result for good.</param>
public sealed record PublishRequest(string Source, string Environment, string Destination, IReadOnlyList<VariableChange>? Variables = null);

/// <summary>What can be chosen before publishing.</summary>
/// <param name="Name">A name for the project.</param>
/// <param name="Environments">The npm environments, or the .NET configurations; the usual one for publishing first.</param>
public sealed record PublishChoices(string Name, DeployKind Kind, IReadOnlyList<string> Environments);

/// <summary>Publishes a project on this PC. A failure is a <see cref="DeployException"/> that says why; the output has the rest.</summary>
public interface IDeployPublisher
{
    Task<PublishChoices> LookAsync(string source, CancellationToken ct = default);

    /// <summary>A cancel ends the command and everything it started.</summary>
    Task PublishAsync(PublishRequest request, IProgress<string> output, CancellationToken ct = default);
}

/// <summary>The published files of Deploy cards, under the data folder, so that they go along with an exported card.</summary>
public interface IDeployFiles
{
    /// <summary>The folder of a version. It may not be there.</summary>
    string FolderOf(Guid cardId, Guid projectId, string versionId);

    /// <summary>Takes what <paramref name="write"/> puts into a new folder as the newest version; nothing stays after a failure or a cancel.</summary>
    Task<DeployVersion> AddAsync(Guid cardId, Guid projectId, string environment, Func<string, CancellationToken, Task> write, CancellationToken ct = default);

    Task DeleteAsync(Guid cardId, Guid projectId, string versionId, CancellationToken ct = default);

    Task DeleteCardAsync(Guid cardId, CancellationToken ct = default);
}

public enum IisIdentity
{
    /// <summary>The pool's own account, IIS' default.</summary>
    ApplicationPool = 0,
    NetworkService = 1,
    LocalService = 2,
    LocalSystem = 3,

    /// <summary>A Windows or domain account, or a group managed service account (its name ends with $ and it has no password).</summary>
    ServiceAccount = 4
}

public enum IisRunState
{
    Unknown,
    Starting,
    Started,
    Stopping,
    Stopped
}

/// <param name="Ours">Made by a Deploy card. Others are shown too, and changing one asks first.</param>
public sealed record IisPool(string Name, IisRunState State, IisIdentity Identity, string UserName, IReadOnlyList<string> Uses, bool Ours);

/// <param name="Path">"/" for the site itself.</param>
public sealed record IisApplication(string Path, string Pool, string Folder, bool Ours);

public sealed record IisBinding(string Protocol, string Address, int Port, string HostName);

public sealed record IisSite(string Name, IisRunState State, IReadOnlyList<IisBinding> Bindings, IReadOnlyList<IisApplication> Applications, bool Ours);

public sealed record IisPicture(IReadOnlyList<IisSite> Sites, IReadOnlyList<IisPool> Pools);

/// <param name="Installed">IIS is on this PC.</param>
/// <param name="HasAspNetCore">Microsoft's Hosting Bundle is there, which ASP.NET Core apps need.</param>
/// <param name="Connected">The administrator helper answers.</param>
public sealed record IisReadiness(bool Installed, bool HasAspNetCore, bool Connected);

/// <summary>The account of a pool. The password goes to IIS and nowhere else: never store, log or show one.</summary>
public sealed record IisAccount(IisIdentity Identity, string UserName = "", string Password = "")
{
    public override string ToString() => $"account {Identity}";
}

/// <param name="From">The folder of the version in the card's files.</param>
/// <param name="Variables">What the card wants to be set. What is set in IIS already stays, unless this was said later.</param>
public sealed record DeployRequest(Guid ProjectId, string Name, DeployKind Kind, DeployVersion Version, string From, DeployTarget Target, IReadOnlyList<VariableChange>? Variables = null);

/// <summary>What a computer's IIS holds of one project, written by the helper, so that a newer copy of the card finds it again.</summary>
/// <param name="Versions">What is still installed there, newest first; at most the live one and two before it.</param>
public sealed record InstalledProject(Guid ProjectId, string Name, DeployKind Kind, DeployTarget Target, string LiveVersion, IReadOnlyList<DeployVersion> Versions);

public enum DeployLogSource
{
    /// <summary>The app's own stdout files.</summary>
    Project = 0,

    /// <summary>Windows' event log: IIS, the ASP.NET Core module and .NET.</summary>
    Windows = 1
}

public sealed record DeployLogLine(DateTimeOffset At, DeployLogSource Source, bool IsError, string Text);

/// <summary>
/// IIS of this computer. Every call goes to a helper that runs as administrator and knows only these commands.
/// A problem is a <see cref="DeployException"/>.
/// </summary>
public interface IIisManager
{
    /// <summary>Needs no administrator.</summary>
    Task<IisReadiness> LookAsync(CancellationToken ct = default);

    /// <summary>Starts the helper; Windows asks the user when this program is not an administrator. Call it only after a click.</summary>
    Task ConnectAsync(CancellationToken ct = default);

    Task<IisPicture> ReadAsync(CancellationToken ct = default);

    Task<IReadOnlyList<InstalledProject>> GetInstalledAsync(CancellationToken ct = default);

    /// <summary>Copies the version, makes what is missing (site, applications on the way, pool), switches to it, and deletes versions that are too old.</summary>
    Task<DeployStatus> DeployAsync(DeployRequest request, IProgress<string>? steps = null, CancellationToken ct = default);

    /// <summary>Switches to a version that is still installed.</summary>
    Task<DeployStatus> SwitchAsync(Guid projectId, string versionId, CancellationToken ct = default);

    /// <summary>Deletes an old installed version. The live one and the newest one are refused.</summary>
    Task DeleteVersionAsync(Guid projectId, string versionId, CancellationToken ct = default);

    /// <summary>Takes the project out of IIS with its files. A site, folder or pool that something else uses stays.</summary>
    Task RemoveAsync(Guid projectId, CancellationToken ct = default);

    /// <summary>The real state, also after a restart: IIS is asked, then the project itself.</summary>
    Task<IReadOnlyDictionary<Guid, DeployStatus>> GetStatusAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct = default);

    Task<IReadOnlyList<DeployLogLine>> ReadLogAsync(Guid projectId, int limit = 500, CancellationToken ct = default);

    Task CreatePoolAsync(string name, IisAccount account, CancellationToken ct = default);

    Task SetPoolAccountAsync(string name, IisAccount account, CancellationToken ct = default);

    Task StartPoolAsync(string name, CancellationToken ct = default);

    Task StopPoolAsync(string name, CancellationToken ct = default);

    Task RecyclePoolAsync(string name, CancellationToken ct = default);

    /// <summary>Refused while something uses it.</summary>
    Task DeletePoolAsync(string name, CancellationToken ct = default);

    Task CreateSiteAsync(string name, IisBinding binding, string pool, CancellationToken ct = default);

    Task SetSiteBindingsAsync(string name, IReadOnlyList<IisBinding> bindings, CancellationToken ct = default);

    /// <summary>Changes the folder of an application that no Deploy card made, or of a site.</summary>
    Task SetFolderAsync(string site, string path, string folder, CancellationToken ct = default);

    Task SetPoolOfAsync(string site, string path, string pool, CancellationToken ct = default);

    Task StartSiteAsync(string name, CancellationToken ct = default);

    Task StopSiteAsync(string name, CancellationToken ct = default);

    Task DeleteSiteAsync(string name, CancellationToken ct = default);
}
