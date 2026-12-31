using System.Globalization;
using System.Security.Principal;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>
/// The one backup of a project: what IIS had at its place before the last deploy, as long as it worked. A version of ours stays in its
/// folder, with whatever was changed in it. An app that no Deploy card made is copied, and its own folder is never touched.
/// </summary>
internal sealed partial class IisWork
{
    private readonly Func<string, long> _freeSpace = freeSpace ?? (folder => new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace);

    /// <param name="Folder">The name of its folder in that of the project.</param>
    /// <param name="TheirPool">The pool that it ran in, when it was there before Maswadda; null for a version of ours.</param>
    /// <param name="Home">See <see cref="InstalledEntry.Homes"/>.</param>
    private sealed record Kept(DeployVersion Version, string Folder, string? TheirPool, string? Home = null);

    /// <summary>
    /// What stays as the backup when <paramref name="next"/> goes live. Only what is known not to work leaves the backup from before in its
    /// place; one that is merely stopped, or was not asked, counts as working. The same version again is nothing to go back to, so the
    /// backup from before stays then too.
    /// </summary>
    private async Task<Kept?> KeepAsync(InstalledEntry? before, bool isUpdate, StoredIis now, StoredApplication? there, string next, string project, long nextBytes, Undo undo, Action<string> step, CancellationToken ct)
    {
        string? ran = !isUpdate ? null : there is null ? before!.Project.LiveVersion : Live(before!, now);
        if (ran is not null && !Directory.Exists(FolderOf(before!, ran)))
        {
            ran = null;
        }

        StoredApplication? theirs = ran is null && there is not null && !IsPlaceholder(there.Folder) && Directory.Exists(there.Folder) ? there : null;
        string? earlier = !isUpdate ? null : new[] { before!.Backup, before.Project.LiveVersion }.OfType<string>().FirstOrDefault(v => v != ran && Directory.Exists(FolderOf(before, v)));
        if (ran == next)
        {
            return earlier is null ? null : Of(earlier);
        }

        if (earlier is not null && (ran is not null || theirs is not null))
        {
            step("Looking whether what is there now works");
            if (theirs is null ? await FailsAsync(before!, now, ct).ConfigureAwait(false) : now.Pool(theirs.Pool) is null || FailureOf(theirs.Pool, events.Read(Recent, 400), _list.Made()) is not null)
            {
                step("It does not, so the last working version from before stays the backup");
                return Of(earlier);
            }
        }

        return ran is not null ? Of(ran)
            : theirs is not null && await CopyTheirsAsync(now, theirs, project, nextBytes, undo, step, ct).ConfigureAwait(false) is { } copy ? copy
            : earlier is not null ? Of(earlier) : null;

        Kept Of(string version)
        {
            DeployVersion kept = before!.Project.Versions.First(v => v.Id == version);

            // The one that goes live can be the backup already. It stays, under a name of its own.
            return new Kept(kept.Id == next ? kept with { Id = next.Length <= 72 ? next + ".before" : next[..72] + ".before" } : kept, before.Folders[version],
                before.IsTheirs(version) ? (version == ran ? there?.Pool : null) ?? before.Project.PoolOf(version) : null, before.Homes?.GetValueOrDefault(version));
        }
    }

    private async Task<Kept?> CopyTheirsAsync(StoredIis now, StoredApplication there, string project, long nextBytes, Undo undo, Action<string> step, CancellationToken ct)
    {
        try
        {
            step("Keeping what is there now as the backup");

            // The folder that IIS names may itself be a link to the real one. Links in it lead to things that are not of the app.
            string from = new DirectoryInfo(there.Folder).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? there.Folder;
            string[] others =
            [
                .. now.Sites.SelectMany(s => s.Applications.Select(a => a.Folder).Concat(s.Shown ?? [])).Append(places.Installed).Concat(_list.All().SelectMany(FoldersOf))
                    .Where(f => f.Length > 0 && Names.IsIn(f, there.Folder) && !Names.Same(Path.TrimEndingDirectorySeparator(f), Path.TrimEndingDirectorySeparator(there.Folder)))
                    .Select(f => Path.TrimEndingDirectorySeparator(Path.Combine(from, Path.GetRelativePath(there.Folder, f))))
            ];
            CopyList files = await Task.Run(() => CopyList.Of(from, others, ct), ct).ConfigureAwait(false);
            if (files.Files == 0)
            {
                return null;
            }

            DateTimeOffset time = clock.GetUtcNow();
            string id = string.Create(CultureInfo.InvariantCulture, $"before-{time:yyyyMMdd-HHmmss}");
            string folder = NewFolder(project, id);
            if (files.TooLongIn(folder) is { } longest)
            {
                throw new DeployException($"the path of this file is too long for a backup: {longest}");
            }

            CheckSpace(project, files.Bytes + nextBytes);
            undo.Add(() => DeleteFolder(folder));
            Directory.CreateDirectory(folder);
            rights.LetRead(folder, []);
            await files.CopyAsync(folder, Open, "Copying what is there now", keepsDates: true, step, ct).ConfigureAwait(false);
            foreach (CopyEntry entry in files.Entries)
            {
                ct.ThrowIfCancellationRequested();
                string original = Path.Combine(from, entry.Relative), copy = Path.Combine(folder, entry.Relative);
                if (Path.Exists(original) && Path.Exists(copy))
                {
                    rights.LetAsThere(original, copy, isRoot: false);
                }
            }

            rights.LetAsThere(from, folder, isRoot: true);
            if (files.Links > 0)
            {
                step($"Warning: {(files.Links == 1 ? "1 link" : $"{files.Links} links")} to other places in it {(files.Links == 1 ? "is" : "are")} not in the backup.");
            }

            var newest = new DateTimeOffset(files.Newest, TimeSpan.Zero);
            return new Kept(new DeployVersion(id, newest < time ? newest : time, string.Empty, files.Bytes, files.Files), Path.GetFileName(folder), there.Pool);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            throw new DeployException($"What is there now could not be kept as the backup, so nothing was changed: {ex.Message}", ex);
        }

        static FileStream? Open(string file)
        {
            try
            {
                // It runs, so it may write or delete some of them meanwhile.
                return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
        }
    }

    /// <summary>What IIS has at the project's place is known not to work.</summary>
    private async Task<bool> FailsAsync(InstalledEntry entry, StoredIis now, CancellationToken ct) =>
        (await StatusOfAsync(entry, now, _list.Made(), new Lazy<IReadOnlyList<WindowsEvent>>(() => events.Read(Recent, 400)), ct).ConfigureAwait(false)).State == DeployState.FailedToStart;

    /// <summary>The same version was deployed again and does not start, for example with a new variable or in another pool: what ran goes on.</summary>
    /// <returns>What to throw.</returns>
    private async Task<DeployException> PutBackAsync(InstalledEntry before, StoredApplication there, Undo undo, string? reason, string tried, Action<string> step, CancellationToken ct)
    {
        step("It does not start, so the files from before run again");
        Handover handover = BeginHandover(there.Pool);
        DeployException problem = Failed(new DeployException($"The new files did not start, so the ones from before run again. {reason}".Trim()), undo, ct);
        if (iis.Read().Pool(there.Pool) is { } pool)
        {
            GrantVersion(before, before.Project.LiveVersion, pool);
        }

        await FinishAsync(before, handover, step, ct).ConfigureAwait(false);
        CleanUp(ProjectOf(before), tried);
        return problem;
    }

    private void CheckSpace(string folder, long bytes)
    {
        long free = _freeSpace(folder);
        if (bytes > free)
        {
            throw new DeployException($"There is not enough space on {Path.GetPathRoot(folder)}: {Mb(bytes)} MB are needed, and {Mb(free)} MB are free.");
        }

        static string Mb(long value) => (value / 1_000_000 + 1).ToString("#,0", CultureInfo.InvariantCulture);
    }

    private static InstalledEntry Without(InstalledEntry entry, string version) => entry with
    {
        Project = entry.Project with
        {
            Versions = [.. entry.Project.Versions.Where(v => v.Id != version)],
            Backup = entry.Project.Backup == version ? null : entry.Project.Backup,
            WasThere = entry.IsTheirs(version) ? null : entry.Project.WasThere,
            TheirPool = entry.IsTheirs(version) ? null : entry.Project.TheirPool
        },
        Folders = entry.Folders.Where(f => f.Key != version).ToDictionary(),
        Times = entry.Times?.Where(t => t.Key != version).ToDictionary(),
        Homes = entry.Homes?.Where(h => h.Key != version).ToDictionary()
    };

    /// <summary>The pool may read the version. Files that were there before keep whoever could read them.</summary>
    private void GrantVersion(InstalledEntry entry, string version, StoredPool pool, StoredPool? also = null)
    {
        if (!entry.IsTheirs(version))
        {
            Grant(pool, entry.Project.Kind, FolderOf(entry, version), LogsOf(entry), also);
        }
        else if (accounts.SidOf(pool.Name, pool.Identity, pool.UserName) is { } user)
        {
            rights.LetReadToo(FolderOf(entry, version), [user]);
        }
    }

    /// <summary>For the pool that IIS runs the project in: what is live, and what can go live in the same pool.</summary>
    private void GrantAll(InstalledEntry entry, StoredIis now, StoredPool pool, StoredPool? also = null)
    {
        bool isTheirs = Live(entry, now) is { } live && entry.IsTheirs(live);
        foreach (string version in entry.Folders.Keys.Where(v => entry.IsTheirs(v) == isTheirs && Directory.Exists(FolderOf(entry, v))))
        {
            GrantVersion(entry, version, pool, also);
        }
    }
}
