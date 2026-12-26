using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;

namespace Maswadda.Application.Automation;

/// <summary>
/// Says when a repository gets a commit or is on another branch. <see cref="GitFolderWatcher"/> tells when to look; git is
/// asked only then, and nothing is fetched. Commits that arrive with a pull count too; going back to an older one does not.
/// </summary>
public sealed class ProjectEvents : IDisposable
{
    private static readonly TimeSpan DefaultRetry = TimeSpan.FromSeconds(60);

    private readonly GitRepository _git;
    private readonly string _folder;
    private readonly Action<EventKind, string, string> _seen;
    private readonly Action<string?> _problem;
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _look = new(0);
    private readonly TimeSpan _retry;
    private readonly HashSet<string> _known = [];
    private GitFolderWatcher? _watcher;
    private int _asked;

    /// <param name="seen">Gets the kind, a title and a text, on another thread.</param>
    public ProjectEvents(GitRepository git, string folder, Action<EventKind, string, string> seen, Action<string?> problem, TimeSpan? retry = null)
    {
        _git = git;
        _folder = folder;
        _seen = seen;
        _problem = problem;
        _retry = retry ?? DefaultRetry;
        _ = Task.Run(RunAsync);
    }

    public void Dispose() => _closing.Cancel();

    private async Task RunAsync()
    {
        CancellationToken ct = _closing.Token;
        GitStatus? last = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                GitResult<GitStatus> now = await _git.ReadStatusAsync(_folder, ct).ConfigureAwait(false);
                if (now.Value is not { } status)
                {
                    _watcher?.Dispose();
                    _watcher = null;
                    _problem("This project can't be read now. It is tried again by itself.");
                    await Task.Delay(_retry, ct).ConfigureAwait(false);
                    continue;
                }

                if (_watcher is null)
                {
                    _watcher = new GitFolderWatcher(status.Location, history =>
                    {
                        if (history && Interlocked.Exchange(ref _asked, 1) == 0)
                        {
                            _look.Release();
                        }
                    });
                    _problem(null);
                    if (last is null)
                    {
                        last = status;
                        _known.UnionWith((await _git.ReadLogAsync(status, 0, ct).ConfigureAwait(false)).Value?.Select(c => c.Hash) ?? []);
                    }

                    if (last.Head == status.Head && last.Branch == status.Branch)
                    {
                        // A commit made between the first look and the start of the watcher is seen here.
                        now = await _git.ReadStatusAsync(_folder, ct).ConfigureAwait(false);
                        status = now.Value ?? status;
                    }
                }

                if (last is not null)
                {
                    await CompareAsync(last, status, ct).ConfigureAwait(false);
                }

                last = status;
                await _look.WaitAsync(ct).ConfigureAwait(false);
                Interlocked.Exchange(ref _asked, 0);
            }
        }
        catch (OperationCanceledException)
        {
            // No card asks for it any more.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _problem("This project can't be watched: " + OutsideText.Clean(ex.Message, 200));
        }
        finally
        {
            _watcher?.Dispose();
        }
    }

    private async Task CompareAsync(GitStatus before, GitStatus now, CancellationToken ct)
    {
        string project = EventElementCore.FolderName(now.Location.Root);
        if (before.Branch != now.Branch)
        {
            string branch = OutsideText.Clean(now.Branch ?? $"commit {now.Head?[..Math.Min(8, now.Head.Length)]}", 100);
            _seen(EventKind.BranchChanged, $"{project} is on {branch}", branch);
            return;
        }

        if (now.Head is null || now.Head == before.Head)
        {
            return;
        }

        GitResult<IReadOnlyList<GitCommit>> log = await _git.ReadLogAsync(now, 0, ct).ConfigureAwait(false);
        // A commit that was seen before is a step back to it, also when the newer one is in no branch any more.
        List<GitCommit> added = [.. NewCommits(log.Value ?? [], before.Head, now.Head).Where(c => !_known.Contains(c.Hash))];
        _known.UnionWith((log.Value ?? []).Select(c => c.Hash));
        if (added.Count > 0)
        {
            string text = string.Join('\n', added.Take(20).Select(c => c.Subject));
            _seen(
                EventKind.Commit,
                added.Count == 1 ? $"Commit in {project}: {OutsideText.Clean(added[0].Subject, 120)}" : $"{added.Count} commits in {project}",
                OutsideText.Clean(text, EventOccurrence.MaxText, keepLines: true));
        }
    }

    /// <summary>What can be reached from <paramref name="now"/> and not from <paramref name="before"/>; empty after a step back.</summary>
    public static IReadOnlyList<GitCommit> NewCommits(IReadOnlyList<GitCommit> log, string? before, string now)
    {
        ArgumentNullException.ThrowIfNull(log);
        Dictionary<string, GitCommit> known = log.DistinctBy(c => c.Hash).ToDictionary(c => c.Hash);
        if (before is not null && !known.ContainsKey(before))
        {
            // Replaced (an amended commit, a rebase) or further back than one page: only the newest is certain.
            return known.TryGetValue(now, out GitCommit? newest) ? [newest] : [];
        }

        HashSet<string> old = Reach(before);
        HashSet<string> reached = Reach(now);
        return [.. log.Where(c => reached.Contains(c.Hash) && !old.Contains(c.Hash))];

        HashSet<string> Reach(string? from)
        {
            HashSet<string> seen = [];
            Stack<string> open = new(from is null ? [] : [from]);
            while (open.TryPop(out string? hash))
            {
                if (known.TryGetValue(hash, out GitCommit? commit) && seen.Add(hash))
                {
                    foreach (string parent in commit.Parents)
                    {
                        open.Push(parent);
                    }
                }
            }

            return seen;
        }
    }
}
