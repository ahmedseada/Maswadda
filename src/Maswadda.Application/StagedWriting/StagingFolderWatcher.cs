namespace Maswadda.Application.StagedWriting;

/// <summary>
/// Watches a staging copy while the user's Claude Code session works in it and reports (debounced) which files
/// changed, so the diff can be refreshed. Started and stopped by the user; git internals, <c>.maswadda/</c> and build
/// output are ignored.
/// </summary>
public sealed class StagingFolderWatcher : IDisposable
{
    private static readonly HashSet<string> IgnoredSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".maswadda", ".vs", ".idea", "bin", "obj", "node_modules", "__pycache__", "TestResults"
    };

    private readonly string _folder;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private bool _overflowed;
    private bool _disposed;

    public StagingFolderWatcher(string folder, TimeSpan? debounce = null)
    {
        _folder = Path.GetFullPath(folder);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(700);
    }

    /// <summary>Raised on a thread-pool thread after changes settle: the changed relative paths (empty when too many changed to list).</summary>
    public event EventHandler<IReadOnlyCollection<string>>? Changed;

    public bool IsRunning => _watcher is not null;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_watcher is not null)
        {
            return;
        }

        var watcher = new FileSystemWatcher(_folder)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        watcher.Changed += OnFileEvent;
        watcher.Created += OnFileEvent;
        watcher.Deleted += OnFileEvent;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        watcher.EnableRaisingEvents = true;
        _watcher = watcher;
    }

    public void Stop()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
        {
            watcher = _watcher;
            _watcher = null;
            _timer?.Dispose();
            _timer = null;
            _pending.Clear();
            _overflowed = false;
        }

        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnFileEvent;
            watcher.Created -= OnFileEvent;
            watcher.Deleted -= OnFileEvent;
            watcher.Renamed -= OnRenamed;
            watcher.Error -= OnError;
            watcher.Dispose();
        }
    }

    /// <summary>True for paths the watcher ignores (git internals, Maswadda's bundle folder, build output).</summary>
    public static bool IsIgnored(string relativePath) =>
        relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Any(IgnoredSegments.Contains)
        || relativePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private void OnFileEvent(object sender, FileSystemEventArgs e) => Queue(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        Queue(e.OldFullPath);
        Queue(e.FullPath);
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        lock (_gate)
        {
            _overflowed = true;
            Arm();
        }
    }

    private void Queue(string fullPath)
    {
        string relative = Path.GetRelativePath(_folder, fullPath).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal) || IsIgnored(relative))
        {
            return;
        }

        lock (_gate)
        {
            if (_watcher is null)
            {
                return;
            }

            _pending.Add(relative);
            Arm();
        }
    }

    private void Arm()
    {
        if (_timer is null)
        {
            _timer = new Timer(_ => Flush(), null, _debounce, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        string[] paths;
        lock (_gate)
        {
            if (_watcher is null)
            {
                return;
            }

            paths = _overflowed ? [] : [.. _pending];
            _pending.Clear();
            _overflowed = false;
        }

        Changed?.Invoke(this, paths);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
