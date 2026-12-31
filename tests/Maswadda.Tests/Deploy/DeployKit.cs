using System.Collections.Concurrent;
using System.Globalization;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Validation;

namespace Maswadda.Tests.Deploy;

/// <summary>An IIS that is only in memory. It notes what it was asked to change, and keeps no password.</summary>
internal sealed partial class PretendIis : IIisManager
{
    private readonly Lock _gate = new();
    private readonly ConcurrentDictionary<Guid, InstalledProject> _installed = [];
    private readonly ConcurrentDictionary<Guid, DeployStatus> _states = [];

    public IisReadiness Readiness { get; set; } = new(true, true, false);

    public Exception? ConnectFails { get; set; }

    public Exception? DeployFails { get; set; }

    public TimeSpan Slow { get; set; }

    /// <summary>Projects whose address does not answer until the test says so.</summary>
    public ConcurrentDictionary<Guid, TaskCompletionSource> SlowProjects { get; } = new();

    public int Connects { get; private set; }

    public int Asked { get; private set; }

    public List<string> Calls { get; } = [];

    public List<DeployRequest> Deployed { get; } = [];

    public List<string> Steps { get; } = [];

    public string? LastPassword { get; private set; }

    public List<DeployLogLine> Log { get; } = [];

    public List<IisSite> Sites { get; } = [new(IisPlaces.DefaultSite, IisRunState.Started, [new("http", "*", 80, "")], [new("/", "DefaultAppPool", @"C:\inetpub\wwwroot", false)], false)];

    public List<IisPool> Pools { get; } = [new("DefaultAppPool", IisRunState.Started, IisIdentity.ApplicationPool, "", ["Default Web Site/"], false)];

    public string[] Taken()
    {
        lock (_gate)
        {
            string[] all = [.. Calls];
            Calls.Clear();
            return all;
        }
    }

    /// <summary>A new computer, not connected.</summary>
    public void Reset()
    {
        Readiness = new(true, true, false);
        Sites.RemoveAll(s => s.Ours);
        Sites[0] = Sites[0] with { Applications = [Sites[0].Applications[0]] };
        Pools.RemoveAll(p => p.Ours);
        _installed.Clear();
        _states.Clear();
    }

    public void Set(Guid project, DeployStatus status) => _states[project] = status;

    /// <summary>It was deployed by an earlier copy of the card.</summary>
    public void Install(InstalledProject project, DeployStatus status) => (_installed[project.ProjectId], _states[project.ProjectId]) = (project, status);

    public async Task<IisReadiness> LookAsync(CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        return Readiness;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        Connects++;
        if (ConnectFails is not null)
        {
            throw ConnectFails;
        }

        Readiness = Readiness with { Connected = true };
    }

    public async Task<IisPicture> ReadAsync(CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        if (!Readiness.Connected)
        {
            throw new DeployException("The helper is gone.");
        }

        lock (_gate)
        {
            return new IisPicture([.. Sites], [.. Pools]);
        }
    }

    public async Task<IReadOnlyList<InstalledProject>> GetInstalledAsync(CancellationToken ct = default)
    {
        await Task.Delay(Slow, ct);
        return Readiness.Connected ? [.. _installed.Values] : throw new DeployException("The helper is gone.");
    }

    /// <summary>What IIS has at the place of the first deploy, when no Deploy card made it.</summary>
    public DeployVersion? WasThere { get; set; }

    public async Task<DeployStatus> DeployAsync(DeployRequest request, IProgress<string>? steps = null, CancellationToken ct = default)
    {
        steps?.Report("Copying the files…");
        await Task.Delay(Slow, ct);
        Note($"deploy {request.Name} {request.Target.Site}{request.Target.Path}");
        lock (_gate)
        {
            Deployed.Add(request);
        }

        if (DeployFails is not null && !request.Name.StartsWith("good", StringComparison.Ordinal))
        {
            throw DeployFails;
        }

        foreach (string step in Steps)
        {
            steps?.Report(step);
        }

        InstalledProject? before = _installed.GetValueOrDefault(request.ProjectId);
        bool isMove = before is not null && (before.Target.Site != request.Target.Site || before.Target.Path != request.Target.Path);
        lock (_gate)
        {
            if (isMove)
            {
                int old = Sites.FindIndex(s => s.Name == before!.Target.Site);
                Sites[old] = Sites[old] with { Applications = [.. Sites[old].Applications.Where(a => a.Path != before!.Target.Path)] };
                Sites.RemoveAll(s => s is { Ours: true, Applications.Count: 0 });
            }

            if (Pools.All(p => p.Name != request.Target.Pool))
            {
                Pools.Add(new(request.Target.Pool, IisRunState.Started, IisIdentity.ApplicationPool, "", [request.Name], true));
            }

            int at = Sites.FindIndex(s => s.Name == request.Target.Site);
            var app = new IisApplication(request.Target.Path, request.Target.Pool, @"C:\Deployed", true);
            if (at < 0)
            {
                Sites.Add(new(request.Target.Site, IisRunState.Started, [new("http", "*", request.Target.Port, request.Target.HostName)], [app], true));
            }
            else if (Sites[at].Applications.All(a => a.Path != app.Path))
            {
                Sites[at] = Sites[at] with { Applications = [.. Sites[at].Applications, app] };
            }
        }

        // What was there becomes the only backup: the version that ran, or what no card made. The same version again leaves the backup as it is.
        string? kept = before is null ? null : before.LiveVersion == request.Version.Id ? before.Backup : before.LiveVersion;
        DeployVersion? backup = isMove ? null : before is not null ? before.Versions.FirstOrDefault(v => v.Id == kept) : WasThere;
        backup = backup?.Id == request.Version.Id ? backup with { Id = backup.Id + ".before" } : backup;
        _installed[request.ProjectId] = new(request.ProjectId, request.Name, request.Kind, request.Target, request.Version.Id,
            [.. new[] { request.Version, backup }.OfType<DeployVersion>().OrderByDescending(v => v.PublishedAt)], backup?.Id, backup is not null && backup.Id == WasThere?.Id ? backup.Id : null, WasThere is null ? null : "Theirs");
        IisSite site;
        lock (_gate)
        {
            site = Sites.First(s => s.Name == request.Target.Site);
        }

        return _states[request.ProjectId] = new(DeployState.Running, null, request.Version.Id, new Uri(IisPlaces.AddressOf(site.Bindings, request.Target.Path)));
    }

    /// <summary>What the helper says about the folders; the card shows it as it is.</summary>
    public Func<string, DeployTarget, string?, DeployFolderAnswer> Folders { get; set; } = (name, target, folder) => new(folder is { Length: > 0 } ? folder : $@"C:\inetpub\wwwroot{target.Path.Replace('/', '\\')}\{name}");

    public Task<DeployFolderAnswer> FindFolderAsync(Guid projectId, string name, DeployTarget target, string? folder = null, CancellationToken ct = default) => Task.FromResult(Folders(name, target, folder));

    public Task<DeployStatus> SwitchAsync(Guid projectId, string versionId, CancellationToken ct = default)
    {
        Note($"switch {versionId}");
        _installed[projectId] = _installed[projectId] with { LiveVersion = versionId, Backup = _installed[projectId].LiveVersion };
        return Task.FromResult(_states[projectId] = _states[projectId] with { LiveVersion = versionId });
    }

    public Task DeleteVersionAsync(Guid projectId, string versionId, CancellationToken ct = default)
    {
        InstalledProject project = _installed[projectId];
        if (project.LiveVersion == versionId)
        {
            throw new DeployException("The live version stays.");
        }

        _installed[projectId] = project with { Backup = null, Versions = [.. project.Versions.Where(v => v.Id != versionId)] };
        return Do($"delete version {versionId}");
    }

    public Task RemoveAsync(Guid projectId, CancellationToken ct = default)
    {
        _installed.Remove(projectId, out InstalledProject? project);
        _states.TryRemove(projectId, out _);
        lock (_gate)
        {
            Pools.RemoveAll(p => p.Name == project?.Target.Pool && p is { Ours: true, Uses.Count: <= 1 });
        }

        return Do($"remove {project?.Name}");
    }

    public async Task<IReadOnlyDictionary<Guid, DeployStatus>> GetStatusAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct = default)
    {
        Asked++;
        Dictionary<Guid, DeployStatus> answer;
        lock (_gate)
        {
            answer = projectIds.Where(_states.ContainsKey).ToDictionary(p => p, p => _states[p]);
        }

        // As the helper does: every answer waits for the slowest project, and says how things were when it was asked.
        await Task.Delay(Slow, ct);
        await Task.WhenAll(projectIds.Where(SlowProjects.ContainsKey).Select(p => SlowProjects[p].Task));
        return answer;
    }

    public Task<IReadOnlyList<DeployLogLine>> ReadLogAsync(Guid projectId, int limit = 500, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return LogGate?.Task ?? Task.FromResult<IReadOnlyList<DeployLogLine>>([.. Log]);
        }
    }

    /// <summary>When set, the log waits for it, as behind a long deploy.</summary>
    public TaskCompletionSource<IReadOnlyList<DeployLogLine>>? LogGate { get; set; }

    public void Say(DeployLogLine line)
    {
        lock (_gate)
        {
            Log.Add(line);
        }
    }

    public Task CreatePoolAsync(string name, IisAccount account, CancellationToken ct = default)
    {
        LastPassword = account.Password;
        lock (_gate)
        {
            Pools.Add(new(name, IisRunState.Started, account.Identity, account.UserName, [], true));
        }

        return Do($"create pool {name} {account.Identity} {account.UserName}".Trim());
    }

    public Task SetPoolAccountAsync(string name, IisAccount account, CancellationToken ct = default)
    {
        LastPassword = account.Password;
        return Do($"account {name} {account.Identity} {account.UserName}".Trim());
    }

    public Task StartPoolAsync(string name, CancellationToken ct = default) => PoolAsync(name, IisRunState.Started, "start pool");

    public Task StopPoolAsync(string name, CancellationToken ct = default) => PoolAsync(name, IisRunState.Stopped, "stop pool");

    public Task RecyclePoolAsync(string name, CancellationToken ct = default) => Do($"recycle pool {name}");

    public Task DeletePoolAsync(string name, CancellationToken ct = default)
    {
        if (Pools.First(p => p.Name == name).Uses.Count > 0)
        {
            throw new DeployException($"Something still uses {name}.");
        }

        lock (_gate)
        {
            Pools.RemoveAll(p => p.Name == name);
        }

        return Do($"delete pool {name}");
    }

    public Task CreateSiteAsync(string name, IisBinding binding, string pool, CancellationToken ct = default) => Do($"create site {name} {binding.Port} {pool}");

    public Task SetSiteBindingsAsync(string name, IReadOnlyList<IisBinding> bindings, CancellationToken ct = default) => Do($"bindings {name} {string.Join(' ', bindings.Select(b => $"{b.Protocol}:{b.HostName}:{b.Port}"))}");

    public Task SetFolderAsync(string site, string path, string folder, CancellationToken ct = default) => Do($"folder {site}{path}");

    /// <summary>What was changed in every live version; unknown when null.</summary>
    public ChangedFiles Changed { get; set; } = new(true, 0, []);

    public Task<ChangedFiles> GetChangedFilesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult(Changed);

    /// <summary>What IIS runs an app from.</summary>
    public string? Folder { get; set; }

    public Task<string> LetSeeFolderAsync(string site, string path, CancellationToken ct = default)
    {
        Note($"see {site}{path}");
        return Folder is { } there ? Task.FromResult(there) : throw new DeployException("Its folder is not there.");
    }

    public Exception? PoolFails { get; set; }

    public Task SetPoolOfAsync(string site, string path, string pool, CancellationToken ct = default)
    {
        Note($"pool of {site}{path} {pool}");
        if (PoolFails is not null)
        {
            throw PoolFails;
        }

        lock (_gate)
        {
            foreach (InstalledProject project in _installed.Values.Where(p => p.Target.Site == site && p.Target.Path == path).ToList())
            {
                _installed[project.ProjectId] = project.WasThere is { } theirs && project.LiveVersion == theirs ? project with { TheirPool = pool } : project with { Target = project.Target with { Pool = pool } };
            }
        }

        return Task.CompletedTask;
    }

    public Task StartSiteAsync(string name, CancellationToken ct = default) => SiteAsync(name, IisRunState.Started, "start site");

    public Task StopSiteAsync(string name, CancellationToken ct = default) => SiteAsync(name, IisRunState.Stopped, "stop site");

    public Task DeleteSiteAsync(string name, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Sites.RemoveAll(s => s.Name == name);
        }

        return Do($"delete site {name}");
    }

    private Task SiteAsync(string name, IisRunState state, string what)
    {
        lock (_gate)
        {
            int at = Sites.FindIndex(s => s.Name == name);
            Sites[at] = Sites[at] with { State = state };
            foreach (InstalledProject project in _installed.Values.Where(p => p.Target.Site == name))
            {
                _states[project.ProjectId] = _states[project.ProjectId] with { State = state == IisRunState.Started ? DeployState.Running : DeployState.Stopped };
            }
        }

        return Do($"{what} {name}");
    }

    private Task PoolAsync(string name, IisRunState state, string what)
    {
        lock (_gate)
        {
            int at = Pools.FindIndex(p => p.Name == name);
            Pools[at] = Pools[at] with { State = state };
            foreach (InstalledProject project in _installed.Values.Where(p => p.Target.Pool == name))
            {
                _states[project.ProjectId] = _states[project.ProjectId] with { State = state == IisRunState.Started ? DeployState.Running : DeployState.Stopped };
            }
        }

        return Do($"{what} {name}");
    }

    private Task Do(string what)
    {
        Note(what);
        return Task.CompletedTask;
    }

    private void Note(string what)
    {
        lock (_gate)
        {
            Calls.Add(what);
        }
    }
}

/// <summary>Real folders with the layout that the published files have.</summary>
internal sealed class PretendFiles(string data) : IDeployFiles
{
    private static DateTimeOffset _last = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public string Root => Path.Combine(data, "Deploy");

    public static string IdOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    public string FolderOf(Guid cardId, Guid projectId, string versionId) => versionId.Length == 19
        ? Path.Combine(Root, cardId.ToString("N"), projectId.ToString("N"), versionId)
        : throw new ArgumentException("Not a version.", nameof(versionId));

    public async Task<DeployVersion> AddAsync(Guid cardId, Guid projectId, string environment, Func<string, CancellationToken, Task> write, CancellationToken ct = default)
    {
        DateTimeOffset at;
        lock (typeof(PretendFiles))
        {
            at = _last = _last.AddHours(5);
        }

        string folder = FolderOf(cardId, projectId, IdOf(at));
        Directory.CreateDirectory(folder);
        try
        {
            await write(folder, ct);
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }

        FileInfo[] files = [.. new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)];
        foreach (string old in Directory.EnumerateDirectories(Path.GetDirectoryName(folder)!).OrderDescending(StringComparer.Ordinal).Skip(1).ToList())
        {
            Directory.Delete(old, recursive: true);
        }

        return new DeployVersion(IdOf(at), at, environment, files.Sum(f => f.Length), files.Length);
    }

    public IDisposable Hold(Guid cardId, Guid projectId, string versionId)
    {
        Held.Enqueue(versionId);
        return new MemoryStream();
    }

    public System.Collections.Concurrent.ConcurrentQueue<string> Held { get; } = [];

    public Task DeleteAsync(Guid cardId, Guid projectId, string versionId, CancellationToken ct = default) => DeleteFolder(FolderOf(cardId, projectId, versionId));

    public Task DeleteCardAsync(Guid cardId, CancellationToken ct = default) => DeleteFolder(Path.Combine(Root, cardId.ToString("N")));

    private static Task DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        return Task.CompletedTask;
    }
}

internal sealed class PretendPublisher : IDeployPublisher
{
    public PublishChoices Choices { get; set; } = new("shop", DeployKind.AspNetCore, ["Release"]);

    public Exception? Fails { get; set; }

    /// <summary>Only the project in the folder with this name does not build.</summary>
    public string? FailsFor { get; set; }

    /// <summary>What a publish says that it waits for, until <see cref="Turn"/>.</summary>
    public Func<PublishRequest, string?> Waits { get; set; } = _ => null;

    public TaskCompletionSource Turn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, a publish waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public List<PublishRequest> Requests { get; } = [];

    /// <summary>A folder whose files a publish gives; null for the one small file.</summary>
    public string? Writes { get; set; }

    /// <summary>Of the last publish, for more lines while it waits.</summary>
    public IProgress<string>? Output { get; private set; }

    public Task<PublishChoices> LookAsync(string source, CancellationToken ct = default) =>
        source.Contains("nothing", StringComparison.Ordinal) ? throw new DeployException("There is no project in this folder.") : Task.FromResult(Choices with { Name = Path.GetFileName(source) });

    public async Task PublishAsync(PublishRequest request, IProgress<string> output, CancellationToken ct = default)
    {
        lock (Requests)
        {
            Requests.Add(request); // several come at the same time
        }

        Output = output;
        if (Waits(request) is { } what)
        {
            request.Waits!.Report(what);
            await Turn.Task.WaitAsync(ct);
            request.Waits.Report(null);
        }

        output.Report("Building…");
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(ct);
        }

        if (Fails is not null)
        {
            throw Fails;
        }

        if (FailsFor is not null && Path.GetFileName(request.Source) == FailsFor)
        {
            throw new DeployException("It does not build.");
        }

        if (Writes is not null)
        {
            foreach (FileSystemInfo entry in new DirectoryInfo(Writes).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                string to = Path.Combine(request.Destination, Path.GetRelativePath(Writes, entry.FullName));
                if (entry is FileInfo file)
                {
                    file.CopyTo(to);
                }
                else
                {
                    Directory.CreateDirectory(to);
                }
            }

            return;
        }

        await File.WriteAllTextAsync(Path.Combine(request.Destination, "shop.dll"), "program", ct);
        ReadsFile.Copy(request.Source, request.Destination);
    }
}

/// <summary>What was changed in a source since its publish; not known until a test says it.</summary>
internal sealed class PretendChanges : ISourceChanges
{
    public ConcurrentDictionary<string, SourceChanges> Of { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ConcurrentQueue<(string Source, DateTimeOffset Since)> Asked { get; } = [];

    /// <summary>When set, a look waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async Task<SourceChanges?> FindAsync(string source, DateTimeOffset since, CancellationToken ct = default)
    {
        Asked.Enqueue((source, since));
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(ct);
        }

        return Of.GetValueOrDefault(source);
    }
}

/// <summary>Keeps to the rules of <see cref="IPublishFolder"/> with real folders, and fails when the test says so.</summary>
internal sealed class PretendPublishFolder : IPublishFolder
{
    private readonly ConcurrentDictionary<string, Guid> _ours = new(StringComparer.OrdinalIgnoreCase);

    public string? Problem { get; set; }

    public Exception? Fails { get; set; }

    /// <summary>When set, a copy waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>When set, that one does it all.</summary>
    public IPublishFolder? Real { get; set; }

    public string? ProblemOf(string root, string name, Guid projectId, string source) => Real is null ? Problem : Real.ProblemOf(root, name, projectId, source);

    public async Task PutAsync(string from, string root, string name, Guid projectId, string source, IProgress<string>? steps = null, CancellationToken ct = default)
    {
        if (Real is not null)
        {
            await Real.PutAsync(from, root, name, projectId, source, steps, ct);
            return;
        }

        steps?.Report("Copying…");
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(ct);
        }

        if (Fails is not null)
        {
            throw Fails;
        }

        string to = Path.Combine(root, name);
        if (Directory.Exists(to))
        {
            Directory.Delete(to, recursive: true);
        }

        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        _ours[to] = projectId;
    }

    public Task<bool> RenameAsync(string root, string oldName, string newName, Guid projectId, CancellationToken ct = default)
    {
        if (Real is not null)
        {
            return Real.RenameAsync(root, oldName, newName, projectId, ct);
        }

        string old = Path.Combine(root, oldName), now = Path.Combine(root, newName);
        if (!_ours.TryRemove(old, out Guid owner) || owner != projectId)
        {
            return Task.FromResult(false);
        }

        Directory.Move(old, now);
        _ours[now] = projectId;
        return Task.FromResult(true);
    }

    public Exception? RemoveFails { get; set; }

    /// <summary>When set, a removal waits for it.</summary>
    public TaskCompletionSource? RemoveGate { get; set; }

    public ClearableFolder? Look(string root, string name, Guid projectId, string source, CancellationToken ct = default) =>
        Real is not null ? Real.Look(root, name, projectId, source, ct)
        : Path.Combine(root, name) is var folder && Directory.Exists(folder) ? new ClearableFolder(folder, 1, 7, _ours.GetValueOrDefault(folder) == projectId ? null : $"{folder} has files that Maswadda did not put there.") : null;

    public async Task<bool> RemoveAsync(string root, string name, Guid projectId, string source, CancellationToken ct = default)
    {
        if (Real is not null)
        {
            return await Real.RemoveAsync(root, name, projectId, source, ct);
        }

        if (RemoveGate is not null)
        {
            await RemoveGate.Task.WaitAsync(ct);
        }

        if (RemoveFails is not null)
        {
            throw RemoveFails;
        }

        Directory.Delete(Path.Combine(root, name), recursive: true);
        return true;
    }
}

/// <summary>Takes folders into a folder of the test: nothing of a test comes into the user's Recycle Bin.</summary>
internal sealed class PretendBin(string folder) : IRecycleBin
{
    public List<string> Taken { get; } = [];

    public DeployException? Fails { get; set; }

    public void Put(string path)
    {
        if (Fails is not null)
        {
            throw Fails;
        }

        Directory.CreateDirectory(folder);
        Directory.Move(path, Path.Combine(folder, $"{Taken.Count}"));
        Taken.Add(path);
    }
}

/// <summary>Says which files a repository keeps; null for a git that does not answer.</summary>
internal sealed class PretendGit : ISandboxedCommandRunner
{
    public string? Answer { get; set; } = string.Empty;

    /// <summary>It ended before its answer was read to the end.</summary>
    public bool IsCutOff { get; set; }

    public string? Folder { get; private set; }

    public Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default)
    {
        Folder = command.WorkingDirectory;
        return Task.FromResult(Answer is null ? SandboxRunResult.Refused("no git") : new SandboxRunResult(0, false, false, Answer, false, TimeSpan.Zero) { OutputIsPartial = IsCutOff });
    }
}

internal sealed class PretendWindows : IDeployWindows
{
    public Action<DeployPlaceViewModel>? Place { get; set; }

    public string Password { get; set; } = string.Empty;

    public Action<DeployFormViewModel>? Form { get; set; }

    public List<DeployPlaceViewModel> Places { get; } = [];

    public Task<DeployPlace?> AskPlaceAsync(DeployPlaceViewModel question)
    {
        Places.Add(question);
        if (Place is null)
        {
            return Task.FromResult<DeployPlace?>(null);
        }

        Place(question);
        Assert(question.Accept(Password), question.Problem);
        return Task.FromResult(question.Answer);
    }

    public Task<DeployForm?> AskFormAsync(DeployFormViewModel question)
    {
        if (Form is null)
        {
            return Task.FromResult<DeployForm?>(null);
        }

        Form(question);
        Assert(question.Accept(Password), question.Problem);
        return Task.FromResult(question.Answer);
    }

    private static void Assert(bool isOk, string? problem) => Xunit.Assert.True(isOk, problem);
}

/// <summary>Answers yes or no, picks what it was told, and remembers the questions.</summary>
internal sealed class DeployAnswers : IDialogService
{
    public bool Accept { get; set; } = true;

    public string? Pick { get; set; }

    public string? Prompt { get; set; }

    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
    {
        Asked.Add($"{title}\n{message}");
        return Task.FromResult(Accept);
    }

    public Task<bool> ConfirmTextChangeAsync(string title, string message, string before, string after, string confirmLabel = "Apply", string cancelLabel = "Discard") => ConfirmAsync(title, message);

    public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") => Task.FromResult(Prompt);

    public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

    public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter")
    {
        Asked.Add(title);
        return Task.FromResult(choices.FirstOrDefault(c => c.Key == Pick));
    }
}
