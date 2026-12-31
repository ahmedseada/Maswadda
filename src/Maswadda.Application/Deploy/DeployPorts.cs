using System.Text.Json.Serialization;

namespace Maswadda.Application.Deploy;

/// <param name="Source">The folder or project file.</param>
/// <param name="Environment">One of <see cref="PublishChoices.Environments"/>.</param>
/// <param name="Destination">A new, empty folder that gets only what is published.</param>
/// <param name="Variables">Environment variables for the build. An npm project has them in its result for good.</param>
/// <param name="Waits">Told, on any thread, what the publish waits for, and null when it goes on. Never told when it does not wait.</param>
public sealed record PublishRequest(string Source, string Environment, string Destination, IReadOnlyList<VariableChange>? Variables = null, IProgress<string?>? Waits = null);

/// <summary>What can be chosen before publishing.</summary>
/// <param name="Name">A name for the project.</param>
/// <param name="Environments">The npm environments, or the .NET configurations; the usual one for publishing first.</param>
public sealed record PublishChoices(string Name, DeployKind Kind, IReadOnlyList<string> Environments);

/// <summary>Publishes a project on this PC. A failure is a <see cref="DeployException"/> that says why; the output has the rest.</summary>
public interface IDeployPublisher
{
    Task<PublishChoices> LookAsync(string source, CancellationToken ct = default);

    /// <summary>Several can be asked for at once: they are built together or beside each other. A cancel ends the command and everything it started.</summary>
    Task PublishAsync(PublishRequest request, IProgress<string> output, CancellationToken ct = default);
}

/// <summary>The published files of Deploy cards, under the data folder, so that they go along with an exported card.</summary>
public interface IDeployFiles
{
    /// <summary>The folder of a version. It may not be there.</summary>
    string FolderOf(Guid cardId, Guid projectId, string versionId);

    /// <summary>Takes what <paramref name="write"/> puts into a new folder as the newest version; nothing stays after a failure or a cancel.</summary>
    Task<DeployVersion> AddAsync(Guid cardId, Guid projectId, string environment, Func<string, CancellationToken, Task> write, CancellationToken ct = default);

    /// <summary>While somebody reads the files of a version, a newer one does not delete them. They go when this is disposed.</summary>
    IDisposable Hold(Guid cardId, Guid projectId, string versionId);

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

/// <param name="From">The files of the version: a folder, or the zip file of a packed one. See <see cref="DeployVersion.FilesIn"/>.</param>
/// <param name="Variables">What the card wants to be set. What is set in IIS already stays, unless this was said later.</param>
/// <param name="Folder">The very folder that IIS runs the app from. Null for the one it has now, or the usual one of a new place; empty for the usual one again.</param>
public sealed record DeployRequest(Guid ProjectId, string Name, DeployKind Kind, DeployVersion Version, string From, DeployTarget Target, IReadOnlyList<VariableChange>? Variables = null, string? Folder = null);

/// <summary>What a deploy would do with a folder. Nothing was changed to find it out.</summary>
/// <param name="Folder">The very folder that the app would run from.</param>
/// <param name="Problem">Why the helper refuses it, in words for the user; null when it can be used.</param>
/// <param name="From">Where the app runs now, when the next deploy moves it; null when it stays or is new.</param>
public sealed record DeployFolderAnswer(string Folder, string? Problem = null, string? From = null);

/// <summary>What a computer's IIS holds of one project, written by the helper, so that a newer copy of the card finds it again.</summary>
/// <param name="Versions">What is still installed there, newest first: the live one and the backup. A computer with an older helper can have one more.</param>
/// <param name="Backup">The last working version, which can go back; null when there is none.</param>
/// <param name="WasThere">The one of the versions that no Deploy card made: what was at the place before Maswadda. Its files are never changed.</param>
/// <param name="TheirPool">The application pool that <paramref name="WasThere"/> ran in, and goes back to.</param>
/// <param name="Folder">The folder that the live version is in.</param>
public sealed record InstalledProject(Guid ProjectId, string Name, DeployKind Kind, DeployTarget Target, string LiveVersion, IReadOnlyList<DeployVersion> Versions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Backup = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WasThere = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TheirPool = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Folder = null)
{
    /// <summary>The application pool that runs it now. <see cref="Target"/> has that of the next deploy.</summary>
    [JsonIgnore]
    public string LivePool => PoolOf(LiveVersion);

    public bool IsTheirs(string version) => WasThere == version;

    public string PoolOf(string version) => IsTheirs(version) && TheirPool is { } pool ? pool : Target.Pool;
}

/// <summary>Published files that somebody changed in the live version since its deploy. A deploy replaces them; files that came later go along.</summary>
/// <param name="IsKnown">False for what an older helper deployed, and for what was there before Maswadda.</param>
/// <param name="Some">The names of the first ones, in the folder.</param>
public sealed record ChangedFiles(bool IsKnown, int Count, IReadOnlyList<string> Some)
{
    public static ChangedFiles NotKnown { get; } = new(false, 0, []);
}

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

    /// <summary>
    /// Copies the version, makes what is missing (site, applications on the way, pool) and switches to it. What IIS has at the place until then
    /// is kept as the backup, the only one: the last version that worked.
    /// </summary>
    Task<DeployStatus> DeployAsync(DeployRequest request, IProgress<string>? steps = null, CancellationToken ct = default);

    /// <summary>Which folder a deploy to this place would use, and whether it can. It is asked again, and refused, by the deploy itself.</summary>
    /// <param name="folder">See <see cref="DeployRequest.Folder"/>.</param>
    Task<DeployFolderAnswer> FindFolderAsync(Guid projectId, string name, DeployTarget target, string? folder = null, CancellationToken ct = default);

    /// <summary>Puts the backup back. What ran until then becomes the backup, unless it did not work.</summary>
    Task<DeployStatus> SwitchAsync(Guid projectId, string versionId, CancellationToken ct = default);

    /// <summary>Deletes the backup. The live version is refused.</summary>
    Task DeleteVersionAsync(Guid projectId, string versionId, CancellationToken ct = default);

    /// <summary>Takes the project out of IIS with its files. A site, folder or pool that something else uses stays.</summary>
    Task RemoveAsync(Guid projectId, CancellationToken ct = default);

    /// <summary>The real state, also after a restart: IIS is asked, then the project itself.</summary>
    Task<IReadOnlyDictionary<Guid, DeployStatus>> GetStatusAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct = default);

    Task<IReadOnlyList<DeployLogLine>> ReadLogAsync(Guid projectId, int limit = 500, CancellationToken ct = default);

    /// <summary>What a deploy of the version that is live already would clean away.</summary>
    Task<ChangedFiles> GetChangedFilesAsync(Guid projectId, CancellationToken ct = default);

    /// <summary>
    /// The folder that IIS shows at a place. One that a Deploy card made is closed for everybody but administrators and its pool, so the
    /// Windows user who asks gets the right to read that one. Any other folder stays as it is.
    /// </summary>
    Task<string> LetSeeFolderAsync(string site, string path, CancellationToken ct = default);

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
