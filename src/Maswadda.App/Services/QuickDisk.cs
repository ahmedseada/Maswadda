using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace Maswadda.App.Services;

/// <summary>
/// "Is this file there?" for properties and drawing, which cannot await. A disk of this computer answers in well under a
/// millisecond; a network drive that is gone, or a disk that is waking up, takes up to half a minute. So the window waits at
/// most <see cref="Patience"/> (<see cref="LocalPatience"/> for a drive of this computer), once per drive, then takes the last known answer and hears the real one later.
/// Commands do not use this: they await <see cref="FileExistsAsync"/>.
/// </summary>
public static class QuickDisk
{
    /// <summary>The longest wait of the window for a network drive.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(30);

    /// <summary>
    /// The longest wait for a drive of this computer. It answers at once unless it is waking up; more patience, because on a busy
    /// computer even that takes a while, and a guess would be wrong.
    /// </summary>
    public static readonly TimeSpan LocalPatience = TimeSpan.FromMilliseconds(200);

    private static readonly ConcurrentDictionary<string, SlowDrive> s_slow = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> s_known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Stands in for the disk in tests; null for a path that it does not know.</summary>
    public static Func<string, bool?>? StandIn { get; set; }

    /// <summary>
    /// Takes the place of <see cref="Patience"/> and <see cref="LocalPatience"/> in tests that are not about slow drives: a guess
    /// after some milliseconds would make their result depend on how busy the computer is. Never set in the app.
    /// </summary>
    public static TimeSpan? PatienceOfTests { get; set; }

    /// <summary>
    /// The answer, or when the drive is slow the last known one (a file that was never looked at counts as there, so nobody is
    /// told that it is missing). <paramref name="corrected"/> then runs on another thread if the real answer is different.
    /// </summary>
    public static bool FileExists(string? path, Action? corrected = null) => Look(path, isFolder: false, corrected);

    /// <summary><see cref="FileExists"/> for folders.</summary>
    public static bool FolderExists(string? path, Action? corrected = null) => Look(path, isFolder: true, corrected);

    /// <summary>
    /// Runs work that is quick on a disk of this computer, on another thread, and gives it <see cref="Patience"/>. True when it is
    /// done; else it goes on in the background. It handles its own errors.
    /// </summary>
    public static bool RunQuickly(Action work) => TryQuickly(() =>
    {
        work();
        return true;
    }, Patience, out _);

    public static Task<bool> FileExistsAsync(string? path) => AskAsync(path, isFolder: false);

    public static Task<bool> FolderExistsAsync(string? path) => AskAsync(path, isFolder: true);

    private static Task<bool> AskAsync(string? path, bool isFolder) =>
        string.IsNullOrWhiteSpace(path) ? Task.FromResult(false) : Task.Run(() => Ask(path, isFolder));

    private static bool Ask(string path, bool isFolder) =>
        StandIn?.Invoke(path) ?? (isFolder ? Directory.Exists(path) : File.Exists(path)); // both answer false instead of throwing

    private static bool Look(string? path, bool isFolder, Action? corrected)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string root = Path.GetPathRoot(path) ?? string.Empty;
        bool isLocal = IsLocal(root);
        Task<bool>? asked = null;
        if (!s_slow.TryGetValue(root, out SlowDrive? drive) || !drive.IsSlow)
        {
            if (TryQuickly(() => Ask(path, isFolder), isLocal ? LocalPatience : Patience, out asked))
            {
                return s_known[path] = asked.Result;
            }

            drive = s_slow.GetOrAdd(root, _ => new SlowDrive { StaysSlowMs = isLocal ? 0 : StaysSlowMs });
        }

        bool answer = s_known.GetValueOrDefault(path, true);
        lock (drive)
        {
            if (drive.Waiting.TryGetValue(path, out List<Action>? listeners))
            {
                if (corrected is not null && listeners.Count < MaxListeners)
                {
                    listeners.Add(corrected);
                }

                return answer;
            }

            drive.Waiting[path] = corrected is null ? [] : [corrected];
            drive.Last = AnswerAsync(drive, drive.Last, path, asked, isFolder, answer);
        }

        return answer;
    }

    // One question at a time, so a drive that is gone holds one thread and not one for each card.
    private static async Task AnswerAsync(SlowDrive drive, Task before, string path, Task<bool>? asked, bool isFolder, bool answer)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        bool real = asked is null ? Ask(path, isFolder) : await asked.ConfigureAwait(false);
        s_known[path] = real;
        List<Action> tell;
        lock (drive)
        {
            tell = drive.Waiting.Remove(path, out List<Action>? listeners) ? listeners : [];
            drive.SlowUntil = Environment.TickCount64 + drive.StaysSlowMs; // a disk of this computer is awake now
        }

        if (real != answer)
        {
            tell.ForEach(t => t());
        }
    }

    // Windows knows the kind of a drive without asking the drive.
    private static bool IsLocal(string root) => root is [_, ':', ..] && GetDriveType(root) != DriveRemote;

    private const uint DriveRemote = 4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
    private static extern uint GetDriveType(string root);

    /// <summary>Runs work on a thread that is free; when it takes too long, it goes on there and the next question gets another.</summary>
    private static bool TryQuickly<T>(Func<T> work, TimeSpan patience, out Task<T> asked)
    {
        asked = new Task<T>(work);
        (s_free.TryTake(out Lane? lane) ? lane : new Lane()).Work.Add(asked);
        return asked.Wait(PatienceOfTests ?? patience);
    }

    // Threads of its own, so an answer never waits for a free thread of a busy app.
    private static readonly ConcurrentBag<Lane> s_free = [];

    private sealed class Lane
    {
        public Lane() => new Thread(() =>
        {
            while (true)
            {
                Work.Take().RunSynchronously(TaskScheduler.Default);
                s_free.Add(this);
            }
        }) { IsBackground = true, Name = "Quick disk questions" }.Start();

        public BlockingCollection<Task> Work { get; } = [];
    }

    private const int MaxListeners = 64;
    private const int StaysSlowMs = 10_000;

    private sealed class SlowDrive
    {
        public Dictionary<string, List<Action>> Waiting { get; } = new(StringComparer.OrdinalIgnoreCase);

        public required int StaysSlowMs { get; init; }

        public Task Last { get; set; } = Task.CompletedTask;

        public long SlowUntil { get; set; } = long.MaxValue;

        public bool IsSlow
        {
            get
            {
                lock (this)
                {
                    return Waiting.Count > 0 || Environment.TickCount64 < SlowUntil;
                }
            }
        }
    }
}
