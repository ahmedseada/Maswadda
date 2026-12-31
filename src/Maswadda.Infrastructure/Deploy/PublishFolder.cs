using System.Globalization;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// Puts published files into a folder of the user's own. The copy is made beside it and swapped in by renames. Only what
/// Maswadda put there itself for the same project, and nobody changed since, is ever replaced (<see cref="PublishMark"/>).
/// </summary>
public sealed class PublishFolder(MaswaddaStorageOptions options) : IPublishFolder
{
    private const long Megabyte = 1024 * 1024;
    private const long SpaceToSpare = 20 * Megabyte;

    // Tests put failures here.
    internal Func<string, bool> IsThere { get; init; } = Directory.Exists;

    internal Func<string, long?> FreeAt { get; init; } = PublishPlaces.FreeAt;

    internal Action<string, string> Move { get; init; } = Directory.Move;

    internal TimeSpan ReachLimit { get; init; } = TimeSpan.FromSeconds(10);

    internal int MoveTries { get; init; } = 8;

    private static readonly TimeSpan LockLimit = TimeSpan.FromSeconds(60);

    public string? ProblemOf(string root, string name, Guid projectId, string source)
    {
        try
        {
            return ProblemOf(root, name, projectId, source, out _, CancellationToken.None);
        }
        catch (DeployException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{Path.Combine(root, name)} can't be read: {ex.Message}";
        }
    }

    public Task PutAsync(string from, string root, string name, Guid projectId, string source, IProgress<string>? steps = null, CancellationToken ct = default) => Task.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(from);
        bool hadOld = false;
        try
        {
            string clean = Checked(root, name, projectId, source, ct);
            string target = Path.Combine(clean, name);
            List<PublishedFile> files = FilesOf(from, ct);
            long total = files.Sum(f => f.Bytes);
            Directory.CreateDirectory(clean);
            PublishWork work = PublishWork.Start(name);
            try
            {
                using (await PublishMark.LockAsync(clean, LockLimit, ct).ConfigureAwait(false))
                {
                    PublishMark mark = PublishMark.Read(clean);
                    RemoveLeft(clean, mark);
                    mark.Works.Add(work);
                    mark.Write(clean);
                }

                hadOld = Directory.Exists(target);
                if (FreeAt(clean) is { } free && free < total + SpaceToSpare)
                {
                    throw new DeployException($"There is not enough space for {target}: it needs {Megabytes(total + SpaceToSpare)} MB, and {free / Megabyte} MB are free. {Kept(hadOld)}");
                }

                string made = work.NewIn(clean);
                Directory.CreateDirectory(made);
                await CopyAsync(from, made, files, total, target, steps, ct).ConfigureAwait(false);
                List<PublishedFile> copied = FilesOf(made, ct);
                using (await PublishMark.LockAsync(clean, LockLimit, ct).ConfigureAwait(false))
                {
                    // The copy took a while, and the user or another project may have been there.
                    Checked(root, name, projectId, source, ct);
                    await SwapAsync(clean, name, projectId, work, copied, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                work.End();
                await CleanAsync(clean).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"The files could not be put into {Path.Combine(root, name)}: {ex.Message} {Kept(hadOld)}", ex);
        }
    }, ct);

    public Task<bool> RenameAsync(string root, string oldName, string newName, Guid projectId, CancellationToken ct = default) => Task.Run(async () =>
    {
        if (ProblemOfText(root, newName, out string clean) is { } wrong)
        {
            throw new DeployException(wrong);
        }

        string old = Path.Combine(clean, oldName ?? string.Empty), target = Path.Combine(clean, newName);
        if (PublishPlaces.ProblemOfName(oldName) is not null || oldName == newName)
        {
            return false;
        }

        try
        {
            Reach(clean, ct);
            if (!Directory.Exists(old))
            {
                return false;
            }

            using (await PublishMark.LockAsync(clean, LockLimit, ct).ConfigureAwait(false))
            {
                PublishMark mark = PublishMark.Read(clean);
                RemoveLeft(clean, mark);
                if (mark.Find(oldName!) is not { } filled || filled.ProjectId != projectId
                    || (Path.Exists(target) && !IisPlaces.Same(oldName, newName))
                    || PublishPlaces.ProblemOfPlace(clean, old, options.DataDirectory, null) is not null
                    || PublishPlaces.ProblemOfPlace(clean, target, options.DataDirectory, null) is not null
                    || ChangedIn(old, filled, ct) is not null)
                {
                    return false;
                }

                // Both names for a moment: whatever stops the program, the folder is still known.
                FilledFolder renamed = filled with { Name = newName };
                mark.Set(newName, renamed);
                mark.Write(clean);
                try
                {
                    await MoveAsync(old, target, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    mark.Set(newName, null);
                    mark.Set(oldName!, filled);
                    TryWrite(clean, mark);
                    if (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new DeployException($"{old} could not be renamed. {WhoHolds(old, filled, ex)}", ex);
                    }

                    throw;
                }

                mark.Set(oldName!, null);
                mark.Set(newName, renamed);
                TryWrite(clean, mark);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"{old} could not be renamed: {ex.Message}", ex);
        }
    }, ct);

    public ClearableFolder? Look(string root, string name, Guid projectId, string source, CancellationToken ct = default)
    {
        string target = Path.Combine(root ?? string.Empty, name ?? string.Empty);
        try
        {
            if (ProblemOfText(root!, name!, out string clean) is { } wrong)
            {
                return new ClearableFolder(target, 0, 0, wrong);
            }

            Reach(clean, ct);
            target = Path.Combine(clean, name!);
            if (!Directory.Exists(target))
            {
                return null;
            }

            PublishMark mark = PublishMark.Read(clean);
            if (mark.Find(name!) is null && !PublishPlaces.IsLink(target) && !Directory.EnumerateFileSystemEntries(target).Any())
            {
                return null; // an empty folder of the user
            }

            string? why = WhyNotRemoved(clean, name!, projectId, source, mark, ct);
            List<PublishedFile> files = PublishPlaces.IsLink(target) ? [] : Walk(target, _ => { }, ct);
            return new ClearableFolder(target, files.Count, files.Sum(f => f.Bytes), why);
        }
        catch (DeployException ex)
        {
            return new ClearableFolder(target, 0, 0, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ClearableFolder(target, 0, 0, $"{target} can't be read: {ex.Message}");
        }
    }

    public Task<bool> RemoveAsync(string root, string name, Guid projectId, string source, CancellationToken ct = default) => Task.Run(async () =>
    {
        if (ProblemOfText(root, name, out string clean) is { } wrong)
        {
            throw new DeployException(wrong);
        }

        string target = Path.Combine(clean, name);
        try
        {
            Reach(clean, ct);
            if (!Directory.Exists(target))
            {
                return false;
            }

            PublishWork work = PublishWork.Start(name);
            try
            {
                using (await PublishMark.LockAsync(clean, LockLimit, ct).ConfigureAwait(false))
                {
                    PublishMark mark = PublishMark.Read(clean);
                    RemoveLeft(clean, mark);
                    if (WhyNotRemoved(clean, name, projectId, source, mark, ct) is { } why)
                    {
                        throw new DeployException(why);
                    }

                    // Aside first, in one step: a folder in use stays whole, and after a crash it goes back.
                    FilledFolder? filled = mark.Find(name);
                    mark.Works.Add(work);
                    mark.Write(clean);
                    try
                    {
                        await MoveAsync(target, work.OldIn(clean), ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new DeployException($"{target} could not be deleted. {WhoHolds(target, filled, ex)}", ex);
                    }

                    mark.Set(name, null);
                    mark.Works[^1] = work with { Done = true };
                    mark.Write(clean);
                }
            }
            finally
            {
                work.End();
                await CleanAsync(clean).ConfigureAwait(false);
            }

            return !Directory.Exists(work.OldIn(clean)) ? true
                : throw new DeployException($"It is not in {target} any more, but some of its files are still in {work.OldIn(clean)}. The next publish deletes them.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"{target} could not be deleted: {ex.Message}", ex);
        }
    }, ct);

    /// <summary>The folder is there. An empty one that Maswadda did not make is the user's too.</summary>
    private string? WhyNotRemoved(string clean, string name, Guid projectId, string source, PublishMark mark, CancellationToken ct)
    {
        string target = Path.Combine(clean, name);
        return PublishPlaces.ProblemOfPlace(clean, target, options.DataDirectory, source)
            ?? (mark.Find(name) is not { } filled ? Directory.EnumerateFileSystemEntries(target).Any() ? $"{target} has files that Maswadda did not put there." : $"{target} was not made by Maswadda."
                : filled.ProjectId != projectId ? $"{target} holds the files of another project."
                : ChangedIn(target, filled, ct) is { } changed ? $"“{changed}” in {target} was changed or added after the last publish."
                : null);
    }

    private string Checked(string root, string name, Guid projectId, string source, CancellationToken ct) =>
        ProblemOf(root, name, projectId, source, out string clean, ct) is { } problem ? throw new DeployException(problem) : clean;

    private string? ProblemOf(string root, string name, Guid projectId, string source, out string clean, CancellationToken ct)
    {
        if (ProblemOfText(root, name, out clean) is { } wrong)
        {
            return wrong;
        }

        Reach(clean, ct);
        string target = Path.Combine(clean, name);
        for (string? at = target; at is not null; at = Path.GetDirectoryName(at))
        {
            if (File.Exists(at))
            {
                return $"{at} is a file, not a folder. Choose another folder or name.";
            }
        }

        if (PublishPlaces.ProblemOfPlace(clean, target, options.DataDirectory, source) is { } place)
        {
            return place;
        }

        if (!Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any())
        {
            return null;
        }

        return PublishMark.Read(clean).Find(name) is not { } filled ? $"{target} has files that Maswadda did not put there. Empty the folder, or choose another name."
            : filled.ProjectId != projectId ? $"{target} holds the files of another project. Choose another name."
            : ChangedIn(target, filled, ct) is { } changed ? $"“{changed}” in {target} was changed or added after the last publish, and replacing the folder would delete it. Move that file somewhere else, then publish again."
            : null;
    }

    private static string? ProblemOfText(string root, string name, out string clean) =>
        PublishPlaces.ProblemOfRoot(root, out clean) ?? PublishPlaces.ProblemOfName(name)
        ?? (name.StartsWith(PublishMark.Prefix, StringComparison.OrdinalIgnoreCase) ? $"“{name}” is a name that Maswadda uses itself. Choose another one." : null);

    /// <summary>Windows can wait very long for a computer that does not answer.</summary>
    private void Reach(string root, CancellationToken ct)
    {
        string start = Path.GetPathRoot(root)!;
        Task<bool> look = Task.Factory.StartNew(() => IsThere(start), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (!look.Wait((int)ReachLimit.TotalMilliseconds, ct) || !look.Result)
        {
            throw new DeployException($"{start} can't be reached. Check that it is connected and that you may open it.");
        }
    }

    /// <summary>Everything in the folder, through no link. A link counts as a file that nobody published.</summary>
    private static List<PublishedFile> Walk(string folder, Action<FileSystemInfo> onLink, CancellationToken ct)
    {
        List<PublishedFile> all = [];
        Add(new DirectoryInfo(folder));
        return all;

        void Add(DirectoryInfo at)
        {
            foreach (FileSystemInfo entry in at.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    onLink(entry);
                }
                else if (entry is DirectoryInfo inner)
                {
                    Add(inner);
                }
                else
                {
                    all.Add(new PublishedFile(Path.GetRelativePath(folder, entry.FullName), ((FileInfo)entry).Length, entry.LastWriteTimeUtc.Ticks));
                }
            }
        }
    }

    private static List<PublishedFile> FilesOf(string from, CancellationToken ct)
    {
        if (!Directory.Exists(from))
        {
            throw new DeployException("The files of this version are not there any more. Publish it again.");
        }

        List<PublishedFile> files = Walk(from, link => throw new DeployException($"“{link.Name}” is a link to another place. A version may hold only files of its own."), ct);
        return files.Count > 0 ? files : throw new DeployException("This version has no files. Publish it again.");
    }

    /// <summary>The first file that is not as Maswadda put it there, or null. A file that is gone is no loss.</summary>
    private static string? ChangedIn(string folder, FilledFolder filled, CancellationToken ct)
    {
        string? link = null;
        List<PublishedFile> now = Walk(folder, l => link ??= Path.GetRelativePath(folder, l.FullName), ct);
        if (link is not null)
        {
            return link;
        }

        string? changed = null;
        foreach (List<PublishedFile> version in filled.Versions)
        {
            HashSet<PublishedFile> known = [.. version];
            if (now.Find(f => !known.Contains(f)) is not { } other)
            {
                return null;
            }

            changed ??= other.Path;
        }

        return changed ?? now.FirstOrDefault()?.Path;
    }

    private static async Task CopyAsync(string from, string to, List<PublishedFile> files, long total, string target, IProgress<string>? steps, CancellationToken ct)
    {
        const int parts = 40;
        long done = 0, said = 0;
        var buffer = new byte[256 * 1024];
        Say();
        foreach (PublishedFile file in files)
        {
            ct.ThrowIfCancellationRequested();
            string path = Path.Combine(to, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var source = new FileStream(Path.Combine(from, file.Path), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                for (int read; (read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
                {
                    await copy.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    if (done * parts / Math.Max(1, total) > said)
                    {
                        said = done * parts / Math.Max(1, total);
                        Say();
                    }
                }
            }

            // Browsers keep files by their time.
            File.SetLastWriteTimeUtc(path, new DateTime(file.Written, DateTimeKind.Utc));
        }

        void Say() => steps?.Report($"Copying to {target}, {Megabytes(done)} of {Megabytes(total)} MB");
    }

    /// <summary>From the first rename on it can't be cancelled: it goes on to the new files, or back to the old ones.</summary>
    private async Task SwapAsync(string root, string name, Guid projectId, PublishWork work, List<PublishedFile> files, CancellationToken ct)
    {
        string target = Path.Combine(root, name), made = work.NewIn(root), aside = work.OldIn(root);
        bool hadOld = Directory.Exists(target);
        PublishMark mark = PublishMark.Read(root);
        FilledFolder? before = hadOld ? mark.Find(name) : null;
        mark.Set(name, new FilledFolder(name, projectId, [files, .. before?.Versions ?? []]));
        mark.Write(root);
        bool isAside = false;
        try
        {
            if (hadOld)
            {
                await MoveAsync(target, aside, ct).ConfigureAwait(false);
                isAside = true;
            }

            ct.ThrowIfCancellationRequested();
            await MoveAsync(made, target, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            string kept = Kept(hadOld);
            if (isAside)
            {
                try
                {
                    await MoveAsync(aside, target, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    // The next publish or rename brings them back.
                    throw new DeployException($"The files could not be put into {target}, and the old ones could not go back: {back.Message} They are in {aside}. The new version is on the card.", ex);
                }
            }

            mark.Set(name, before);
            TryWrite(root, mark);
            if (ex is IOException or UnauthorizedAccessException)
            {
                throw new DeployException($"{target} could not be replaced. {(hadOld && !isAside ? WhoHolds(target, before, ex) : ex.Message)} {kept}", ex);
            }

            throw;
        }

        mark.Set(name, new FilledFolder(name, projectId, [files]));
        if (mark.Works.FindIndex(w => w.Id == work.Id) is >= 0 and int at)
        {
            mark.Works[at] = work with { Done = true };
        }

        TryWrite(root, mark);
    }

    /// <summary>A virus scanner can hold new files for a moment.</summary>
    private async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (int tries = 1; ; tries++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < MoveTries && Directory.Exists(from))
            {
                await Task.Delay(100 * tries, ct).ConfigureAwait(false);
            }
        }
    }

    private static string WhoHolds(string folder, FilledFolder? filled, Exception why)
    {
        foreach (PublishedFile file in filled?.Versions.SelectMany(v => v) ?? [])
        {
            // The list is only text from a file: nothing outside the folder is opened for it.
            string path = Path.GetFullPath(Path.Combine(folder, file.Path));
            if (!path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                using var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                // Not there any more, or not ours to read.
            }
            catch (IOException)
            {
                return $"Another program uses “{file.Path}”. Stop the app or website that runs from the folder, then try again.";
            }
        }

        return $"Another program may have the folder open: {why.Message}";
    }

    private static string Kept(bool hadOld) => hadOld ? "The old files are still there, and the new version is on the card." : "The version is on the card.";

    private static long Megabytes(long bytes) => (bytes + Megabyte - 1) / Megabyte;

    private static async Task CleanAsync(string root)
    {
        try
        {
            using (await PublishMark.LockAsync(root, LockLimit, CancellationToken.None).ConfigureAwait(false))
            {
                PublishMark mark = PublishMark.Read(root);
                RemoveLeft(root, mark);
                mark.Write(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeployException)
        {
            // The next publish does it.
        }
    }

    /// <summary>Ends what nobody works on any more: old files go back when the new ones never came, everything else is deleted.</summary>
    private static void RemoveLeft(string root, PublishMark mark)
    {
        foreach (PublishWork work in mark.Works.Where(w => w.IsLeft()).ToList())
        {
            string old = work.OldIn(root), target = Path.Combine(root, work.Name);
            try
            {
                if (!work.Done && Directory.Exists(old) && !PublishPlaces.IsLink(old) && !Path.Exists(target))
                {
                    Directory.Move(old, target);
                }

                Delete(old);
                Delete(work.NewIn(root));
                mark.Works.Remove(work);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use; the next publish tries again.
            }
        }
    }

    /// <summary>Links are removed, never followed; .NET's own delete does the same.</summary>
    private static void Delete(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        if (!PublishPlaces.IsLink(folder))
        {
            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => f.IsReadOnly))
            {
                file.IsReadOnly = false;
            }
        }

        Directory.Delete(folder, recursive: true);
    }

    /// <summary>For after the renames: the list on the disk already knows both the old and the new files.</summary>
    private static void TryWrite(string root, PublishMark mark)
    {
        try
        {
            mark.Write(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then the next check compares with both.
        }
    }
}
