using System.Security.Cryptography;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>
/// The one folder that IIS runs a project from, the same after every deploy: the one that the user chose, or the usual one, which is
/// <c>C:\inetpub\wwwroot\shop</c> for <c>/shop</c> under Default Web Site and <c>C:\inetpub\Shop</c> for a website of its own. The backup and
/// all that is not complete are in the project's folder in <see cref="DeployPlaces.Installed"/>, outside every website.
/// <para>
/// A folder that is in use cannot be exchanged at once. So a new version first runs from that folder of the project. When it answers, the
/// files from before go out of the one folder, the new ones go into it, and IIS goes there. At every moment IIS has a complete folder, so
/// whatever fails, or a PC that goes off, leaves the app running, and the next deploy tries again.
/// </para>
/// </summary>
internal sealed partial class IisWork
{
    private const string WwwRoot = "wwwroot";

    private readonly Func<string, string, bool> _isSameDisk = isSameDisk ?? ((a, b) => Names.Same(Path.GetPathRoot(a)!, Path.GetPathRoot(b)!));

    /// <summary>Which folder a deploy would use. It changes nothing.</summary>
    public DeployFolderAnswer FindFolder(Guid project, string name, DeployTarget target, string? wanted)
    {
        StoredIis now = iis.Read();
        IReadOnlyList<InstalledEntry> all = _list.All();
        InstalledEntry? before = all.FirstOrDefault(e => e.Project.ProjectId == project);
        string site = now.Site(target.Site)?.Name ?? target.Site, path = Names.ApplicationPath(target.Path);
        (string folder, string? problem) = PlaceFor(wanted, name, project, site, path, before, now, all);
        string? runsIn = before is null ? null : FolderOf(before, Live(before, now) ?? before.Project.LiveVersion);
        return new DeployFolderAnswer(folder, problem, runsIn is null || Names.Same(runsIn, folder) ? null : runsIn);
    }

    /// <summary>The one folder of the project at this place, and why it cannot be used.</summary>
    private (string Folder, string? Problem) PlaceFor(string? wanted, string name, Guid id, string site, string path, InstalledEntry? before, StoredIis now, IReadOnlyList<InstalledEntry> all)
    {
        if (wanted is { Length: > 0 })
        {
            try
            {
                string chosen = Names.LongFolder(Names.Folder(wanted));
                return (chosen, RefusalOf(chosen, id, site, path, before, now, all));
            }
            catch (DeployException ex)
            {
                return (wanted, ex.Message);
            }
        }

        if (wanted is null && before?.Place is { } same && IsAt(before, site, path))
        {
            return (same, RefusalOf(same, id, site, path, before, now, all));
        }

        // Under a website the folder has the address of the app, so nothing but the app itself is ever at that address.
        string beside = Path.GetDirectoryName(places.Installed)!;
        List<string> usual = [Path.Combine(beside, Names.ProjectFolder(name, id))];
        if (Names.PlainFolder(name) is { } plain)
        {
            usual.Insert(0, Path.Combine(beside, plain));
            if (path != "/" && now.Site(site)?.At("/") is { Folder.Length: > 0 } root && Path.IsPathFullyQualified(root.Folder))
            {
                string at = path[1..].Replace('/', '\\');
                usual.Insert(0, Path.Combine(Path.TrimEndingDirectorySeparator(root.Folder), Names.Same(at, plain) ? plain : at));
            }
        }

        string? problem = null;
        foreach (string folder in usual)
        {
            problem = RefusalOf(folder, id, site, path, before, now, all);
            if (problem is null)
            {
                return (folder, null);
            }
        }

        return (usual[^1], problem);
    }

    /// <summary>Why the project must not run from this folder. The helper is an administrator, so it asks all of this itself, whoever calls.</summary>
    private string? RefusalOf(string folder, Guid id, string site, string path, InstalledEntry? before, StoredIis now, IReadOnlyList<InstalledEntry> all)
    {
        const string Another = "Choose another folder.";
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "Choose a folder on a disk of this computer, not on the network.";
        }

        if (Path.GetDirectoryName(folder) is null)
        {
            return $"{folder} is a whole drive. Choose a folder on it.";
        }

        if (DiskProblemOf(Path.GetPathRoot(folder)!) is { } disk)
        {
            return disk;
        }

        if (KeptByWindows().Any(k => Names.IsIn(folder, k) || Names.IsIn(k, folder)) || folder[Path.GetPathRoot(folder)!.Length] == '$')
        {
            return $"{folder} is a folder of Windows or of installed programs. {Another}";
        }

        if (Names.IsIn(folder, places.Installed) || Names.IsIn(places.Installed, folder) || Names.IsIn(folder, places.List) || Names.IsIn(places.List, folder))
        {
            return $"Maswadda keeps its own files in {(Names.IsIn(folder, places.List) || Names.IsIn(places.List, folder) ? places.List : places.Installed)}. {Another}";
        }

        string inetpub = Path.GetDirectoryName(places.Installed)!;
        if (Names.IsIn(inetpub, folder) || (Names.IsIn(folder, inetpub) && Path.GetRelativePath(inetpub, folder).Split('\\') is var parts && Names.IsOfInetpub(parts[0]) && (parts.Length == 1 || !Names.Same(parts[0], WwwRoot))))
        {
            return $"{folder} is a folder of IIS itself. {(Names.Same(folder, Path.Combine(inetpub, WwwRoot)) ? "Choose a new folder in it." : Another)}";
        }

        for (string? at = folder; at is not null; at = Path.GetDirectoryName(at))
        {
            if (File.Exists(at))
            {
                return $"{at} is a file. {Another}";
            }

            if (Directory.Exists(at) && File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint))
            {
                return $"{at} is a link to another place, so IIS could run something else one day. Choose the real folder.";
            }
        }

        if (all.FirstOrDefault(e => e.Project.ProjectId != id && FoldersOf(e).Append(ProjectOf(e)).Append(e.Place).OfType<string>().Any(f => Names.IsIn(folder, f) || Names.IsIn(f, folder))) is { } other)
        {
            return $"This is the folder of “{other.Project.Name}”, or one in it or around it. {Another}";
        }

        if (FoldersOf(before).FirstOrDefault(f => Names.IsIn(folder, f) && !Names.Same(folder, f)) is { } runsIn)
        {
            return $"{folder} is in {runsIn}, where the app is now. {Another}";
        }

        // The place that the project leaves is gone when this deploy is over.
        if (before is not null && !IsAt(before, site, path))
        {
            now = now with { Sites = [.. now.Sites.Select(s => s with { Applications = [.. s.Applications.Where(a => !(IsAt(before, s.Name, a.Path) && Holds(before, a.Folder)))] })] };
        }

        foreach ((StoredSite s, StoredApplication a) in now.Sites.SelectMany(s => s.Applications.Select(a => (s, a))).Where(u => u.a.Folder.Length > 0 && !(Names.Same(u.s.Name, site) && Names.Same(u.a.Path, path))))
        {
            if (Names.IsIn(a.Folder, folder) && !Holds(before, a.Folder))
            {
                return $"{s.Name}{(a.Path == "/" ? string.Empty : a.Path)} runs from {a.Folder}. {Another}";
            }
        }

        if (ShownAt(now, folder, site, path) is { } address)
        {
            return $"{folder} is in the folder of a website, which could show its files at {address}. Choose a folder outside of it, or leave the usual one.";
        }

        return HasOnlyOurs(folder, before) ? null : $"There are files in {folder} that no Deploy card put there. Choose an empty or a new folder.";
    }

    private static string? DiskProblemOf(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Network ? "Choose a folder on a disk of this computer, not on the network."
                : !drive.IsReady ? $"There is no drive {root}. Choose another folder."
                : drive.DriveType != DriveType.Fixed ? $"{root} can be taken out of this computer. Choose a folder on a built-in disk."
                : drive.DriveFormat is "NTFS" or "ReFS" ? null : $"Windows cannot close folders on {root} for others, because it is formatted as {drive.DriveFormat}. Choose a folder on another drive.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return $"The drive {root} cannot be used: {ex.Message}";
        }
    }

    private static IEnumerable<string> KeptByWindows() =>
        new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath).Append(Environment.GetEnvironmentVariable("ProgramW6432")).OfType<string>().Where(f => f.Length > 0);

    /// <summary>An address other than the project's own at which a website would give out this folder; null when there is none.</summary>
    private static string? ShownAt(StoredIis now, string folder, string site, string path)
    {
        foreach (StoredSite s in now.Sites)
        {
            foreach (StoredApplication a in s.Applications.Where(a => a.Folder.Length > 0 && !(Names.Same(s.Name, site) && Names.Same(a.Path, path))))
            {
                foreach (string shown in new[] { a.Folder, RealOf(a.Folder) }.Where(f => Names.IsIn(folder, f)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string below = Path.GetRelativePath(shown, folder);
                    string address = a.Path.TrimEnd('/') + (below == "." ? string.Empty : "/" + below.Replace('\\', '/'));
                    if (!Names.Same(s.Name, site) || !Names.Same(address, path))
                    {
                        return s.Name + address;
                    }
                }
            }

            if ((s.Shown ?? []).Any(v => v.Length > 0 && (Names.IsIn(folder, v) || Names.IsIn(folder, RealOf(v)))))
            {
                return s.Name;
            }
        }

        return null;

        static string RealOf(string shown)
        {
            try
            {
                return new DirectoryInfo(shown).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? shown;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return shown;
            }
        }
    }

    /// <summary>Nothing is in it, or only what a deploy of this project put there.</summary>
    private bool HasOnlyOurs(string folder, InstalledEntry? before) =>
        IsFree(folder) || (before is not null && ((before.Leftover && Names.Same(before.Place!, folder)) || FoldersOf(before).Any(f => Names.Same(f, folder))
            || Directory.EnumerateFileSystemEntries(folder).All(e => FoldersOf(before).Any(f => Names.Same(f, e)))));

    private static bool IsFree(string folder) => !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();

    private IEnumerable<string> FoldersOf(InstalledEntry? entry) => entry?.Folders.Keys.Select(v => FolderOf(entry, v)) ?? [];

    private bool Holds(InstalledEntry? entry, string folder) => entry is not null && FoldersOf(entry).Append(ProjectOf(entry)).Append(entry.Place).OfType<string>().Any(h => Names.IsIn(folder, h));

    /// <summary>The folder that a version had for a short time: one with its name, in a folder of the project beside those of others.</summary>
    private static IEnumerable<string> HomesOf(InstalledEntry? entry) =>
        entry?.Homes?.Where(h => entry.Folders.TryGetValue(h.Key, out string? name) && name.StartsWith(h.Key, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)
            .Where(h => entry.Place is null || !Names.Same(h, Path.GetDirectoryName(entry.Place)!)).Distinct(StringComparer.OrdinalIgnoreCase) ?? [];

    private static InstalledEntry InPlace(InstalledEntry entry, string version, string folder) => entry with
    {
        Folders = new Dictionary<string, string>(entry.Folders) { [version] = Path.GetFileName(folder) },
        Homes = new Dictionary<string, string>(entry.Homes ?? new Dictionary<string, string>()) { [version] = Path.GetDirectoryName(folder)! }
    };

    /// <summary>
    /// The version that runs goes into the one folder of the project, and any other one out of it. Until IIS is told to change, it only
    /// moves files of the project, so others can be deployed meanwhile.
    /// </summary>
    /// <returns>Null for the state when nothing of IIS changed.</returns>
    private async Task<(InstalledEntry Entry, DeployStatus? Status)> BringInAsync(InstalledEntry entry, DeployStatus ran, Turn? turn, Action<string> step, CancellationToken ct)
    {
        // What does not start leaves the files from before where they are, so going back to them needs no copy.
        string live = entry.Project.LiveVersion;
        if (entry.Place is not { } place || ran.State == DeployState.FailedToStart)
        {
            return (entry, null);
        }

        if (ran.Reason is OldStillAnswers or NotTakenYet)
        {
            if (!Names.Same(FolderOf(entry, live), place))
            {
                step($"Warning: it runs from {FolderOf(entry, live)}, because the version from before may still use {place}. The next deploy puts it there.");
            }

            return (entry, null);
        }

        var undo = new Undo();
        try
        {
            foreach (string version in entry.Folders.Keys.Where(v => v != live && !Names.IsIn(FolderOf(entry, v), places.Installed) && Directory.Exists(FolderOf(entry, v))).ToArray())
            {
                step("Keeping the version from before as the backup");
                entry = await TakeAsideAsync(entry, version, ct).ConfigureAwait(false);
            }

            string from = FolderOf(entry, live);
            if (entry.IsTheirs(live) || Names.Same(from, place))
            {
                return (entry, null);
            }

            step($"Putting the files into {place}");
            await EmptyAsync(entry, place, ct).ConfigureAwait(false);
            Own? wrote = OwnOf(entry, live, ct);
            bool waits = wrote is { Added.Count: > 0 }, closes = waits && entry.Project.Kind == DeployKind.AspNetCore;
            string[] own = WithOwnConfig(entry);
            bool isWhole = !Directory.Exists(place) && _isSameDisk(from, place);
            string copy = isWhole ? NewFolder(ProjectOf(entry), $"{live}.new") : place;
            if (!isWhole)
            {
                // From here on there can be a part of it. The list says so, or nobody would know whose files these are.
                entry = entry with { Leftover = true };
                _list.Save(entry);
            }

            await CopyWholeAsync(from, copy, step, ct, wrote?.Added.Keys).ConfigureAwait(false);
            WebConfig.RenameOutput(copy, $"{live}.{RandomNumberGenerator.GetHexString(6, lowercase: true)}");
            if (isWhole)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                Directory.Move(copy, place);
            }

            InstalledEntry there = WithConfigTimes(InPlace(entry, live, place) with { Leftover = false }, own.Where(v => v == live));
            if (!entry.Leftover)
            {
                entry = entry with { Leftover = true }; // when IIS goes back, or the PC goes off now
                _list.Save(entry);
            }

            Carrying? carrying = wrote is null ? null : Begin(from, entry.Times![live], place, entry.Times[live], replaces: true, ct, links: _isSameDisk(from, place));
            if (waits && !carrying!.Links)
            {
                CheckSpace(place, wrote!.Bytes);
                await CopyAheadAsync(carrying, wrote, step, ct).ConfigureAwait(false);
            }

            if (closes)
            {
                CloseApp(place);
            }

            ct.ThrowIfCancellationRequested();
            await (turn?.TakeAgainAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            StoredIis now = iis.Read();
            DeployTarget target = entry.Project.Target;
            StoredApplication before = now.Site(target.Site)?.At(target.Path) is { } at && Names.Same(at.Folder, from) ? at : throw new DeployException("somebody changed its place in IIS meanwhile");
            Grant(PoolIn(now, before.Pool), entry.Project.Kind, place, LogsOf(entry));
            Handover handover = BeginHandover(before.Pool);
            undo.Add(() => PutBack(target.Site, before));
            iis.SetApplication(target.Site, target.Path, before.Pool, place);
            if (closes)
            {
                undo.Add(() => OpenApp(from));
                CloseApp(from);
            }

            StartAgain(before.Pool, undo);
            InstalledEntry beside = entry;
            undo.Add(() => _list.Save(beside));
            _list.Save(waits ? there with { Keep = new KeepNote(from, carrying!.Since, true) } : there);
            if (waits)
            {
                await CarryAsync(carrying!, handover.Old, closes, step, ct).ConfigureAwait(false);
                handover = handover with { Old = [.. handover.Old.Where(iis.Lives)] };
                _list.Save(there);
                OpenApp(place);
            }

            turn?.LetOthers();
            DeployStatus status = await FinishAsync(there, handover, step, ct).ConfigureAwait(false);
            if (status.State != DeployState.FailedToStart)
            {
                if (closes)
                {
                    TryOpenApp(from);
                }
                else if (carrying is not null)
                {
                    await CarryLateAsync(from, carrying.Since, place, carrying.Made, step).ConfigureAwait(false);
                }

                return (there, status);
            }

            await (turn?.TakeAgainAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            Handover back = BeginHandover(before.Pool);
            undo.Run();
            step($"Warning: it runs from {from}, because it did not start in {place}. The next deploy tries it again.");
            if (closes)
            {
                await CarryBackAsync(carrying!, back, step, ct).ConfigureAwait(false);
            }

            return (entry, await FinishAsync(entry, back, step, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException or OperationCanceledException)
        {
            await (turn?.TakeAgainAsync() ?? Task.CompletedTask).ConfigureAwait(false);
            undo.Run();
            string why = ex is OperationCanceledException ? "it was stopped" : ex.Message.TrimEnd('.');
            step($"Warning: it runs from {FolderOf(entry, live)}, because the files could not be put into {place}: {why}. The next deploy tries it again.");
            return (entry, null);
        }
    }

    /// <summary>A version leaves the one folder, for the project's folder outside every website. Only administrators see it there.</summary>
    private async Task<InstalledEntry> TakeAsideAsync(InstalledEntry entry, string version, CancellationToken ct)
    {
        string from = FolderOf(entry, version), to = NewFolder(ProjectOf(entry), version);
        InstalledEntry aside = entry with
        {
            Folders = new Dictionary<string, string>(entry.Folders) { [version] = Path.GetFileName(to) },
            Homes = entry.Homes?.Where(h => h.Key != version).ToDictionary()
        };
        if (!_isSameDisk(from, to) || !await TryMoveAsync(from, to, ct).ConfigureAwait(false))
        {
            await CopyWholeAsync(from, to, _ => { }, ct).ConfigureAwait(false);

            // First the list has the copy, then the original goes: a PC that goes off between them loses neither.
            aside = aside with { Leftover = entry.Leftover || Names.Same(from, entry.Place!) };
            _list.Save(aside);
            DeleteFolder(from);
        }

        rights.LetRead(to, []);
        _list.Save(aside);
        foreach (string home in HomesOf(entry))
        {
            DeleteIfEmpty(home);
        }

        return aside;
    }

    /// <summary>What a program holds open is often free a moment later.</summary>
    private static async Task<bool> TryMoveAsync(string from, string to, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                Directory.Move(from, to);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == 5)
                {
                    return false;
                }

                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Only what a deploy left there is deleted.</summary>
    private async Task EmptyAsync(InstalledEntry entry, string place, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        while (entry.Leftover && !IsFree(place))
        {
            DeleteFolder(place);
            if (IsFree(place))
            {
                break;
            }

            if (Environment.TickCount64 - start > _patience.Again.TotalMilliseconds)
            {
                throw new DeployException("another program has files in it open");
            }

            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        if (!IsFree(place))
        {
            throw new DeployException("there are files in it that no Deploy card put there");
        }

        DeleteIfEmpty(place);
    }

    /// <summary>A copy with the dates of the original, so that it stays known which files somebody changed. Only administrators see it.</summary>
    /// <param name="but">Files that come later.</param>
    private async Task CopyWholeAsync(string from, string to, Action<string> step, CancellationToken ct, IEnumerable<string>? but = null)
    {
        CopyList files = await Task.Run(() => CopyList.Of(from, without: [], ct), ct).ConfigureAwait(false);
        if (but is not null)
        {
            HashSet<string> later = new(but, StringComparer.OrdinalIgnoreCase);
            files = new CopyList(from, [.. files.Entries.Where(e => !later.Contains(e.Relative))]);
        }

        CheckSpace(to, files.Bytes);
        if (files.TooLongIn(to) is { } longest)
        {
            throw new DeployException($"the path of this file is too long for IIS: {longest}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        rights.Secure(to, everyoneReads: false);
        rights.LetRead(to, []);
        try
        {
            await files.CopyAsync(to, file => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan), "Copying the files", keepsDates: true, step, ct).ConfigureAwait(false);
            await Task.Run(() =>
            {
                foreach (CopyEntry entry in files.Entries)
                {
                    string original = Path.Combine(from, entry.Relative), copy = Path.Combine(to, entry.Relative);
                    if (entry.IsFolder)
                    {
                        Directory.SetCreationTimeUtc(copy, Directory.GetCreationTimeUtc(original));
                        rights.LetAsThere(original, copy, isRoot: false);
                    }
                    else
                    {
                        File.SetCreationTimeUtc(copy, File.GetCreationTimeUtc(original));
                    }
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            DeleteFolder(to);
            throw;
        }
    }

    /// <summary>
    /// Nobody but administrators reads the files from now on. Where the app was, a website above it answers again, and the files can stay
    /// longer than its application in IIS.
    /// </summary>
    private void Close(InstalledEntry entry, string? but = null)
    {
        foreach (string folder in FoldersOf(entry).Where(f => !Names.IsIn(f, places.Installed) && !Names.Same(f, but ?? string.Empty) && Directory.Exists(f)))
        {
            rights.LetRead(folder, []);
        }
    }

    /// <summary>It is still where it was, so its pool reads it again.</summary>
    private void OpenAgain(InstalledEntry entry, StoredIis now)
    {
        if (now.Site(entry.Project.Target.Site)?.At(entry.Project.Target.Path) is { } at && now.Pool(at.Pool) is { } pool)
        {
            GrantAll(entry, now, pool);
        }
    }

    /// <summary>After files of the project were deleted: an empty folder that held versions goes too, and a note about files that are gone.</summary>
    private void Tidy(InstalledEntry? before)
    {
        foreach (string home in HomesOf(before))
        {
            DeleteIfEmpty(home);
        }

        if (before is not null && _list.Find(before.Project.ProjectId) is { Leftover: true, Place: { } place } entry && IsFree(place))
        {
            _list.Save(entry with { Leftover = false });
        }
    }

    /// <summary>Deletes a version, but no file that somebody put into it after the deploy.</summary>
    /// <returns>Whether nothing of the version is there any more.</returns>
    private static bool DeleteOurs(string folder, IReadOnlySet<string> theirs)
    {
        if (theirs.Count == 0 || !Directory.Exists(folder))
        {
            DeleteFolder(folder);
            return !Directory.Exists(folder);
        }

        bool all = true;
        var inside = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(folder, "*", inside).Where(f => !theirs.Contains(f)).ToArray())
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                all = false;
            }
        }

        foreach (string inner in Directory.EnumerateDirectories(folder, "*", inside).OrderByDescending(f => f.Length).ToArray())
        {
            DeleteIfEmpty(inner);
        }

        return all;
    }

    /// <summary>The files that came into a version after its deploy. In the one folder of the project somebody may have put some of his own.</summary>
    private HashSet<string> AddedTo(InstalledEntry entry, string version)
    {
        string folder = FolderOf(entry, version), config = Path.Combine(folder, WebConfig.FileName);
        return Names.IsIn(folder, places.Installed) || !Directory.Exists(folder) || entry.Times?.GetValueOrDefault(version) is not { } times ? []
            : new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(f => f.CreationTimeUtc > times.Files && !Names.Same(f.FullName, config)).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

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
