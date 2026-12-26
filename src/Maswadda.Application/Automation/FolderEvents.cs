using System.IO.Enumeration;

namespace Maswadda.Application.Automation;

/// <summary>Files that are ready, as one event.</summary>
/// <param name="Names">The first of them.</param>
/// <param name="FirstSign"><see cref="Environment.TickCount64"/> of the first sign of any of them.</param>
public sealed record FilesReady(IReadOnlyList<string> Names, int Count, long FirstSign);

/// <param name="Look">How often waiting files are looked at. Nothing is looked at while no file waits.</param>
/// <param name="Gather">Files that become ready one after another are one event, for at most this long.</param>
/// <param name="GiveUp">A file that stays locked this long without changing counts as ready.</param>
/// <param name="Retry">How often a folder that cannot be reached is tried again.</param>
public sealed record FolderEventTiming(TimeSpan Look, TimeSpan Gather, TimeSpan GiveUp, TimeSpan Retry)
{
    public static FolderEventTiming Default { get; } = new(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
}

/// <summary>
/// Says when files in one folder (not in its subfolders) are new or changed, once they are fully written: their size stays the
/// same and nobody writes to them any more. It reads names, sizes and times, never what is in a file. Windows tells it; it
/// polls only while a file is still being written, or while the folder cannot be reached. Everything runs in the background.
/// </summary>
public sealed class FolderEvents : IDisposable
{
    public const int MaxNames = 20;
    private const int MaxWaiting = 10_000;
    private const int MaxKnown = 50_000;

    /// <summary>A program that saves by delete and rename brings the name back within this time: that is a change, not a new file.</summary>
    private const long SameFileMs = 5_000;

    private static readonly string[] UnfinishedEndings = [".tmp", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".filepart"];

    private readonly string _folder;
    private readonly string[] _patterns;
    private readonly bool _wantsNew;
    private readonly Action<FilesReady> _ready;
    private readonly Action<string?> _problem;
    private readonly FolderEventTiming _timing;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Dictionary<string, long?> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Waiting> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _names = [];
    private FileSystemWatcher? _watcher;
    private int _count;
    private int _uncounted;
    private long _firstSign;
    private long _firstReady;
    private bool _lostSome;
    private bool _broken;
    private bool _hasNews;
    private bool _disposed;
    private int _working;

    /// <param name="filter">Patterns such as "*.pdf; *.docx"; empty for every file.</param>
    /// <param name="wantsNew">New files; false for changed ones.</param>
    /// <param name="problem">Says why the folder cannot be watched now, and null when it can again.</param>
    public FolderEvents(string folder, string filter, bool wantsNew, Action<FilesReady> ready, Action<string?> problem, FolderEventTiming? timing = null)
    {
        _folder = folder;
        _patterns = Patterns(filter);
        _wantsNew = wantsNew;
        _ready = ready;
        _problem = problem;
        _timing = timing ?? FolderEventTiming.Default;
        _timer = new Timer(_ => Work());
        _broken = true; // not open yet
        _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>"pdf" and ".pdf" mean "*.pdf"; a word without a star is looked for anywhere in the name.</summary>
    public static string[] Patterns(string filter) =>
        [.. (filter ?? string.Empty).Split([';', ',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Contains('*') || p.Contains('?') ? p : p.StartsWith('.') ? "*" + p : p.Contains('.') ? p : p.Length <= 4 ? "*." + p : $"*{p}*")];

    public static bool Matches(string name, IReadOnlyList<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        return !IsUnfinished(name) && (patterns.Count == 0 || patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, name)));
    }

    public void Dispose()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
        {
            _disposed = true;
            watcher = _watcher;
            _watcher = null;
            _waiting.Clear();
            _known.Clear();
        }

        _timer.Dispose();
        watcher?.Dispose();
    }

    /// <summary>What a browser, a copy or an editor writes before the real file is there.</summary>
    private static bool IsUnfinished(string name) =>
        name.StartsWith("~", StringComparison.Ordinal) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
        || UnfinishedEndings.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private void Seen(string? name)
    {
        if (string.IsNullOrEmpty(name) || !Matches(name, _patterns))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _hasNews = true;
            if (_waiting.TryGetValue(name, out Waiting? waiting))
            {
                waiting.Changed = true;
            }
            else
            {
                Wait(name);
            }

            Schedule();
        }
    }

    /// <summary>Inside the lock.</summary>
    private void Wait(string name)
    {
        long now = Environment.TickCount64;
        bool isNew = _known.TryGetValue(name, out long? gone) ? gone is { } at && now - at > SameFileMs : true;
        if (_waiting.Count >= MaxWaiting)
        {
            _uncounted++;
            return;
        }

        _waiting[name] = new Waiting(now, isNew);
    }

    private void Gone(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        lock (_gate)
        {
            _waiting.Remove(name);
            if (_known.ContainsKey(name))
            {
                _known[name] = Environment.TickCount64;
            }
        }
    }

    private void Failed(Exception error)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _hasNews = true;
            if (error is InternalBufferOverflowException)
            {
                _lostSome = true; // too many at once: the folder is read instead
            }
            else
            {
                _broken = true;
            }

            Schedule();
        }
    }

    /// <summary>Inside the lock.</summary>
    private void Schedule() => _timer.Change(_timing.Look, Timeout.InfiniteTimeSpan);

    private void Work()
    {
        if (Interlocked.Exchange(ref _working, 1) == 1)
        {
            return; // the running round schedules the next one
        }

        try
        {
            bool broken;
            lock (_gate)
            {
                broken = _broken;
            }

            if (broken && !Open())
            {
                Again(_timing.Retry);
                return;
            }

            ReadWhatWasLost();
            LookAtWaiting();
            Report();
        }
        finally
        {
            Interlocked.Exchange(ref _working, 0);
        }

        lock (_gate)
        {
            if (!_disposed && (_waiting.Count > 0 || _count > 0 || _lostSome || _broken))
            {
                Schedule();
            }
        }
    }

    private void Again(TimeSpan delay)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _timer.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private bool Open()
    {
        FileSystemWatcher? old;
        lock (_gate)
        {
            old = _watcher;
            _watcher = null;
        }

        old?.Dispose();
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(_folder)
            {
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Created += (_, e) => Seen(e.Name);
            watcher.Changed += (_, e) => Seen(e.Name);
            watcher.Deleted += (_, e) => Gone(e.Name);
            watcher.Renamed += (_, e) =>
            {
                bool wasReady = e.OldName is { } oldName && Matches(oldName, _patterns);
                Gone(e.OldName);
                if (wasReady && _wantsNew && e.Name is { } name)
                {
                    lock (_gate)
                    {
                        Know(name); // another name for a file that was already there
                    }
                }
                else
                {
                    Seen(e.Name);
                }
            };
            watcher.Error += (_, e) => Failed(e.GetException());
            watcher.EnableRaisingEvents = true;

            // A folder that may be opened but not read says so here.
            List<string> names = [.. Directory.EnumerateFiles(_folder).Take(MaxKnown).Select(f => Path.GetFileName(f)!)];
            lock (_gate)
            {
                if (_disposed)
                {
                    watcher.Dispose();
                    return false;
                }

                _watcher = watcher;
                _broken = false;
                foreach (string name in names.Where(n => !_waiting.ContainsKey(n)))
                {
                    Know(name);
                }
            }

            _problem(null);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            watcher?.Dispose();
            _problem(ex is UnauthorizedAccessException or System.Security.SecurityException
                ? "Windows does not let Maswadda read this folder. It is tried again by itself."
                : "This folder can't be reached now. It is tried again by itself.");
            return false;
        }
    }

    /// <summary>Inside the lock.</summary>
    private void Know(string name)
    {
        if (_known.Count < MaxKnown || _known.ContainsKey(name))
        {
            _known[name] = null;
        }
    }

    private void ReadWhatWasLost()
    {
        lock (_gate)
        {
            if (!_lostSome || _disposed)
            {
                return;
            }

            _lostSome = false;
        }

        try
        {
            DateTime since = DateTime.UtcNow.AddSeconds(-30);
            foreach (FileInfo file in new DirectoryInfo(_folder).EnumerateFiles().Take(MaxKnown))
            {
                if (!Matches(file.Name, _patterns))
                {
                    continue;
                }

                lock (_gate)
                {
                    bool isKnown = _known.TryGetValue(file.Name, out long? gone) && gone is null;
                    if (!_disposed && !_waiting.ContainsKey(file.Name) && (_wantsNew ? !isKnown : isKnown && file.LastWriteTimeUtc >= since))
                    {
                        Wait(file.Name);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failed(ex);
        }
    }

    private void LookAtWaiting()
    {
        (string Name, Waiting File)[] waiting;
        lock (_gate)
        {
            waiting = [.. _waiting.Select(w => (w.Key, w.Value))];
        }

        foreach ((string name, Waiting file) in waiting)
        {
            bool? ready = IsReady(Path.Combine(_folder, name), file);
            if (ready == false)
            {
                continue;
            }

            lock (_gate)
            {
                if (_disposed || !_waiting.Remove(name) || ready is null)
                {
                    continue;
                }

                Know(name);
                if (file.IsNew != _wantsNew)
                {
                    continue;
                }

                if (_count == 0)
                {
                    _firstReady = Environment.TickCount64;
                    _firstSign = file.FirstSign;
                }

                _firstSign = Math.Min(_firstSign, file.FirstSign);
                _count++;
                if (_names.Count < MaxNames)
                {
                    _names.Add(name);
                }
            }
        }
    }

    /// <summary>True when it is fully written, false when not yet, null when it is no file or gone.</summary>
    private bool? IsReady(string path, Waiting file)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            (long size, DateTime written) = (info.Length, info.LastWriteTimeUtc);
            bool isStill = file.IsLookedAt && !file.Changed && size == file.Size && written == file.Written;
            (file.Size, file.Written, file.IsLookedAt, file.Changed) = (size, written, true, false);
            if (!isStill)
            {
                file.StillSince = Environment.TickCount64;
                return false;
            }

            // Fails while a program still has the file open for writing. Nothing is read.
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1))
            {
                return true;
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // there, but not for us to open
        }
        catch (IOException)
        {
            return Environment.TickCount64 - file.StillSince >= _timing.GiveUp.TotalMilliseconds;
        }
    }

    private void Report()
    {
        FilesReady? ready = null;
        lock (_gate)
        {
            bool hasNews = _hasNews;
            _hasNews = false;
            if (_disposed || _count == 0)
            {
                return;
            }

            bool isOver = _waiting.Count == 0 && !hasNews && !_lostSome;
            if (isOver || Environment.TickCount64 - _firstReady >= _timing.Gather.TotalMilliseconds)
            {
                ready = new FilesReady([.. _names], _count + (isOver ? _uncounted : 0), _firstSign);
                _names.Clear();
                _count = 0;
                _uncounted = 0;
            }
        }

        if (ready is not null)
        {
            _ready(ready);
        }
    }

    private sealed class Waiting(long firstSign, bool isNew)
    {
        public long FirstSign => firstSign;

        public bool IsNew => isNew;

        public bool Changed { get; set; }

        public bool IsLookedAt { get; set; }

        public long Size { get; set; }

        public DateTime Written { get; set; }

        public long StillSince { get; set; }
    }
}
