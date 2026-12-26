using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;

namespace Maswadda.Application.Automation;

/// <summary>An issue a hook created, so that it does not start the same work again.</summary>
/// <param name="Repository">The page of its repository.</param>
/// <param name="Title">Finds it while its number is not known.</param>
/// <param name="EventCardId">The Event that led to it.</param>
/// <param name="Chain">The hooks that led to it.</param>
public sealed record MadeIssue(Guid Id, string Repository, string Title, long? Number, Guid EventCardId, IReadOnlyList<Guid> Chain);

/// <summary>What one Event card has seen in its repository: ids only, and never more than <see cref="MaxIds"/>.</summary>
/// <param name="Key">What was watched; for anything else it counts as empty.</param>
/// <param name="Floor">This id and older ones are never new.</param>
public sealed record RepositoryMemory(string Key, long Floor, IReadOnlyList<long> Ids)
{
    public const int MaxIds = 200;

    /// <summary>What is new since the last look, newest first, and what to remember. The first look has nothing new.</summary>
    public static (RepositoryMemory Next, IReadOnlyList<RepositoryItem> New) Compare(RepositoryMemory? before, string key, EventKind kind, RepositoryPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        Dictionary<long, RepositoryItem> now = [];
        foreach (RepositoryItem item in page.Items.Where(i => kind != EventKind.BuildFailed || i.Tone == RepositoryTone.Bad))
        {
            if (IdOf(item) is { } id)
            {
                now.TryAdd(id, item);
            }
        }

        if (before is null || before.Key != key)
        {
            // Rows older than a full page are unknown and must not count as new when they move up. A review can be asked for an old request.
            long floor = page.Next is null || kind == EventKind.ReviewRequested ? 0 : page.Items.Select(IdOf).Min() - 1 ?? 0;
            return (Bounded(key, floor, now.Keys), []);
        }

        List<long> added = [.. now.Keys.Where(id => id > before.Floor && !before.Ids.Contains(id)).OrderDescending()];

        // A request that left the list can be asked again; every other thing happens once.
        IEnumerable<long> ids = kind == EventKind.ReviewRequested && page.Next is null ? now.Keys : before.Ids.Concat(added);
        RepositoryMemory next = Bounded(key, before.Floor, ids);
        return (next.Floor == before.Floor && next.Ids.SequenceEqual(before.Ids) ? before : next, [.. added.Select(id => now[id])]);
    }

    public static long? IdOf(RepositoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return long.TryParse(item.Id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id) ? id : null;
    }

    private static RepositoryMemory Bounded(string key, long floor, IEnumerable<long> ids)
    {
        long[] all = [.. ids.Distinct().OrderDescending()];
        return all.Length <= MaxIds ? new(key, floor, all) : new(key, Math.Max(floor, all[MaxIds]), all[..MaxIds]);
    }
}

/// <summary>One thing that is looked for in one repository, until it is disposed.</summary>
public sealed class RepositoryWatch : IDisposable
{
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private CancellationTokenSource? _rest;
    private bool _isWanted;

    internal RepositoryWatch(RepositoryAddress repository, EventKind kind)
    {
        Repository = repository;
        Kind = kind;
        Closing = _closing.Token;
    }

    internal RepositoryAddress Repository { get; }

    internal EventKind Kind { get; }

    internal CancellationToken Closing { get; }

    /// <summary>Signing in may solve what stopped the last look.</summary>
    internal bool NeedsSignIn { get; set; }

    /// <summary>Ends the pause before the next look. The limits of <see cref="RepositoryEvents"/> still hold.</summary>
    public void LookNow()
    {
        lock (_gate)
        {
            _isWanted = true;
            _rest?.Cancel();
        }
    }

    public void Dispose() => _closing.Cancel();

    internal void Starts()
    {
        lock (_gate)
        {
            _isWanted = false;
        }
    }

    internal async Task RestAsync(TimeSpan time, Func<TimeSpan, CancellationToken, Task> wait)
    {
        using var rest = CancellationTokenSource.CreateLinkedTokenSource(Closing);
        lock (_gate)
        {
            if (_isWanted)
            {
                return;
            }

            _rest = rest;
        }

        try
        {
            await wait(time, rest.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!Closing.IsCancellationRequested)
        {
            // Wanted earlier.
        }
        finally
        {
            lock (_gate)
            {
                _rest = null;
            }
        }
    }
}

/// <summary>
/// Looks at repositories for the Event cards, through the reading ports of the Repository card. It asks nothing that no card
/// watches, a server gets one request at a time, a server that asks for a pause gets it from every watch, and
/// after errors it asks less often.
/// </summary>
/// <param name="wait">Replaced in tests.</param>
public sealed class RepositoryEvents : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>However often cards are switched, one thing is never asked more often than this.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    /// <summary>The longest pause while offline or signed out, which the user can end at any time.</summary>
    public static readonly TimeSpan LongestAway = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan Longest = TimeSpan.FromHours(1);

    private static readonly TimeSpan MaxServerPause = TimeSpan.FromDays(1);

    private readonly IRepositoryPort[] _ports;
    private readonly IRepositorySignIn[] _signIns;
    private readonly IDateTimeProvider _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly Lock _gate = new();
    private readonly HashSet<RepositoryWatch> _watches = [];
    private readonly Dictionary<RepositorySite, Server> _servers = [];
    private readonly Dictionary<(string, EventKind), DateTimeOffset> _asked = [];

    public RepositoryEvents(IEnumerable<IRepositoryPort> ports, IDateTimeProvider clock, IEnumerable<IRepositorySignIn>? signIns = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _ports = [.. ports];
        _clock = clock;
        _signIns = [.. signIns ?? []];
        _wait = wait ?? Task.Delay;
        foreach (IRepositorySignIn signIn in _signIns)
        {
            signIn.Changed += OnSignInChanged;
        }
    }

    /// <summary>Looks now and then every few minutes, on a thread of its own.</summary>
    /// <param name="looked">Gets the newest rows after each look that worked.</param>
    /// <param name="problem">Gets why a look did not work, and null when one works again.</param>
    public RepositoryWatch Watch(RepositoryAddress repository, EventKind kind, Action<RepositoryPage> looked, Action<string?> problem)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var watch = new RepositoryWatch(repository, kind);
        lock (_gate)
        {
            _watches.Add(watch);
        }

        _ = Task.Run(() => RunAsync(watch, looked, problem), CancellationToken.None);
        return watch;
    }

    public void Dispose()
    {
        foreach (IRepositorySignIn signIn in _signIns)
        {
            signIn.Changed -= OnSignInChanged;
        }

        lock (_gate)
        {
            foreach (RepositoryWatch watch in _watches)
            {
                watch.Dispose();
            }
        }
    }

    private async Task RunAsync(RepositoryWatch watch, Action<RepositoryPage> looked, Action<string?> problem)
    {
        CancellationToken ct = watch.Closing;
        int failed = 0;
        try
        {
            while (true)
            {
                RepositoryResult<RepositoryPage> result = await LookAsync(watch, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                watch.NeedsSignIn = result.Problem is RepositoryProblem.NeedsToken or RepositoryProblem.TokenRefused or RepositoryProblem.NoAccess or RepositoryProblem.NotFound;
                if (result.Value is { } page)
                {
                    failed = 0;
                    looked(page);
                    problem(null);
                }
                else
                {
                    failed++;
                    problem(OutsideText.Clean(result.Message, 400) is { Length: > 0 } why ? why : "It could not look. It tries again by itself.");
                }

                await watch.RestAsync(PauseAfter(failed, watch.NeedsSignIn || result.Problem == RepositoryProblem.Offline), _wait).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // No card asks for it any more.
        }
        finally
        {
            lock (_gate)
            {
                _watches.Remove(watch);
            }

            // Not disposed before: its token was still in use.
        }
    }

    private static TimeSpan PauseAfter(int failed, bool isAway)
    {
        TimeSpan longest = isAway ? LongestAway : Longest;
        TimeSpan pause = Interval * Math.Pow(2, Math.Min(failed, 10));
        return pause < longest ? pause : longest;
    }

    private async Task<RepositoryResult<RepositoryPage>> LookAsync(RepositoryWatch watch, CancellationToken ct)
    {
        RepositorySite site = watch.Repository.Site;
        (string, EventKind) key = (watch.Repository.WebAddress.ToUpperInvariant(), watch.Kind);
        Server server;
        lock (_gate)
        {
            if (!_servers.TryGetValue(site, out server!))
            {
                _servers[site] = server = new Server();
            }
        }

        await server.OneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (Due() - _clock.UtcNow is { Ticks: > 0 } early)
            {
                server.OneAtATime.Release(); // others need not wait for this one
                try
                {
                    await _wait(early, ct).ConfigureAwait(false);
                }
                finally
                {
                    await server.OneAtATime.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }

            ct.ThrowIfCancellationRequested();
            watch.Starts();
            lock (_gate)
            {
                _asked[key] = _clock.UtcNow;
            }

            RepositoryResult<RepositoryPage> result = await ReadAsync(watch, ct).ConfigureAwait(false);
            if (result.RetryAt is { } retry)
            {
                DateTimeOffset latest = _clock.UtcNow + MaxServerPause;
                lock (_gate)
                {
                    server.NotBefore = retry < latest ? retry : latest;
                }
            }

            return result;
        }
        finally
        {
            server.OneAtATime.Release();
        }

        DateTimeOffset Due()
        {
            lock (_gate)
            {
                DateTimeOffset next = _asked.TryGetValue(key, out DateTimeOffset last) ? last + Shortest : DateTimeOffset.MinValue;
                return next > server.NotBefore ? next : server.NotBefore;
            }
        }
    }

    private async Task<RepositoryResult<RepositoryPage>> ReadAsync(RepositoryWatch watch, CancellationToken ct)
    {
        RepositoryAddress repository = watch.Repository;
        if (_ports.FirstOrDefault(p => p.Service == repository.Service) is not { } port)
        {
            return new(null, RepositoryProblem.Failed, $"Maswadda can't read {repository.ServiceName}.");
        }

        try
        {
            return await (watch.Kind switch
            {
                EventKind.BuildFailed => port.GetPageAsync(repository, new RepositoryQuery(RepositoryTab.Builds, RepositoryFilter.Closed), ct),
                EventKind.ReviewRequested => port.GetReviewRequestsAsync(repository, ct),
                _ => port.GetPageAsync(repository, new RepositoryQuery(RepositoryTab.Issues, RepositoryFilter.All), ct)
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(null, RepositoryProblem.Failed, $"{repository.ServiceName} could not be read: {ex.Message}"); // one bad answer must not end the watch
        }
    }

    private void OnSignInChanged()
    {
        List<RepositorySite> signedIn = [.. _signIns.Where(s => s is { State.Status: RepositorySignInStatus.SignedIn, Site: not null }).Select(s => s.Site!.Value)];
        List<RepositoryWatch> waiting;
        lock (_gate)
        {
            waiting = [.. _watches.Where(w => w.NeedsSignIn && signedIn.Contains(w.Repository.Site))];
        }

        waiting.ForEach(w => w.LookNow());
    }

    private sealed class Server
    {
        public SemaphoreSlim OneAtATime { get; } = new(1, 1);

        /// <summary>The server asked for a pause until then.</summary>
        public DateTimeOffset NotBefore { get; set; }
    }
}
