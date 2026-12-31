using System.Runtime.InteropServices;
using System.Text;
using Maswadda.Application.Deploy;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.DeployHost;

/// <summary>
/// What came into an app's folder after its deploy, for example uploads or a database, goes along into the version that runs next.
/// <para>
/// Files that nobody writes to are copied while the app still runs. Then IIS goes to the new version, and an <c>app_offline.htm</c> in both
/// folders keeps both apps from running (the ASP.NET Core module looks for it) until the process from before has ended and the rest is
/// there. So a database is never copied while it is open, and the new version never starts without it. When that does not work,
/// everything goes back to what ran.
/// </para>
/// </summary>
internal sealed partial class IisWork
{
    private const string OfflineFile = "app_offline.htm";
    internal const string OfflineMark = "<!-- Maswadda is carrying files over. It deletes this file by itself. -->";
    private const string Part = ".maswadda-part";

    /// <summary>SQLite's files beside a database. With another database than their own they destroy it.</summary>
    private static readonly string[] OfDatabase = ["-wal", "-shm", "-journal"];

    /// <param name="Added">Files that came after the deploy, by their path in the folder.</param>
    /// <param name="NewFolders">Folders that came after the deploy.</param>
    /// <param name="Changed">Published files that somebody changed.</param>
    /// <param name="Published">All files that were there before, also changed ones.</param>
    /// <param name="Links">Links to other places. They are never followed.</param>
    private sealed record Own(IReadOnlyDictionary<string, long> Added, IReadOnlyList<string> Folders, IReadOnlySet<string> NewFolders, IReadOnlyList<string> Changed, HashSet<string> Published, int Links)
    {
        public long Bytes => Added.Values.Sum();
    }

    /// <param name="Since">Of the version in <paramref name="From"/>.</param>
    /// <param name="Theirs">Files of the target that are never replaced.</param>
    /// <param name="Replaces">What the target has of its own comes from here too, so an older one is replaced, and one that is gone here goes there.</param>
    /// <param name="Links">The same file under two names, which needs no space and no time. The first name is deleted soon.</param>
    private sealed record Carrying(string From, VersionTimes Since, string To, VersionTimes Made, HashSet<string> Theirs, bool Replaces, bool Links = false)
    {
        public HashSet<string> Put { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>After a PC that went off in the middle: the files go to where IIS runs the app now, and no app stays closed.</summary>
    public async Task ResumeAsync(CancellationToken ct)
    {
        foreach (InstalledEntry entry in _list.All())
        {
            try
            {
                if (entry.Keep is { } keep)
                {
                    string to = FolderOf(entry, entry.Project.LiveVersion);
                    if (Directory.Exists(keep.From) && Directory.Exists(to) && File.Exists(Path.Combine(to, OfflineFile)) && entry.Times?.GetValueOrDefault(entry.Project.LiveVersion) is { } made)
                    {
                        await CarryAsync(Begin(keep.From, keep.Since, to, made, keep.Replaces, ct), [], isClosed: true, _ => { }, ct).ConfigureAwait(false);
                    }

                    _list.Save(entry with { Keep = null });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
            {
                // The app has to run again. The folder from before still has the files.
            }

        }

        foreach (string folder in _list.All().SelectMany(FoldersOf).Concat(iis.Read().Sites.SelectMany(s => s.Applications).Select(a => a.Folder)))
        {
            TryOpenApp(folder);
        }
    }

    /// <summary>What is of the app itself in a version; null when that cannot be told: helpers before did not note when they were done, and what was there before Maswadda is not known.</summary>
    private Own? OwnOf(InstalledEntry? entry, string? version, CancellationToken ct) =>
        entry is not null && version is not null && !entry.IsTheirs(version) && entry.Times?.GetValueOrDefault(version) is { } times && Directory.Exists(FolderOf(entry, version)) ? OwnOf(FolderOf(entry, version), times, ct) : null;

    private static Own OwnOf(string folder, VersionTimes times, CancellationToken ct)
    {
        CopyList all = CopyList.Of(folder, without: [], ct);
        Dictionary<string, long> added = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> published = new(StringComparer.OrdinalIgnoreCase), newFolders = new(StringComparer.OrdinalIgnoreCase);
        List<string> changed = [];
        foreach (CopyEntry entry in all.Entries)
        {
            string path = Path.Combine(folder, entry.Relative);
            if (entry.IsFolder)
            {
                if (Directory.GetCreationTimeUtc(path) > times.Files)
                {
                    newFolders.Add(entry.Relative);
                }

                continue;
            }

            var file = new FileInfo(path);
            if (!file.Exists || Names.Same(entry.Relative, OfflineFile) || entry.Relative.EndsWith(Part, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isConfig = Names.Same(entry.Relative, WebConfig.FileName);
            if (!isConfig && file.CreationTimeUtc > times.Files)
            {
                added[entry.Relative] = file.Length;
                continue;
            }

            published.Add(entry.Relative);
            if (isConfig ? LastOf(file) > times.Config : file.LastWriteTimeUtc > times.Files)
            {
                changed.Add(entry.Relative);
            }
        }

        return new Own(added, [.. all.Entries.Where(e => e.IsFolder).Select(e => e.Relative)], newFolders, changed, published, all.Links);
    }

    private static Carrying Begin(string from, VersionTimes since, string to, VersionTimes? made, bool replaces, CancellationToken ct, bool links = false)
    {
        // Without its time nothing in the target can be told apart, so all of it stays.
        replaces &= made is not null;
        VersionTimes times = made ?? new VersionTimes(DateTime.MaxValue, DateTime.MaxValue);
        Own there = OwnOf(to, times, ct);
        return new Carrying(from, since, to, made ?? new VersionTimes(DateTime.UtcNow, DateTime.UtcNow), replaces ? there.Published : [.. there.Published.Concat(there.Added.Keys)], replaces, links);
    }

    /// <summary>The new version has nothing at this path, and it is no part of a database that stays behind.</summary>
    private static bool MayGo(Carrying carrying, string file, Own own)
    {
        for (string? at = file; at is { Length: > 0 }; at = Path.GetDirectoryName(at))
        {
            if (carrying.Theirs.Contains(at))
            {
                return false;
            }
        }

        return !Directory.Exists(Path.Combine(carrying.To, file))
            && !OfDatabase.Any(o => file.EndsWith(o, StringComparison.OrdinalIgnoreCase) && file[..^o.Length] is var database && (carrying.Theirs.Contains(database) || own.Published.Contains(database)));
    }

    private static bool IsSame(string a, string b)
    {
        var one = new FileInfo(a);
        var other = new FileInfo(b);
        return one.Exists && other.Exists && one.Length == other.Length && one.LastWriteTimeUtc == other.LastWriteTimeUtc;
    }

    /// <summary>While the app still runs: what nobody writes to. The rest, and what changes until then, comes at the end.</summary>
    private async Task CopyAheadAsync(Carrying carrying, Own own, Action<string> step, CancellationToken ct)
    {
        MakeFolders(carrying, own);
        long total = Math.Max(1, own.Bytes), done = 0;
        int said = 0;
        foreach ((string file, long bytes) in own.Added.Where(f => MayGo(carrying, f.Key, own) && !File.Exists(Path.Combine(carrying.To, f.Key))))
        {
            try
            {
                await PutAsync(carrying, file, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It is open, or gone.
            }

            done += bytes;
            if (Math.Min(done, total) * 10 / total > said)
            {
                said = (int)(Math.Min(done, total) * 10 / total);
                step($"Copying the files that the app wrote, {said * 10}%");
            }
        }
    }

    /// <summary>The rest, when the processes from before have ended. It throws when a file stays open.</summary>
    /// <param name="isClosed">The app of the version from before was told to end.</param>
    private async Task CarryAsync(Carrying carrying, IReadOnlyList<Worker> old, bool isClosed, Action<string> step, CancellationToken ct, TimeSpan? most = null)
    {
        long start = Environment.TickCount64;
        double wait = (most ?? _patience.Old).TotalMilliseconds;
        bool IsLate() => Environment.TickCount64 - start > wait;
        if (isClosed && old.Any(iis.Lives))
        {
            step("Waiting until the process from before has ended");
            while (old.Any(iis.Lives) && !IsLate())
            {
                await Task.Delay(_patience.Look, ct).ConfigureAwait(false);
            }
        }

        while (true)
        {
            Own own = await Task.Run(() => OwnOf(carrying.From, carrying.Since, ct), ct).ConfigureAwait(false);
            string[] files = [.. own.Added.Keys.Where(f => MayGo(carrying, f, own) && !IsSame(Path.Combine(carrying.From, f), Path.Combine(carrying.To, f)))];
            string? open = files.FirstOrDefault(f => !IsFreeToRead(carrying, f));
            if (open is null)
            {
                MakeFolders(carrying, own);
                foreach (string file in files)
                {
                    await PutAsync(carrying, file, ct).ConfigureAwait(false);
                }

                DeleteGone(carrying, own, ct);

                // Only a program that is not the app can have written something meanwhile.
                if (files.Length == 0 || IsLate())
                {
                    return;
                }
            }
            else if (IsLate())
            {
                throw new DeployException($"A program still has {open} in {carrying.From} open, so it cannot be carried over.");
            }

            await Task.Delay(open is null ? TimeSpan.Zero : _patience.Look * 5, ct).ConfigureAwait(false);
        }
    }

    private static bool IsFreeToRead(Carrying carrying, string file)
    {
        try
        {
            Open(carrying, file).Dispose();
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Nobody may be writing it. The app could put a link in the way of its own folder, which the helper with its rights must not follow.</summary>
    private static FileStream Open(Carrying carrying, string file)
    {
        var stream = new FileStream(Path.Combine(carrying.From, file), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            string root = carrying.From;
            string config = Path.Combine(root, WebConfig.FileName);
            if (File.Exists(config))
            {
                using SafeFileHandle known = File.OpenHandle(config, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                root = Path.GetDirectoryName(PathOf(known))!;
            }

            return Names.Same(PathOf(stream.SafeFileHandle), Path.Combine(root, file)) ? stream : throw new DeployException($"{file} in {carrying.From} is a link to another place, so it cannot be carried over.");
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static string PathOf(SafeFileHandle file)
    {
        var path = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(file, path, (uint)path.Capacity, 0);
        if (length == 0 || length >= path.Capacity)
        {
            throw new IOException("Windows does not say where a file is.");
        }

        string all = path.ToString();
        return all.StartsWith(@"\\?\", StringComparison.Ordinal) ? all[4..] : all;
    }

    private static async Task PutAsync(Carrying carrying, string file, CancellationToken ct)
    {
        string source = Path.Combine(carrying.From, file), target = Path.Combine(carrying.To, file), part = target + Part;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Delete(part);
        try
        {
            if (!Link(carrying, file, part))
            {
                DateTime written;
                await using (FileStream from = Open(carrying, file))
                await using (var copy = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    written = File.GetLastWriteTimeUtc(from.SafeFileHandle);
                    await from.CopyToAsync(copy, ct).ConfigureAwait(false);
                }

                File.SetLastWriteTimeUtc(part, written);
            }

            File.Move(part, target, overwrite: true);
            if (!carrying.Links)
            {
                // Also after the next deploy it is known that this one was not published.
                File.SetCreationTimeUtc(target, Later(carrying));
            }

            carrying.Put.Add(file);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException && !File.Exists(source))
        {
            // The app deleted it meanwhile.
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>The file is held open meanwhile, so that no folder above it can become a link to another place after the look at it.</summary>
    private static bool Link(Carrying carrying, string file, string part)
    {
        if (!carrying.Links)
        {
            return false;
        }

        using FileStream held = Open(carrying, file);
        return CreateHardLinkW(part, Path.Combine(carrying.From, file), 0);
    }

    /// <summary>The clock of a disk can be some milliseconds behind.</summary>
    private static DateTime Later(Carrying carrying) => DateTime.UtcNow is var now && carrying.Made.Files.AddMilliseconds(1) is var least && now > least ? now : least;

    /// <summary>An administrator may have let the app write into some folders. That goes along too, or the files would be there and the app could not use them.</summary>
    private void MakeFolders(Carrying carrying, Own own)
    {
        foreach (string folder in own.Folders)
        {
            string source = Path.Combine(carrying.From, folder), target = Path.Combine(carrying.To, folder);
            if (own.NewFolders.Contains(folder) && !Path.Exists(target))
            {
                Directory.CreateDirectory(target);
                Directory.SetCreationTimeUtc(target, Later(carrying));
            }

            if (Directory.Exists(source) && Directory.Exists(target))
            {
                rights.LetAsThere(source, target, isRoot: false);
            }
        }
    }

    /// <summary>What the app deleted since it got it. An old journal beside a newer database would destroy it.</summary>
    private static void DeleteGone(Carrying carrying, Own own, CancellationToken ct)
    {
        foreach (string file in OwnOf(carrying.To, carrying.Made, ct).Added.Keys.Where(f => (carrying.Replaces || carrying.Put.Contains(f)) && !own.Added.ContainsKey(f) && MayGo(carrying, f, own)))
        {
            if (!File.Exists(Path.Combine(carrying.From, file)))
            {
                File.Delete(Path.Combine(carrying.To, file));
                carrying.Put.Remove(file);
            }
        }
    }

    /// <summary>What the app wrote between the look at its files and its end, when there was nothing before. The new version runs already, so nothing of it is replaced.</summary>
    private async Task CarryLateAsync(string from, VersionTimes since, string to, VersionTimes made, Action<string> step)
    {
        try
        {
            if (OwnOf(from, since, CancellationToken.None).Added.Count > 0)
            {
                Carrying carrying = Begin(from, since, to, made, replaces: false, CancellationToken.None);
                await CarryAsync(carrying, [], isClosed: false, step, CancellationToken.None, _patience.Again).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            step($"Warning: some files that the app wrote at its end could not be carried over: {ex.Message}");
        }
    }

    /// <summary>It did not start in the one folder, so it runs where it was, with what it wrote there meanwhile.</summary>
    private async Task CarryBackAsync(Carrying carrying, Handover back, Action<string> step, CancellationToken ct)
    {
        try
        {
            CloseApp(carrying.From);
            CloseApp(carrying.To);
            await CarryAsync(Begin(carrying.To, carrying.Made, carrying.From, carrying.Since, replaces: true, ct), back.Old, isClosed: true, step, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            step($"Warning: some files that the app wrote in the last moments could not be carried over: {ex.Message}");
        }
        finally
        {
            TryOpenApp(carrying.To);
            TryOpenApp(carrying.From);
        }
    }

    /// <summary>What a deploy did with the files, in one or two steps.</summary>
    /// <param name="isInBackup">The version that ran stays as the backup, with all of its files.</param>
    private static void Say(Own own, Carrying carrying, IReadOnlyCollection<string> put, bool isAgain, bool isInBackup, Action<string> step)
    {
        if (put.Count > 0)
        {
            step($"Kept {(put.Count == 1 ? "1 file" : $"{put.Count} files")} that came into the app's folder after its deploy");
        }

        string[] left = [.. own.Changed.Concat(own.Added.Keys.Where(f => !put.Contains(f) && !MayGo(carrying, f, own))).Order(StringComparer.OrdinalIgnoreCase)];
        if (left.Length > 0)
        {
            string names = string.Join(", ", left.Take(MostNamed)) + (left.Length > MostNamed ? "…" : string.Empty);
            step($"Warning: {(left.Length == 1 ? "1 published file was" : $"{left.Length} published files were")} changed on the server and {(left.Length == 1 ? "is" : "are")} {(isAgain ? "as published again" : "not carried over")}: {names}.{(isInBackup ? " The backup has the changes." : string.Empty)}");
        }

        if (own.Links > 0)
        {
            step($"Warning: {(own.Links == 1 ? "1 link" : $"{own.Links} links")} to other places in the app's folder {(own.Links == 1 ? "is" : "are")} not carried over.");
        }
    }

    /// <summary>The app at this folder ends, and does not start. A file of this name that somebody else put there does the same and stays.</summary>
    private static void CloseApp(string folder)
    {
        string file = Path.Combine(folder, OfflineFile);
        if (!File.Exists(file))
        {
            File.WriteAllText(file, OfflineMark + "<!DOCTYPE html><html><head><title>One moment</title></head><body><p>This app is being updated. Try again in a moment.</p></body></html>");
        }
    }

    private static void OpenApp(string folder)
    {
        string file = Path.Combine(folder, OfflineFile);
        for (int i = 0; File.Exists(file); i++)
        {
            try
            {
                if (File.ReadAllText(file).StartsWith(OfflineMark, StringComparison.Ordinal))
                {
                    File.Delete(file);
                }

                return;
            }
            catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100); // IIS reads it just now
            }
        }
    }

    private static void TryOpenApp(string folder)
    {
        try
        {
            OpenApp(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Restoring this version, the next deploy and the next start of the helper try it again.
        }
    }

    /// <summary>Whether the live version has ever started.</summary>
    private InstalledEntry Noted(InstalledEntry entry, DeployStatus status)
    {
        string live = entry.Project.LiveVersion;
        if (status.State == DeployState.FailedToStart || entry.Times?.GetValueOrDefault(live) is not { Ran: false } times)
        {
            return entry;
        }

        entry = entry with { Times = new Dictionary<string, VersionTimes>(entry.Times) { [live] = times with { Ran = true } } };
        _list.Save(entry);
        return entry;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string name, string existing, nint security);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
}
