using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Security;
using Maswadda.Application.Services;
using Maswadda.Application.Validation;

namespace Maswadda.App.Elements;

/// <summary>One file or folder as its folder lists it: never its content.</summary>
public sealed record FolderEntry(string Name, bool IsFolder, FileAttributes Attributes, long Size, DateTime ChangedUtc)
{
    /// <summary>A link to another folder. A cloud folder has the same attribute, but is none.</summary>
    public bool IsLink { get; init; }
}

/// <summary>What a folder holds, folders first, by name; or what is wrong with it.</summary>
/// <param name="Hidden">How many entries were left out.</param>
/// <param name="IsCut">There are more than <see cref="FolderDisk.MaxEntries"/>.</param>
/// <param name="IsMissing">The folder is not there.</param>
public sealed record FolderListing(IReadOnlyList<FolderEntry> Entries, int Hidden = 0, bool IsCut = false, string? Problem = null, bool IsMissing = false)
{
    public static FolderListing Wrong(string problem, bool isMissing = false) => new([], Problem: problem, IsMissing: isMissing);
}

/// <summary>
/// What the folder view, and a Code card made from one of its files, ask of the disk. Every call can take as long as a network drive that does not answer, so it goes
/// through <see cref="FolderDisk.RunAsync"/>, never on the window's thread. Nothing here deletes, renames, moves or runs.
/// </summary>
public interface IFolderDisk
{
    FolderListing Read(string path, bool showHidden, CancellationToken ct);

    bool FolderExists(string path);

    TextFileRead ReadText(string path, long maxBytes, CancellationToken ct);

    /// <summary>Writes a file that was opened in a card: see <see cref="TextFile.Write"/>.</summary>
    TextFileSave WriteText(string path, string text, TextFileFormat format, bool replace);
}

/// <summary>The real disk.</summary>
public sealed class FolderDisk : IFolderDisk
{
    public const int MaxEntries = 100_000;

    public static readonly FolderDisk Instance = new();

    private static readonly StringComparer ByName = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    /// <summary>How long a disk may take before the card says that it does not answer.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Does the work on a thread of its own, so one that hangs keeps no other work waiting. Wait for it with a limit.</summary>
    public static Task<T> RunAsync<T>(Func<T> work)
    {
        Task<T> task = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = task.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    public bool FolderExists(string path) => Directory.Exists(path);

    public TextFileRead ReadText(string path, long maxBytes, CancellationToken ct) => TextFile.Read(path, maxBytes, ct);

    public TextFileSave WriteText(string path, string text, TextFileFormat format, bool replace) => TextFile.Write(path, text, format, replace);

    public FolderListing Read(string path, bool showHidden, CancellationToken ct)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                return FolderListing.Wrong("This is not the full path of a folder.", isMissing: true);
            }

            var folder = new DirectoryInfo(path);
            if (!folder.Exists)
            {
                string? drive = Path.GetPathRoot(path);
                return FolderListing.Wrong(drive is not null && !Directory.Exists(drive) ? $"{drive.TrimEnd('\\')} is not connected." : "This folder is not there: it was moved, renamed or deleted.", isMissing: true);
            }

            if (folder.LinkTarget is not null && folder.ResolveLinkTarget(returnFinalTarget: true) is { } target && IsSameOrAbove(target.FullName, path))
            {
                return FolderListing.Wrong("A link back to a folder above it.");
            }

            var entries = new List<FolderEntry>();
            int hidden = 0;
            foreach (FolderEntry entry in new FileSystemEnumerable<FolderEntry>(
                         path, static (ref FileSystemEntry e) => new FolderEntry(e.FileName.ToString(), e.IsDirectory, e.Attributes, e.Length, e.LastWriteTimeUtc.UtcDateTime), Everything))
            {
                ct.ThrowIfCancellationRequested();
                if (!showHidden && IsNoise(entry))
                {
                    hidden++;
                }
                else if (entries.Count == MaxEntries)
                {
                    return new FolderListing(Sorted(entries), hidden, IsCut: true);
                }
                else
                {
                    entries.Add(entry.IsFolder && (entry.Attributes & FileAttributes.ReparsePoint) != 0 ? entry with { IsLink = IsLink(Path.Combine(path, entry.Name)) } : entry);
                }
            }

            ct.ThrowIfCancellationRequested();
            return new FolderListing(Sorted(entries), hidden);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return FolderListing.Wrong("You have no access to this folder.");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return FolderListing.Wrong("Windows can't read this folder now.");
        }
    }

    /// <summary>What usually is in the way: hidden and system entries, build output, packages and tool folders.</summary>
    public static bool IsNoise(FolderEntry entry) =>
        (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || (entry.IsFolder && ProjectDetector.IgnoredDirectoryNames.Contains(entry.Name));

    private static List<FolderEntry> Sorted(List<FolderEntry> entries) =>
        [.. entries.OrderBy(e => !e.IsFolder).ThenBy(e => e.Name, ByName).ThenBy(e => e.Name, StringComparer.Ordinal)];

    private static bool IsLink(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsSameOrAbove(string folder, string path)
    {
        string above = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return path.Equals(above, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.EndsInDirectorySeparator(above) ? above : above + '\\', StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Says when one of the folders in <see cref="Shown"/> changed: once after the changes settle, and with a pause between two
/// reports however long they go on. One watcher for the whole tree, as one per folder would keep the user from renaming them.
/// </summary>
internal sealed class FolderWatcher : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly Action _changed;
    private readonly Timer _timer;
    private FileSystemWatcher? _watcher;
    private DateTime _nextUtc;
    private bool _isDue;
    private bool _isDisposed;

    /// <param name="changed">Called on another thread.</param>
    public FolderWatcher(string folder, Action changed)
    {
        _changed = changed;
        _timer = new Timer(_ => Report());
        _ = FolderDisk.RunAsync(() => Start(folder));
    }

    /// <summary>The full paths of the folders whose content is shown. Replaced as a whole.</summary>
    public volatile HashSet<string> Shown = [];

    public void Dispose()
    {
        lock (_gate)
        {
            _isDisposed = true;
        }

        _timer.Dispose();
        if (_watcher is { } watcher)
        {
            _ = FolderDisk.RunAsync(() => { watcher.Dispose(); return true; });
        }
    }

    private bool Start(string folder)
    {
        FileSystemWatcher watcher;
        try
        {
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Changed += (_, e) => Seen(e.FullPath);
            watcher.Created += (_, e) => Seen(e.FullPath);
            watcher.Deleted += (_, e) => Seen(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                Seen(e.OldFullPath);
                Seen(e.FullPath);
            };
            watcher.Error += (_, _) => Queue(); // too many changes to name them, or the folder is gone
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false; // some network drives can't be watched: Refresh still works
        }

        lock (_gate)
        {
            if (!_isDisposed)
            {
                _watcher = watcher;
                Queue(); // what changed since the folder was read, before anybody watched, is only seen by reading it again
                return true;
            }
        }

        watcher.Dispose();
        return false;
    }

    private void Seen(string path)
    {
        if (Path.GetDirectoryName(path) is { } folder && Shown.Contains(folder))
        {
            Queue();
        }
    }

    private void Queue()
    {
        lock (_gate)
        {
            if (_isDisposed || _isDue)
            {
                return;
            }

            _isDue = true;
            DateTime now = DateTime.UtcNow;
            _timer.Change(_nextUtc > now + Settle ? _nextUtc - now : Settle, Timeout.InfiniteTimeSpan);
        }
    }

    private void Report()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDue = false;
            _nextUtc = DateTime.UtcNow + Pause;
        }

        _changed();
    }
}
