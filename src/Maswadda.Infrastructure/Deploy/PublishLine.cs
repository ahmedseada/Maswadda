using System.Diagnostics;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>One publish from its click to its end.</summary>
internal sealed class PublishPlace(PublishLine line, PublishTouch touch, PublishNeed need, IProgress<string> output, Action<string?> waits) : IDisposable
{
    /// <summary>An app whose libraries are there already takes less.</summary>
    private static readonly PublishNeed Prepared = new(2, 300L << 20);

    private readonly Lock _saying = new();
    private string? _said;
    private long _lastTurn;

    public PublishTouch Touch => touch;

    public PublishNeed Need => IsPrepared ? Prepared : need;

    public IProgress<string> Output => output;

    /// <summary>What it shares was built for it, so only the project itself is left. Otherwise it builds everything itself.</summary>
    public bool IsPrepared { get; set; }

    /// <summary>What it shares can't be built.</summary>
    public Exception? Failure { get; set; }

    /// <summary>How many processors a build of its own may use.</summary>
    public int Cores { get; internal set; }

    internal PublishGroup? Group { get; set; }

    internal bool IsRunning { get; set; }

    /// <summary>It was cancelled or is done, so nobody reads its output any more.</summary>
    public bool IsGone { get; internal set; }

    internal long Since { get; } = Stopwatch.GetTimestamp();

    internal TaskCompletionSource Turn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Null when it goes on. The same text is not said twice, and an older look never speaks after a newer one.</summary>
    internal void Say(string? why, long turn)
    {
        lock (_saying)
        {
            if (turn > _lastTurn && !IsGone)
            {
                _lastTurn = turn;
                if (_said != why)
                {
                    _said = why;
                    waits(why);
                }
            }
        }
    }

    public void Dispose() => line.Leave(this);
}

/// <summary>Projects whose shared libraries are built once for all of them, or one project alone.</summary>
internal sealed class PublishGroup(List<PublishPlace> members)
{
    /// <summary>Those that were not cancelled and are not done.</summary>
    public List<PublishPlace> Members { get; } = members;

    /// <summary>All that began in it, also those that are done.</summary>
    public IReadOnlyList<PublishPlace> All { get; } = [.. members];

    public bool IsReady { get; set; } = members.Count == 1;

    public CancellationTokenSource Stop { get; } = new();
}

/// <summary>
/// Who publishes when. Projects wait only for one that works in the same folders, and for room on this PC. Projects that share only
/// libraries go together: these are built once, and then the projects at the same time.
/// </summary>
/// <param name="prepare">Builds what the members of a group share, for so many processors, and notes on each member how it went.</param>
internal sealed class PublishLine : IDisposable
{
    /// <summary>"Publish all" is many publishes that come one by one. After this time without another one, all are there.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(150), Longest = TimeSpan.FromSeconds(2), LookAgain = TimeSpan.FromSeconds(1);

    private readonly PublishRoom _room;
    private readonly Func<PublishGroup, int, CancellationToken, Task> _prepare;
    private readonly Lock _gate = new();
    private readonly List<PublishPlace> _waiting = [];
    private readonly List<PublishGroup> _groups = [];
    private readonly Timer _timer;
    private int _coming;
    private long _lastCame;
    private long _turn;
    private bool _isClosed;

    public PublishLine(PublishRoom room, Func<PublishGroup, int, CancellationToken, Task> prepare)
    {
        (_room, _prepare) = (room, prepare);
        _timer = new Timer(_ => Look());
    }

    /// <summary>Somebody finds out what it touches. Others that could go together with it wait for that moment.</summary>
    public void Come()
    {
        lock (_gate)
        {
            (_coming, _lastCame) = (_coming + 1, Stopwatch.GetTimestamp());
        }
    }

    public void Came()
    {
        lock (_gate)
        {
            _coming--;
        }

        Look();
    }

    /// <summary>Ends when the project can be built. What it shares with others is built by then.</summary>
    /// <returns>To dispose when the build has ended.</returns>
    public async Task<PublishPlace> EnterAsync(PublishTouch touch, PublishNeed need, IProgress<string> output, Action<string?> waits, CancellationToken ct)
    {
        var place = new PublishPlace(this, touch, need, output, waits);
        lock (_gate)
        {
            _waiting.Add(place);
        }

        Look();
        try
        {
            await place.Turn.Task.WaitAsync(ct).ConfigureAwait(false);
            return place.Failure is { } failure ? throw failure : place;
        }
        catch
        {
            place.Dispose();
            throw;
        }
    }

    internal void Leave(PublishPlace place)
    {
        lock (_gate)
        {
            place.IsGone = true;
            _waiting.Remove(place);
            _room.Leave(place);
            if (place.Group is { } group && group.Members.Remove(place) && group.Members.Count == 0)
            {
                if (group.IsReady)
                {
                    _groups.Remove(group);
                }
                else
                {
                    group.Stop.Cancel(); // it stays in the line until its processes have ended
                }
            }
        }

        Look();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _isClosed = true;
            _timer.Dispose();
        }
    }

    private void Look()
    {
        Dictionary<PublishPlace, string?> say = [];
        List<PublishPlace> go = [];
        List<(PublishGroup Group, int Cores)> begin = [];
        long turn;
        lock (_gate)
        {
            turn = ++_turn;
            TimeSpan? again = null;
            foreach (PublishGroup group in _groups.Where(g => g.IsReady))
            {
                foreach (PublishPlace place in group.Members.Where(p => !p.IsRunning))
                {
                    if (place.Failure is not null)
                    {
                        Go(place);
                        continue;
                    }

                    // The publish of an app writes into some libraries again, so two that share such a one still take turns.
                    string? why = group.Members.FirstOrDefault(o => o.IsRunning && (Writes(place, o) || Writes(o, place))) is { } other
                        ? WaitsFor(place, other) : _room.Take(place, place.Need);
                    Settle(place, why);
                }
            }

            foreach (PublishPlace place in _waiting.ToArray())
            {
                if (place.Group is not null)
                {
                    continue; // it joined one before it
                }

                PublishPlace? before = Working().Concat(_waiting.TakeWhile(w => w != place)).FirstOrDefault(o => o.Touch.Meets(place.Touch));
                if (before is not null)
                {
                    // Those that will go together with it wait for the same.
                    say[place] = before.Group is null && before.Touch.Joins(place.Touch) ? say.GetValueOrDefault(before) : WaitsFor(place, before);
                    continue;
                }

                if (place.Touch is { Together: not null, Libraries.Count: > 0 } && Stopwatch.GetElapsedTime(place.Since) is var age && age < Longest
                    && (_coming > 0 || Stopwatch.GetElapsedTime(_lastCame) < Quiet))
                {
                    again = Quiet / 3;
                    continue;
                }

                List<PublishPlace> members = [place];
                foreach (PublishPlace next in _waiting.SkipWhile(w => w != place).Skip(1))
                {
                    if (members.All(m => next.Touch.Joins(m.Touch)) && members.Any(m => next.Touch.Shared(m.Touch).Any()) && !Working().Any(o => o.Touch.Meets(next.Touch)))
                    {
                        members.Add(next);
                    }
                }

                var group = new PublishGroup(members);
                if (members.Count == 1)
                {
                    if (_room.Take(place, place.Need) is { } full)
                    {
                        Settle(place, full);
                        continue;
                    }

                    Join(group);
                    Settle(place, null);
                    continue;
                }

                int cores = CoresFor(members);
                if (_room.Take(group, NeedOf(cores)) is { } none)
                {
                    members.ForEach(m => say[m] = none);
                    again ??= LookAgain;
                    continue;
                }

                Join(group);
                members.ForEach(m => say[m] = null);
                begin.Add((group, cores));
            }

            if (again is { } time && !_isClosed)
            {
                _timer.Change(time, Timeout.InfiniteTimeSpan);
            }

            void Settle(PublishPlace place, string? why)
            {
                if (why is null)
                {
                    Go(place);
                }
                else
                {
                    say[place] = why;
                    again ??= LookAgain; // memory gets free without a word
                }
            }

            void Go(PublishPlace place)
            {
                (place.IsRunning, place.Cores) = (true, Math.Max(2, _room.Cores / Math.Max(1, _room.Count + _waiting.Count(w => w.Group is null))));
                go.Add(place);
            }

            void Join(PublishGroup group)
            {
                _groups.Add(group);
                foreach (PublishPlace member in group.Members)
                {
                    member.Group = group;
                    _waiting.Remove(member);
                }
            }

            // What a group shares is built for all that began in it, also for those that were cancelled since.
            IEnumerable<PublishPlace> Working() => _groups.SelectMany(g => g.IsReady ? g.Members : g.All);
        }

        foreach ((PublishPlace place, string? why) in say)
        {
            place.Say(why, turn);
        }

        foreach (PublishPlace place in go)
        {
            place.Say(null, turn);
            place.Turn.TrySetResult();
        }

        foreach ((PublishGroup group, int cores) in begin)
        {
            _ = Task.Run(() => PrepareAsync(group, cores));
        }
    }

    private async Task PrepareAsync(PublishGroup group, int cores)
    {
        try
        {
            await _prepare(group, cores, group.Stop.Token).ConfigureAwait(false);
        }
        catch (Exception) when (group.Stop.IsCancellationRequested)
        {
            // Everybody left.
        }
        catch (Exception ex)
        {
            foreach (PublishPlace member in group.All.Where(m => !m.IsPrepared))
            {
                member.Failure ??= ex;
            }
        }

        lock (_gate)
        {
            group.IsReady = true;
            _room.Leave(group);
            if (group.Members.Count == 0)
            {
                _groups.Remove(group);
            }
        }

        Look();
    }

    /// <summary>It writes into a library of the other one. If it was not prepared, it builds all its libraries itself.</summary>
    private static bool Writes(PublishPlace place, PublishPlace other) => place.Touch.Shared(other.Touch).Any(l => l.IsWritten || !place.IsPrepared);

    private static string WaitsFor(PublishPlace place, PublishPlace other) =>
        place.Touch.Name == other.Touch.Name && PublishTouch.IsSame(place.Touch.Own.FirstOrDefault(), other.Touch.Own.FirstOrDefault()) ? "Waiting until the publish of it that is going on is done"
        : place.Touch.Shared(other.Touch).FirstOrDefault() is { } shared ? $"Waiting for {other.Touch.Name}: both build {shared.Name}"
        : place.Touch.Workspace is { } workspace && PublishTouch.IsSame(workspace, other.Touch.Workspace) ? $"Waiting for {other.Touch.Name}: both are in the workspace {Path.GetFileName(workspace)}"
        : $"Waiting for {other.Touch.Name}: both work in the same folders";

    /// <summary>One process of MSBuild for each project that can be built beside another.</summary>
    private int CoresFor(List<PublishPlace> members)
    {
        int projects = members.Count + members.SelectMany(m => m.Touch.Libraries).DistinctBy(l => l.File, StringComparer.OrdinalIgnoreCase).Count();
        int fits = 1 + (int)Math.Max(0, Math.Min(_room.Cores, (_room.Free - NeedOf(1).Bytes) / PerCore));
        return Math.Clamp(Math.Min(projects, fits), 1, Math.Max(1, _room.Cores / 2));
    }

    private const long PerCore = 150L << 20;

    private static PublishNeed NeedOf(int cores) => new(cores, (300L << 20) + (cores * PerCore));
}
