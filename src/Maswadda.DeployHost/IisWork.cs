using System.Net.NetworkInformation;
using System.Security.Principal;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>
/// The rules of publishing to IIS: where files go, who may read them, in which order IIS is changed, and what is taken back when
/// a step fails. IIS, Windows' rights and accounts are behind small interfaces. One change runs at a time; only while a deploy waits for
/// the first answer of its app, others may be deployed (<see cref="Turns"/>).
/// </summary>
internal sealed partial class IisWork(IIisStore iis, DeployPlaces places, IRights rights, IAccounts accounts, IAsCaller caller, IProbe probe, IWindowsEvents events, TimeProvider clock, Func<int, bool>? isPortTaken = null, Patience? patience = null, IComputer? computer = null, Func<string, long>? freeSpace = null, Func<string, string, bool>? isSameDisk = null)
{
    private const string LogFolder = "logs";
    private const string SiteFolders = "_sites";

    private readonly InstalledList _list = new(places, rights);
    private readonly Func<int, bool> _isPortTaken = isPortTaken ?? IsPortTakenHere;

    /// <summary>Before the first command.</summary>
    public void Open() => _list.Secure();

    public IReadOnlyList<InstalledProject> Installed() => [.. _list.All().Select(e => e.Project with { Backup = e.Backup, Folder = FolderOf(e, e.Project.LiveVersion) })];

    public IisPicture Read()
    {
        StoredIis now = iis.Read();
        Made made = _list.Made();
        IReadOnlyList<InstalledEntry> all = _list.All();
        return new IisPicture(
            [.. now.Sites.Select(s => new IisSite(s.Name, s.State, s.Bindings, [.. s.Applications.Select(a => new IisApplication(a.Path, a.Pool, a.Folder, OwnerOf(all, s, a) is not null || (a.Path == "/" && made.Has(s))))], made.Has(s)))],
            [.. now.Pools.Select(p => new IisPool(p.Name, p.State, p.Identity, p.UserName, [.. now.InPool(p.Name).Select(u => u.Site.Name + (u.Application.Path == "/" ? string.Empty : u.Application.Path))], made.HasPool(p.Name)))]);
    }

    /// <summary>What a deploy touches while it waits for the app: its place, the one it leaves, and their pools.</summary>
    public DeployTouch ReachOf(DeployRequest request)
    {
        InstalledProject? before = _list.All().FirstOrDefault(e => e.Project.ProjectId == request.ProjectId)?.Project;
        return new DeployTouch(request.ProjectId, [(request.Target.Site, request.Target.Path), .. before is null ? [] : new[] { (before.Target.Site, before.Target.Path) }],
            [request.Target.Pool, .. before is null ? [] : new[] { before.LivePool, before.Target.Pool }]);
    }

    /// <param name="turn">Lets others change IIS while this one only waits for its app; null when nobody else does.</param>
    public async Task<DeployStatus> DeployAsync(DeployRequest request, Action<string> step, CancellationToken ct, Turn? turn = null)
    {
        // Everything that can be known is checked before anything is changed.
        string version = Names.Version(request.Version.Id);
        string from = Names.Folder(request.From);
        IReadOnlyList<VariableChange> changes = request.Variables ?? [];
        Check(changes);
        string path = Names.ApplicationPath(request.Target.Path);
        if (request.ProjectId == Guid.Empty || !Enum.IsDefined(request.Kind))
        {
            throw new DeployException("This is not a project.");
        }

        StoredIis now = iis.Read();
        if (request.Kind == DeployKind.AspNetCore && !now.HasAspNetCore)
        {
            throw new DeployException("ASP.NET Core apps need Microsoft's Hosting Bundle on this computer. Install it, and then deploy again.");
        }

        StoredSite? site = now.Site(request.Target.Site);
        StoredPool? pool = now.Pool(request.Target.Pool);
        IisBinding? binding = site is null ? NewBinding(now, new IisBinding("http", "*", request.Target.Port, request.Target.HostName)) : null;
        DeployTarget target = request.Target with
        {
            Site = site?.Name ?? Names.New(request.Target.Site, "a website"),
            Path = path,
            Pool = pool?.Name ?? Names.New(request.Target.Pool, "an application pool")
        };
        IReadOnlyList<InstalledEntry> all = _list.All();
        InstalledEntry? before = all.FirstOrDefault(e => e.Project.ProjectId == request.ProjectId);
        if (all.FirstOrDefault(e => e.Project.ProjectId != request.ProjectId && IsAt(e, target.Site, path)) is { } other && site?.At(path) is not null)
        {
            throw new DeployException($"“{other.Project.Name}” is already at this place. Choose another path.");
        }

        StoredApplication? there = site?.At(path);
        bool isUpdate = before is not null && IsAt(before, target.Site, path);
        bool isAgain = isUpdate && there is not null && Live(before!, now) == version, goesBack = false;
        string projectName = before?.Folder ?? Names.ProjectFolder(request.Name, request.ProjectId);
        string project = Path.Combine(places.Installed, projectName);
        string logs = Path.Combine(project, LogFolder);
        (string place, string? refused) = PlaceFor(request.Folder, request.Name, request.ProjectId, target.Site, path, before, now, all);
        if (refused is not null)
        {
            throw new DeployException(refused);
        }

        // A folder that holds nothing gets the files at once. Otherwise they wait beside it until they have run.
        bool isFree = IsFree(place);
        InstalledEntry entry;
        Handover handover;
        Carrying? carrying = null;
        var undo = new Undo();
        try
        {
            step("Preparing the folder");
            rights.Secure(places.Installed, everyoneReads: false);
            rights.Secure(project, everyoneReads: false);
            string folder = NewFolder(project, version), prepared = folder;
            using VersionCopy copy = VersionCopy.Read(request.Version, from, folder, caller, ct);
            if (copy.Files.TooLongIn(place) is { } longest)
            {
                throw new DeployException($"The path of this file is too long for IIS in {place}: {longest}");
            }

            // What came into the app's folder after its deploy goes along.
            string? ran = before is null ? null : Live(before, now) ?? (now.Site(before.Project.Target.Site)?.At(before.Project.Target.Path) is null ? before.Project.LiveVersion : null);
            Own? wrote = OwnOf(before, ran, ct);
            CheckSpace(project, copy.Files.Bytes + (wrote?.Bytes ?? 0));
            CheckSpace(place, copy.Files.Bytes + (wrote?.Bytes ?? 0));

            if (isAgain)
            {
                step("Looking whether what is there now works");
                goesBack = !await FailsAsync(before!, now, ct).ConfigureAwait(false);
            }

            // What works now is kept before anything else, so that a copy that fails leaves everything as it is.
            Kept? kept = await KeepAsync(before, isUpdate, now, there, version, project, copy.Files.Bytes, undo, step, ct).ConfigureAwait(false);
            undo.Add(() => DeleteFolder(prepared));

            // Until the copy is complete only administrators see it.
            Directory.CreateDirectory(folder);
            rights.LetRead(folder, []);
            await copy.RunAsync(folder, step, ct).ConfigureAwait(false);
            Directory.CreateDirectory(logs);
            if (request.Kind == DeployKind.AspNetCore)
            {
                WebConfig.PrepareAspNetCore(folder, logs, path, now.HasRewrite);
                WebConfig.SetVariables(folder, Merge(before is null ? [] : SetBefore(before, now, step), changes, always: false), isNew: true);
            }
            else
            {
                foreach (string warning in WebConfig.PrepareStatic(folder, path, now.HasRewrite))
                {
                    step(warning);
                }
            }

            DateTime made = clock.GetUtcNow().UtcDateTime;
            var complete = new VersionTimes(made, made, Has: wrote is not null && (kept?.Version.Id == ran || before!.Times!.GetValueOrDefault(ran!)!.Has));
            if (isFree)
            {
                step($"Putting the files into {place}");
                folder = place;
                DeleteIfEmpty(place);
                if (!Directory.Exists(place) && _isSameDisk(prepared, place))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    Directory.Move(prepared, place);
                    undo.Add(() => DeleteFolder(place));
                }
                else
                {
                    undo.Add(() => DeleteFolder(place));
                    await CopyWholeAsync(prepared, place, step, ct).ConfigureAwait(false);
                    DeleteFolder(prepared);
                }
            }

            if (wrote is not null)
            {
                carrying = Begin(FolderOf(before!, ran!), before!.Times![ran!], folder, complete, replaces: false, ct);
                await CopyAheadAsync(carrying, wrote, step, ct).ConfigureAwait(false);
            }

            // Only an app that has files of its own waits for them.
            bool waits = wrote is { Added.Count: > 0 }, closesOld = waits && before!.Project.Kind == DeployKind.AspNetCore;
            if (waits && request.Kind == DeployKind.AspNetCore)
            {
                CloseApp(folder);
            }

            ct.ThrowIfCancellationRequested();
            if (pool is null)
            {
                step($"Making the application pool {target.Pool}");
                pool = MakePool(target.Pool, new IisAccount(IisIdentity.ApplicationPool), byItself: true, undo);
            }

            StoredPool? oldPool = isUpdate && there is not null ? now.Pool(there.Pool) : null;

            // A website above answers at this address until IIS has the application, so its account must not read the files before that.
            bool opensLater = site is not null && there is null;
            if (!opensLater)
            {
                Grant(pool, request.Kind, folder, logs, oldPool);
            }

            CheckPool(now, target.Pool, folder, site is null ? null : (site.Name, path));

            // From here on nothing stops half way: it is done, or taken back.
            ct.ThrowIfCancellationRequested();
            step("Switching IIS to this version");
            if (site is null)
            {
                string root = path == "/" ? folder : RootFor(target.Site, undo);
                iis.CreateSite(target.Site, binding!, target.Pool, root);
                undo.Add(() => iis.DeleteSite(target.Site));
                if (path != "/")
                {
                    LetPoolRead(root, pool);
                    iis.SetApplication(target.Site, path, target.Pool, folder);
                }

                StoredSite own = iis.Read().Site(target.Site) ?? throw new DeployException("IIS did not make the website.");
                Made without = _list.Made();
                undo.Add(() => _list.Save(without));
                _list.Save(without.With(new MadeSite(own.Name, own.Id, ByItself: true)));
            }
            else
            {
                undo.Add(there is null ? () => iis.RemoveApplication(site.Name, path) : () => PutBack(site.Name, there));
                iis.SetApplication(site.Name, path, target.Pool, folder);
                if (opensLater)
                {
                    Grant(pool, request.Kind, folder, logs);
                }
            }

            step("Starting");
            handover = BeginHandover(target.Pool);
            if (closesOld)
            {
                undo.Add(() => OpenApp(carrying!.From));
                CloseApp(carrying!.From);
            }

            StartAgain(target.Pool, undo);
            iis.StartSite(target.Site);

            // Versions from another place are made for its address there. The card still has them to deploy here.
            Dictionary<string, string> folders = new() { [version] = Path.GetFileName(folder) };
            Dictionary<string, string> homes = isFree ? new() { [version] = Path.GetDirectoryName(place)! } : [];
            Dictionary<string, VersionTimes> times = new() { [version] = complete };
            if (kept is not null)
            {
                folders[kept.Version.Id] = kept.Folder;
                if (kept.Home is not null)
                {
                    homes[kept.Version.Id] = kept.Home;
                }

                if (before?.Times?.GetValueOrDefault(kept.Version.Id) is { } since)
                {
                    times[kept.Version.Id] = since;
                }
            }

            DeployVersion[] versions = [.. new[] { request.Version with { Packed = null }, kept?.Version }.OfType<DeployVersion>().OrderByDescending(v => v.PublishedAt)];
            StoredApplication? replaced = isUpdate ? before!.Before : there is null || OwnerOf(all, site!, there) is not null ? null : there;
            entry = new InstalledEntry(new InstalledProject(request.ProjectId, request.Name, request.Kind, target, version, versions, kept?.Version.Id, kept is { TheirPool: not null } ? kept.Version.Id : null, kept?.TheirPool), projectName, folders, replaced, times, homes, place);
            entry = entry with { Leftover = !isFree && (before is { Leftover: true } || FoldersOf(before).Except(FoldersOf(entry), StringComparer.OrdinalIgnoreCase).Any(f => Names.IsIn(f, place))) };
            if (before is null)
            {
                undo.Add(() => _list.Forget(request.ProjectId));
            }
            else
            {
                undo.Add(() => _list.Save(before));
            }

            entry = entry with { Keep = waits ? new KeepNote(carrying!.From, carrying.Since, false) : null };
            _list.Save(entry);
            if (waits)
            {
                await CarryAsync(carrying!, handover.Old, closesOld, step, ct).ConfigureAwait(false);
                handover = handover with { Old = [.. handover.Old.Where(iis.Lives)] };
                entry = entry with { Keep = null };
                _list.Save(entry);
                OpenApp(folder);
            }

            if (wrote is not null)
            {
                Say(wrote, carrying!, carrying!.Put, isAgain, kept?.Version.Id == ran, step);
            }
            else if (kept is { TheirPool: not null } || (ran is not null && Directory.Exists(FolderOf(before!, ran))))
            {
                step($"Warning: it is not known which files the app that ran here wrote itself, so none is carried over.{(kept is not null && !isAgain ? " The backup has them." : string.Empty)}");
            }

            if (!goesBack)
            {
                undo.Forget();
            }

            if (oldPool is not null && oldPool != pool)
            {
                Grant(pool, request.Kind, folder, logs);
            }
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, ct);
        }

        if (before is not null && !isUpdate)
        {
            step("Removing it from where it was");
            try
            {
                Close(before, but: FolderOf(entry, version));
                TakeOut(before);
            }
            catch (DeployException ex)
            {
                OpenAgain(before, now);
                step($"It is still at its old place too: {ex.Message}");
            }
        }

        // After that: the process from before holds its files until it has ended.
        // Nothing of IIS changes until then, unless this one may have to be taken back.
        if (!goesBack)
        {
            turn?.LetOthers();
        }

        DeployStatus status = await FinishAsync(entry, handover, step, ct).ConfigureAwait(false);
        if (carrying is not null)
        {
            TryOpenApp(carrying.From);
            if (status.State != DeployState.FailedToStart && carrying.Put.Count == 0)
            {
                await CarryLateAsync(carrying.From, carrying.Since, carrying.To, carrying.Made, step).ConfigureAwait(false);
            }
        }

        if (goesBack && status.State == DeployState.FailedToStart)
        {
            throw await PutBackAsync(before!, there!, undo, status.Reason, FolderOf(entry, version), step, ct).ConfigureAwait(false);
        }

        (entry, DeployStatus? moved) = await BringInAsync(entry, status, turn, step, ct).ConfigureAwait(false);
        status = moved ?? status;
        entry = Noted(entry, status);
        await (turn?.TakeAgainAsync() ?? Task.CompletedTask).ConfigureAwait(false);

        string[] gone = [.. FoldersOf(before).Except(FoldersOf(entry), StringComparer.OrdinalIgnoreCase)];
        if (gone.Length > 0)
        {
            step(isAgain ? "Deleting the files that ran before" : "Deleting the backup from before");
        }

        CleanUp(project, gone);
        Tidy(before);
        return status;
    }

    public async Task<DeployStatus> SwitchAsync(Guid projectId, string version, CancellationToken ct)
    {
        InstalledEntry entry = Find(projectId);
        if (entry.Project.Versions.All(v => v.Id != version) || !Directory.Exists(FolderOf(entry, version)))
        {
            throw new DeployException("This backup is not there any more.");
        }

        StoredIis now = iis.Read();
        DeployTarget target = entry.Project.Target;
        StoredSite site = now.Site(target.Site) ?? throw new DeployException($"The website {target.Site} is not in IIS any more. Deploy the project again.");
        string poolName = entry.Project.PoolOf(version);
        StoredPool pool = now.Pool(poolName) ?? throw new DeployException(entry.IsTheirs(version)
            ? $"The application pool {poolName}, in which it ran, is not in IIS any more. Make one with this name, and then restore it."
            : $"The application pool {poolName} is not in IIS any more. Deploy the project again.");
        StoredApplication? there = site.At(target.Path);
        if (there is not null && !Names.IsIn(there.Folder, places.Installed) && !_list.All().Any(e => Holds(e, there.Folder)))
        {
            throw new DeployException("Something else is at this place in IIS now. Deploy the project again to put it back.");
        }

        string folder = FolderOf(entry, version);
        string? live = Live(entry, now) is { } ran && ran != version ? ran : null;
        bool isBroken = live is not null && await FailsAsync(entry, now, ct).ConfigureAwait(false);

        // What never started may have left a database half changed. The backup has it as it was before.
        bool isNever = isBroken && entry.Times?.GetValueOrDefault(live!) is not { Ran: true };
        Own? wrote = entry.IsTheirs(version) ? null : OwnOf(entry, live, ct);
        bool carries = wrote is not null && !isNever, isOnlyThere = false;
        VersionTimes? times = entry.Times?.GetValueOrDefault(version);
        Carrying? carrying = null;
        Handover handover;
        InstalledEntry switched = entry with { Project = entry.Project with { LiveVersion = version, Backup = live ?? entry.Backup } };
        if (times is not null)
        {
            switched = switched with { Times = new Dictionary<string, VersionTimes>(entry.Times!) { [version] = times with { Has = carries } } };
        }

        var undo = new Undo();
        try
        {
            OpenApp(folder);
            bool waits = false;
            if (carries)
            {
                carrying = Begin(FolderOf(entry, live!), entry.Times![live!], folder, times, entry.Times[live!].Has, ct);
                CheckSpace(folder, wrote!.Added.Where(f => MayGo(carrying, f.Key, wrote) && !IsSame(Path.Combine(carrying.From, f.Key), Path.Combine(folder, f.Key))).Sum(f => f.Value));
                await CopyAheadAsync(carrying, wrote, _ => { }, ct).ConfigureAwait(false);
                waits = wrote.Added.Count > 0 || (carrying.Replaces && OwnOf(entry, version, ct)!.Added.Count > 0);
            }

            // What somebody wrote and what does not go along is only there, so that version stays although it does not work.
            isOnlyThere = wrote is not null && (wrote.Changed.Count > 0 || wrote.Added.Keys.Any(f => carries ? !MayGo(carrying!, f, wrote) : !IsSame(Path.Combine(FolderOf(entry, live!), f), Path.Combine(folder, f))));
            bool closes = waits && entry.Project.Kind == DeployKind.AspNetCore;
            if (closes)
            {
                undo.Add(() => OpenApp(folder));
                CloseApp(folder);
            }

            GrantVersion(entry, version, pool);
            CheckPool(now, pool.Name, folder, (site.Name, target.Path));
            if (entry.Project.Kind == DeployKind.AspNetCore && live is not null && !entry.IsTheirs(live) && !entry.IsTheirs(version))
            {
                string[] own = WithOwnConfig(entry);
                Carry(FolderOf(entry, live), folder, _ => { });
                switched = WithConfigTimes(switched, own);
            }

            ct.ThrowIfCancellationRequested();
            undo.Add(there is null ? () => iis.RemoveApplication(site.Name, target.Path) : () => PutBack(site.Name, there));
            iis.SetApplication(site.Name, target.Path, pool.Name, folder);
            handover = BeginHandover(pool.Name);
            if (closes)
            {
                undo.Add(() => OpenApp(carrying!.From));
                CloseApp(carrying!.From);
            }

            StartAgain(pool.Name, undo);
            iis.StartSite(site.Name);
            undo.Add(() => _list.Save(entry));
            _list.Save(switched with { Keep = waits ? new KeepNote(carrying!.From, carrying.Since, carrying.Replaces) : null });
            if (waits)
            {
                await CarryAsync(carrying!, handover.Old, closes, _ => { }, ct).ConfigureAwait(false);
                handover = handover with { Old = [.. handover.Old.Where(iis.Lives)] };
                _list.Save(switched);
                OpenApp(folder);
            }

            undo.Forget();
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, ct);
        }

        DeployStatus status = await FinishAsync(switched, handover, _ => { }, ct).ConfigureAwait(false);
        if (carrying is not null)
        {
            TryOpenApp(carrying.From);
            if (status.State != DeployState.FailedToStart && carrying.Put.Count == 0)
            {
                await CarryLateAsync(carrying.From, carrying.Since, carrying.To, carrying.Made, _ => { }).ConfigureAwait(false);
            }
        }

        if (isBroken && !isOnlyThere && status.State != DeployState.FailedToStart)
        {
            // It did not work, so it is nothing to go back to. When both do not, nobody can say which one is of use.
            string gone = FolderOf(entry, live!);
            switched = Without(switched, live!) with { Leftover = switched.Leftover || (switched.Place is { } place && Names.Same(gone, place)) };
            _list.Save(switched);
            CleanUp(ProjectOf(entry), gone);
        }

        (switched, DeployStatus? moved) = await BringInAsync(switched, status, null, _ => { }, ct).ConfigureAwait(false);
        switched = Noted(switched, moved ?? status);
        CleanUp(ProjectOf(switched));
        Tidy(entry);
        return moved ?? status;
    }

    public void DeleteVersion(Guid projectId, string version)
    {
        InstalledEntry entry = Find(projectId);
        if (entry.Project.Versions.All(v => v.Id != version))
        {
            return;
        }

        if (Live(entry, iis.Read()) == version || entry.Project.LiveVersion == version)
        {
            throw new DeployException("This is the version that runs now. Only the backup can be deleted.");
        }

        InstalledEntry whole = entry;

        // From a time with two of them: the one before does not take its place.
        foreach (string gone in entry.Backup == version ? [.. entry.Project.Versions.Select(v => v.Id).Where(v => v != entry.Project.LiveVersion)] : new[] { version })
        {
            entry = Without(entry, gone);
        }

        _list.Save(entry);
        CleanUp(ProjectOf(entry), [.. FoldersOf(whole).Except(FoldersOf(entry), StringComparer.OrdinalIgnoreCase)]);
        Tidy(whole);
    }

    public void Remove(Guid projectId)
    {
        InstalledEntry entry = Find(projectId);
        StoredIis now = iis.Read();

        // At the address of the app a website above answers again, so nobody may read the files any more, also when some of them stay.
        Close(entry);
        try
        {
            TakeOut(entry);
        }
        catch
        {
            OpenAgain(entry, now);
            throw;
        }

        _list.Forget(projectId);

        // IIS lets an app end by itself, and until then it holds its files. What somebody else put into the folder stays.
        Dictionary<string, HashSet<string>> all = entry.Folders.Keys.DistinctBy(v => FolderOf(entry, v), StringComparer.OrdinalIgnoreCase).ToDictionary(v => FolderOf(entry, v), v => AddedTo(entry, v), StringComparer.OrdinalIgnoreCase);
        all[ProjectOf(entry)] = [];
        if (entry is { Leftover: true, Place: { } place })
        {
            all.TryAdd(place, []);
        }

        for (int i = 0; i <= 60 && all.Count > 0; i++)
        {
            if (i > 0)
            {
                Thread.Sleep(250);
            }

            foreach (string gone in all.Where(f => DeleteOurs(f.Key, f.Value)).Select(f => f.Key).ToArray())
            {
                all.Remove(gone);
            }
        }

        foreach (string home in HomesOf(entry))
        {
            DeleteIfEmpty(home);
        }
    }

    public void CreatePool(string name, IisAccount account)
    {
        name = Names.New(name, "an application pool");
        account = WindowsAccounts.Clean(account);
        if (iis.Read().Pool(name) is not null)
        {
            throw new DeployException($"There is already an application pool {name}.");
        }

        CheckAccount(account);
        var undo = new Undo();
        try
        {
            _ = MakePool(name, account, byItself: false, undo);
            undo.Forget();
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, CancellationToken.None);
        }
    }

    public async Task SetPoolAccountAsync(string name, IisAccount account, CancellationToken ct)
    {
        StoredIis now = iis.Read();
        StoredPool pool = PoolIn(now, name);
        account = WindowsAccounts.Clean(account);
        CheckAccount(account);
        StoredPool changed = pool with { Identity = account.Identity, UserName = account.UserName };

        // First the new account may read, then IIS uses it: no moment in which the apps cannot start.
        foreach (InstalledEntry entry in _list.All())
        {
            if (now.Site(entry.Project.Target.Site)?.At(entry.Project.Target.Path) is { } at && Names.Same(at.Pool, pool.Name))
            {
                GrantAll(entry, now, changed, pool);
            }
        }

        foreach (StoredSite site in now.Sites.Where(s => s.At("/") is { } root && Names.IsIn(root.Folder, Path.Combine(places.Installed, SiteFolders)) && s.Applications.Any(a => Names.Same(a.Pool, pool.Name))))
        {
            LetPoolRead(site.At("/")!.Folder, changed, pool);
        }

        Handover handover = BeginHandover(pool.Name);
        iis.SetAccount(pool.Name, account);
        bool stoppedByIis = pool.State != IisRunState.Started && FailureOf(pool.Name, events.Read(TimeSpan.FromDays(1), 200), _list.Made()) is not null;
        Touch(pool.Name);
        if (pool.State == IisRunState.Started)
        {
            iis.RecyclePool(pool.Name);
        }
        else if (stoppedByIis)
        {
            // IIS had stopped it because of the account. A pool that the user stopped stays so.
            iis.StartPool(pool.Name);
        }
        else
        {
            GrantOnly(changed);
            return;
        }

        await FinishPoolAsync(handover, ct).ConfigureAwait(false);
        GrantOnly(changed);
    }

    /// <summary>The account from before may not read any more: a web.config can hold secrets.</summary>
    private void GrantOnly(StoredPool pool)
    {
        StoredIis now = iis.Read();
        foreach (InstalledEntry entry in _list.All().Where(e => now.Site(e.Project.Target.Site)?.At(e.Project.Target.Path) is { } at && Names.Same(at.Pool, pool.Name)))
        {
            GrantAll(entry, now, pool);
        }
    }

    public async Task ChangePoolAsync(string name, PoolAction action, CancellationToken ct)
    {
        StoredIis now = iis.Read();
        StoredPool pool = PoolIn(now, name);
        Handover? handover = null;
        switch (action)
        {
            case PoolAction.Start:
                iis.StartPool(pool.Name);
                break;
            case PoolAction.Stop:
                iis.StopPool(pool.Name);
                break;
            case PoolAction.Recycle:
                handover = BeginHandover(pool.Name);
                iis.RecyclePool(pool.Name);
                break;
            case PoolAction.Delete:
                if (Names.Same(pool.Name, IisPlaces.DefaultPool))
                {
                    throw new DeployException($"{IisPlaces.DefaultPool} stays: IIS puts new applications into it.");
                }

                if (now.InPool(pool.Name).Select(u => u.Site.Name + (u.Application.Path == "/" ? string.Empty : u.Application.Path)).ToArray() is { Length: > 0 } uses)
                {
                    throw new DeployException($"This pool is still used by {string.Join(", ", uses.Take(5))}.");
                }

                iis.DeletePool(pool.Name);
                _list.Save(_list.Made().WithoutPool(pool.Name));
                return;
            default:
                throw new DeployException("This cannot be done.");
        }

        Touch(pool.Name);
        if (handover is not null)
        {
            await FinishPoolAsync(handover, ct).ConfigureAwait(false);
        }
    }

    public void CreateSite(string name, IisBinding binding, string pool)
    {
        name = Names.New(name, "a website");
        StoredIis now = iis.Read();
        if (now.Site(name) is not null)
        {
            throw new DeployException($"There is already a website {name}.");
        }

        binding = NewBinding(now, binding);
        var undo = new Undo();
        try
        {
            rights.Secure(places.Installed, everyoneReads: false);
            StoredPool used = now.Pool(pool) ?? MakePool(Names.New(pool, "an application pool"), new IisAccount(IisIdentity.ApplicationPool), byItself: true, undo);
            string root = RootFor(name, undo);
            LetPoolRead(root, used);
            iis.CreateSite(name, binding, used.Name, root);
            undo.Add(() => iis.DeleteSite(name));
            StoredSite made = iis.Read().Site(name) ?? throw new DeployException("IIS did not make the website.");
            _list.Save(_list.Made().With(new MadeSite(made.Name, made.Id, ByItself: false)));
            iis.StartSite(name);
            undo.Forget();
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, CancellationToken.None);
        }
    }

    public void SetSiteBindings(string name, IReadOnlyList<IisBinding> bindings)
    {
        StoredIis now = iis.Read();
        StoredSite site = SiteIn(now, name);
        if (bindings.Count is 0 or > 50)
        {
            throw new DeployException("A website needs at least one address.");
        }

        List<IisBinding> wanted = [];
        foreach (IisBinding binding in bindings.Where(b => b.Protocol is "http" or "https"))
        {
            // What is there already stays as it is, also https with its certificate.
            wanted.Add(site.Bindings.Contains(binding) ? binding : NewBinding(now with { Sites = [.. now.Sites.Where(s => s != site)] }, binding, site));
        }

        if (wanted.Distinct().Count() != wanted.Count)
        {
            throw new DeployException("The same address is there twice.");
        }

        iis.SetBindings(site.Name, wanted);
    }

    /// <summary>The folder at a place of IIS. The user who asks may read it from then on, when it is one of ours.</summary>
    public string LetSee(string siteName, string path)
    {
        StoredSite site = SiteIn(iis.Read(), siteName);
        StoredApplication application = ApplicationIn(site, path);
        string folder = application.Folder;
        if (!Directory.Exists(folder))
        {
            throw new DeployException($"{folder} is not there.");
        }

        if (OwnerOf(_list.All(), site, application) is not null && !caller.Run(() => MayRead(folder)))
        {
            rights.LetReadToo(folder, [caller.User]);
        }

        return folder;

        static bool MayRead(string folder)
        {
            try
            {
                using IEnumerator<string> first = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
                first.MoveNext();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public void SetFolder(string siteName, string path, string folder)
    {
        StoredIis now = iis.Read();
        StoredSite site = SiteIn(now, siteName);
        StoredApplication application = ApplicationIn(site, path);
        if (OwnerOf(_list.All(), site, application) is { } owner)
        {
            throw new DeployException($"The folder of “{owner.Project.Name}” is chosen by its Deploy card.");
        }

        folder = Names.Folder(folder);
        if (!Directory.Exists(folder))
        {
            throw new DeployException("This folder is not there.");
        }

        if (_list.All().SelectMany(e => FoldersOf(e).Append(e.Place).OfType<string>()).Append(places.Installed).Any(ours => Names.IsIn(folder, ours)) || Names.IsIn(places.Installed, folder))
        {
            throw new DeployException("This folder belongs to the projects that Deploy cards installed. Choose another one.");
        }

        StoredIis changed = now with { Sites = [.. now.Sites.Select(s => s != site ? s : s with { Applications = [.. s.Applications.Select(a => a != application ? a : a with { Folder = folder })] })] };
        foreach (InstalledEntry entry in _list.All())
        {
            if (FoldersOf(entry).Where(f => !Names.IsIn(f, places.Installed)).Any(f => ShownAt(changed, f, entry.Project.Target.Site, entry.Project.Target.Path) is not null && ShownAt(now, f, entry.Project.Target.Site, entry.Project.Target.Path) is null))
            {
                throw new DeployException($"“{entry.Project.Name}” is in this folder, and the website could show its files at another address. Choose another one.");
            }
        }

        iis.SetApplication(site.Name, application.Path, application.Pool, folder);
    }

    public async Task SetPoolOfAsync(string siteName, string path, string poolName, CancellationToken ct)
    {
        StoredIis now = iis.Read();
        StoredSite site = SiteIn(now, siteName);
        StoredApplication application = ApplicationIn(site, path);
        StoredPool pool = PoolIn(now, poolName);
        InstalledEntry? owner = OwnerOf(_list.All(), site, application);
        Handover handover = BeginHandover(pool.Name);
        var undo = new Undo();
        try
        {
            if (owner is not null)
            {
                GrantAll(owner, now, pool, PoolOrNull(now, application.Pool));
            }

            CheckPool(now, pool.Name, application.Folder, (site.Name, application.Path));
            undo.Add(() => iis.SetApplication(site.Name, application.Path, application.Pool, application.Folder));
            iis.SetApplication(site.Name, application.Path, pool.Name, application.Folder);
            if (owner is not null)
            {
                owner = Live(owner, now) is { } live && owner.IsTheirs(live) ? owner with { Project = owner.Project with { TheirPool = pool.Name } }
                    : owner with { Project = owner.Project with { Target = owner.Project.Target with { Pool = pool.Name } } };
                _list.Save(owner);
            }

            undo.Forget();
        }
        catch (Exception ex)
        {
            throw Failed(ex, undo, CancellationToken.None);
        }

        // The new pool has not run this application, so its processes need no change; only the way of the requests does.
        if (owner is not null)
        {
            await FinishMoveAsync(owner, handover, ct).ConfigureAwait(false);
            GrantOnly(pool);
        }
    }

    public void ChangeSite(string name, SiteAction action)
    {
        StoredSite site = SiteIn(iis.Read(), name);
        switch (action)
        {
            case SiteAction.Start:
                iis.StartSite(site.Name);
                break;
            case SiteAction.Stop:
                iis.StopSite(site.Name);
                break;
            case SiteAction.Delete:
                DeleteSite(site);
                break;
            default:
                throw new DeployException("This cannot be done.");
        }
    }

    private static bool IsPortTakenHere(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port);

    private static bool IsAt(InstalledEntry entry, string site, string path) => Names.Same(entry.Project.Target.Site, site) && Names.Same(entry.Project.Target.Path, path);

    private static StoredSite SiteIn(StoredIis now, string name) => now.Site(name) ?? throw new DeployException("This website is not in IIS any more.");

    private static StoredPool PoolIn(StoredIis now, string name) => PoolOrNull(now, name) ?? throw new DeployException("This application pool is not in IIS any more.");

    private static StoredPool? PoolOrNull(StoredIis now, string name) => now.Pool(name);

    private static StoredApplication ApplicationIn(StoredSite site, string path) => site.At(path) ?? throw new DeployException("There is no application at this path any more.");

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A program still holds it. It is no part of any project now, so the next change deletes it.
        }
    }

    /// <summary>Never one that is there, so never over a version that runs.</summary>
    private static string NewFolder(string project, string version)
    {
        string folder = Path.Combine(project, version);
        for (int i = 2; Directory.Exists(folder) || File.Exists(folder); i++)
        {
            folder = Path.Combine(project, $"{version}.{i}");
        }

        return folder;
    }

    private static DeployException Failed(Exception ex, Undo undo, CancellationToken ct)
    {
        bool all = undo.Run();
        string rest = all ? string.Empty : " Not everything could be put back: look at the websites and pools in the card.";
        return ex switch
        {
            OperationCanceledException when ct.IsCancellationRequested && all => throw ex,
            DeployException known when all => known,
            DeployException => new DeployException(ex.Message + rest, ex),
            UnauthorizedAccessException => new DeployException($"Windows does not allow it: {ex.Message}{rest}", ex),
            _ => new DeployException(ex.Message + rest, ex)
        };
    }

    private InstalledEntry Find(Guid project) => _list.Find(project) ?? throw new DeployException("This project is not installed on this computer.");

    private string ProjectOf(InstalledEntry entry) => Path.Combine(places.Installed, entry.Folder);

    private string LogsOf(InstalledEntry entry) => Path.Combine(ProjectOf(entry), LogFolder);

    private string FolderOf(InstalledEntry entry, string version) => Path.Combine(entry.Homes?.GetValueOrDefault(version) ?? ProjectOf(entry), entry.Folders[version]);

    /// <summary>The project that this application of IIS is, by its place and by its folder.</summary>
    private InstalledEntry? OwnerOf(IEnumerable<InstalledEntry> all, StoredSite site, StoredApplication application) =>
        all.FirstOrDefault(e => IsAt(e, site.Name, application.Path) && Holds(e, application.Folder));

    /// <summary>The version that IIS runs; null when it runs none of them.</summary>
    private string? Live(InstalledEntry entry, StoredIis now)
    {
        string? folder = now.Site(entry.Project.Target.Site)?.At(entry.Project.Target.Path)?.Folder;
        return folder is null ? null : entry.Folders.Keys.FirstOrDefault(v => Names.Same(Path.TrimEndingDirectorySeparator(folder), FolderOf(entry, v)));
    }

    private IisBinding NewBinding(StoredIis now, IisBinding binding, StoredSite? site = null)
    {
        binding = Names.Binding(binding);
        if (now.Sites.FirstOrDefault(s => s.Bindings.Any(b => b.Port == binding.Port && Names.Same(b.HostName, binding.HostName) && (b.Address == binding.Address || b.Address is "*" or "" || binding.Address == "*"))) is { } other)
        {
            throw new DeployException($"The website {other.Name} already uses port {binding.Port}{(binding.HostName.Length > 0 ? $" with the name {binding.HostName}" : string.Empty)}. Choose another port or host name.");
        }

        // Windows shares a port between the websites of IIS, but not with other programs.
        bool isOfIis = now.Sites.Append(site).Any(s => s is { State: IisRunState.Started or IisRunState.Starting } && s.Bindings.Any(b => b.Port == binding.Port));
        return !isOfIis && _isPortTaken(binding.Port) ? throw new DeployException($"Port {binding.Port} is used by another program. Choose another one.") : binding;
    }

    private StoredPool MakePool(string name, IisAccount account, bool byItself, Undo undo)
    {
        Made before = _list.Made();
        iis.CreatePool(name, account);
        undo.Add(() => iis.DeletePool(name));
        undo.Add(() => _list.Save(before));
        _list.Save(before.With(new MadePool(name, byItself)).Touch(name, clock.GetUtcNow()));
        return new StoredPool(name, IisRunState.Started, account.Identity, account.UserName);
    }

    /// <param name="also">The pool's account so far, which goes on reading until IIS uses the new one.</param>
    private void Grant(StoredPool pool, DeployKind kind, string folder, string logs, StoredPool? also = null)
    {
        List<SecurityIdentifier> users = [.. new[] { pool, also }.OfType<StoredPool>().Select(p => accounts.SidOf(p.Name, p.Identity, p.UserName)).OfType<SecurityIdentifier>().Distinct()];
        Directory.CreateDirectory(logs);
        rights.LetLog(logs, users);

        // IIS opens files that it gives out as they are with its account for visitors. An app may hold secrets, and opens its files itself.
        rights.LetRead(folder, kind == DeployKind.Static ? [.. users, new SecurityIdentifier("S-1-5-17")] : users);
    }

    private void LetPoolRead(string root, StoredPool pool, StoredPool? also = null) =>
        rights.LetRead(root, [.. new[] { pool, also }.OfType<StoredPool>().Select(p => accounts.SidOf(p.Name, p.Identity, p.UserName)).OfType<SecurityIdentifier>().Distinct(), new SecurityIdentifier("S-1-5-17")]);

    /// <summary>
    /// Every app from a Deploy card has a process of its own, so any number of them share a pool. IIS does not mix them with an app
    /// that runs in its own process, and one that is not ours is never changed for that.
    /// </summary>
    private void CheckPool(StoredIis now, string pool, string folder, (string Site, string Path)? place)
    {
        if (WebConfig.HostingModelOf(folder) is not { } mine)
        {
            return;
        }

        foreach ((StoredSite site, StoredApplication application) in now.InPool(pool))
        {
            bool isThis = place is { } p && Names.Same(site.Name, p.Site) && Names.Same(application.Path, p.Path);
            if (!isThis && WebConfig.HostingModelOf(application.Folder) is { } model && (model == "inprocess" || mine == "inprocess"))
            {
                throw new DeployException($"The application pool {pool} already runs {site.Name}{(application.Path == "/" ? string.Empty : application.Path)}, a .NET app that cannot share a pool with this one. Choose another pool.");
            }
        }
    }

    /// <summary>A pool that runs begins anew, so that no app goes on from the folder before.</summary>
    private void StartAgain(string pool, Undo undo)
    {
        if (iis.Read().Pool(pool)?.State is IisRunState.Stopped or IisRunState.Stopping)
        {
            iis.StartPool(pool);
            undo.Add(() => iis.StopPool(pool));
        }
        else
        {
            iis.RecyclePool(pool);
        }

        Touch(pool);
    }

    private void PutBack(string site, StoredApplication before)
    {
        iis.SetApplication(site, before.Path, before.Pool, before.Folder);
        if (iis.Read().Pool(before.Pool)?.State == IisRunState.Started)
        {
            iis.RecyclePool(before.Pool);
        }
    }

    private void Touch(string pool) => _list.Save(_list.Made().Touch(pool, clock.GetUtcNow()));

    /// <summary>An empty folder for a website that has only applications below it.</summary>
    private string RootFor(string site, Undo undo)
    {
        string sites = Path.Combine(places.Installed, SiteFolders);
        rights.Secure(sites, everyoneReads: false);
        string root = NewFolder(sites, Names.ProjectFolder(site, Guid.NewGuid()));
        undo.Add(() => DeleteFolder(root));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Takes a project out of IIS. What was at its place before comes back, and what only it needed goes.</summary>
    private void TakeOut(InstalledEntry entry)
    {
        StoredIis now = iis.Read();
        DeployTarget target = entry.Project.Target;
        string poolName = entry.Project.LivePool;
        if (now.Site(target.Site) is { } site && site.At(target.Path) is { } application && Holds(entry, application.Folder))
        {
            poolName = application.Pool;
            bool isAlone = site.Applications.All(a => a == application || (a.Path == "/" && IsPlaceholder(a.Folder)));
            if (isAlone && _list.Made().Sites.Any(s => s.ByItself && Names.Same(s.Name, site.Name) && s.Id == site.Id))
            {
                DeleteSite(site);
                if (entry.Before is { } placeholder && IsPlaceholder(placeholder.Folder))
                {
                    DeleteFolder(placeholder.Folder);
                }
            }
            else if (entry.Before is { } before && (now.Pool(before.Pool) is not null))
            {
                PutBack(site.Name, before);
            }
            else if (target.Path == "/")
            {
                // A website is never without a folder.
                var undo = new Undo();
                string root = RootFor(site.Name, undo);
                if (now.Pool(application.Pool) is { } pool)
                {
                    LetPoolRead(root, pool);
                }

                iis.SetApplication(site.Name, "/", application.Pool, root);
            }
            else
            {
                iis.RemoveApplication(site.Name, target.Path);
            }
        }

        StoredIis after = iis.Read();
        foreach (string name in new[] { poolName, target.Pool }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_list.Made().Pools.Any(p => p.ByItself && Names.Same(p.Name, name)) && after.Pool(name) is not null && !after.InPool(name).Any())
            {
                iis.DeletePool(name);
                _list.Save(_list.Made().WithoutPool(name));
            }
            else if (Names.Same(name, poolName) && after.Pool(name) is { State: IisRunState.Started })
            {
                // Otherwise the app would go on for a while and hold its files.
                iis.RecyclePool(name);
            }
        }
    }

    private bool IsPlaceholder(string folder) => Names.IsIn(folder, Path.Combine(places.Installed, SiteFolders));

    private void DeleteSite(StoredSite site)
    {
        iis.DeleteSite(site.Name);
        _list.Save(_list.Made().Without(site.Name));
        if (site.At("/") is { } root && IsPlaceholder(root.Folder))
        {
            DeleteFolder(root.Folder);
        }
    }

    /// <summary>Deletes every folder of a project that no version uses and IIS does not run, and old output.</summary>
    /// <param name="gone">Folders of versions that are no more, also outside the project's folder.</param>
    private void CleanUp(string project, params string[] gone)
    {
        try
        {
            InstalledEntry? entry = _list.All().FirstOrDefault(e => Names.Same(ProjectOf(e), project));
            if (entry is null || !Directory.Exists(project))
            {
                return;
            }

            StoredIis now = iis.Read();
            foreach (string folder in gone.Where(g => !Names.IsIn(g, places.Installed) && !FoldersOf(entry).Any(f => Names.IsIn(g, f)) && !now.Sites.Any(s => s.Applications.Any(a => Names.IsIn(a.Folder, g)))))
            {
                DeleteFolder(folder);
            }

            foreach (string folder in Directory.EnumerateDirectories(project))
            {
                string name = Path.GetFileName(folder);
                if (!Names.Same(name, LogFolder) && !FoldersOf(entry).Any(f => Names.Same(f, folder)) && !now.Sites.Any(s => s.Applications.Any(a => Names.IsIn(a.Folder, folder))))
                {
                    DeleteFolder(folder);
                }
            }

            OutputFiles.Trim(LogsOf(entry), clock.GetUtcNow());

            // Also what a removed project left because an app still held it.
            IReadOnlyList<InstalledEntry> all = _list.All();
            foreach (string folder in Directory.EnumerateDirectories(places.Installed))
            {
                string name = Path.GetFileName(folder);
                if (!Names.Same(name, SiteFolders) && !all.Any(e => Names.Same(e.Folder, name)) && !now.Sites.Any(s => s.Applications.Any(a => Names.IsIn(a.Folder, folder))))
                {
                    DeleteFolder(folder);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            // The project runs; what is left over goes next time.
        }
    }
}
