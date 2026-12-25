namespace Maswadda.Application.Git;

/// <summary>
/// Says when a repository may look different: its files changed, or git changed the index, HEAD or a branch. Changes are
/// gathered: one report after they settle, or every few seconds while they go on. Nothing is polled.
/// </summary>
public sealed class GitFolderWatcher : IDisposable
{
    private static readonly HashSet<string> NoisyFolders = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", ".vs", ".idea", "__pycache__" };

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly object _gate = new();
    private readonly Action<bool> _changed;
    private readonly TimeSpan _settle;
    private readonly TimeSpan _longest;
    private readonly Timer _timer;
    private DateTime? _firstUtc;
    private DateTime _nextUtc = DateTime.MinValue;
    private bool _historyChanged;
    private bool _disposed;

    /// <param name="changed">Called on another thread; true when the history or the current branch may have changed.</param>
    public GitFolderWatcher(GitLocation location, Action<bool> changed, TimeSpan? settle = null, TimeSpan? longest = null)
    {
        ArgumentNullException.ThrowIfNull(location);
        _changed = changed;
        _settle = settle ?? TimeSpan.FromMilliseconds(700);
        _longest = longest ?? TimeSpan.FromSeconds(5);
        _timer = new Timer(_ => Report());
        Watch(location.Root, inGitFolder: false);
        foreach (string folder in new[] { location.GitFolder, location.CommonFolder }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!IsInside(folder, location.Root))
            {
                Watch(folder, inGitFolder: true); // a linked worktree keeps its index with the main repository
            }
        }
    }

    /// <summary>What a changed path means: null for nothing, false for the files, true for the history too.</summary>
    /// <param name="path">From the watched folder.</param>
    public static bool? Meaning(string path, bool inGitFolder)
    {
        ArgumentNullException.ThrowIfNull(path);
        string[] parts = path.Split('/', '\\');
        if (!inGitFolder && !parts[0].Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            return parts.Any(p => NoisyFolders.Contains(p) || p.Equals(".git", StringComparison.OrdinalIgnoreCase)) ? null : false;
        }

        string[] inside = inGitFolder ? parts : parts[1..];
        if (inside.Length == 0 || inside[^1].EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return inside[0] switch
        {
            "index" => false,
            "HEAD" or "packed-refs" or "refs" or "MERGE_HEAD" or "CHERRY_PICK_HEAD" or "REVERT_HEAD" or "rebase-merge" or "rebase-apply" => true,
            _ => null
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _timer.Dispose();
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.Dispose();
        }
    }

    private static bool IsInside(string folder, string root) =>
        folder.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void Watch(string folder, bool inGitFolder)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            void Seen(string? name) => Queue(name is null ? null : Meaning(name, inGitFolder));
            watcher.Changed += (_, e) =>
            {
                if (!Directory.Exists(e.FullPath)) // a folder "changes" with each file in it, which is reported too
                {
                    Seen(e.Name);
                }
            };
            watcher.Created += (_, e) => Seen(e.Name);
            watcher.Deleted += (_, e) => Seen(e.Name);
            watcher.Renamed += (_, e) =>
            {
                Seen(e.OldName);
                Seen(e.Name);
            };
            watcher.Error += (_, _) => Queue(true); // too many changes to name them
            _watchers.Add(watcher);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // A folder that cannot be watched (some network drives): Refresh still works.
        }
    }

    private void Queue(bool? historyChanged)
    {
        if (historyChanged is not { } history)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _historyChanged |= history;
            DateTime now = DateTime.UtcNow;
            _firstUtc ??= now;
            DateTime due = Min(now + _settle, _firstUtc.Value + _longest);
            due = due < _nextUtc ? _nextUtc : due;
            _timer.Change(due > now ? due - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private void Report()
    {
        bool history;
        lock (_gate)
        {
            if (_disposed || _firstUtc is null)
            {
                return;
            }

            history = _historyChanged;
            _historyChanged = false;
            _firstUtc = null;
            _nextUtc = DateTime.UtcNow + (_settle * 3); // a build that runs for minutes must not start git every second
        }

        _changed(history);
    }
}
