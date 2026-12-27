using System.Threading.Channels;
using Maswadda.Application.Calendar;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Automation;

/// <summary>What the engine works with. The optional parts are missing in a build or a test without them; their events are then not offered.</summary>
public sealed record AutomationParts(
    AutomationSwitches Switches, ICanvasItemRepository Items, IConnectionRepository Lines, IBoardRepository Pads, ICanvasChangeHistory History,
    IDateTimeProvider Clock, HookActions Actions, ILogger Logger)
{
    public IReadOnlyList<ICardRunner> Runners { get; init; } = [];

    public ITimeSignals? Time { get; init; }

    public IModelEventSource? Models { get; init; }

    /// <summary>The runs of agents that Maswadda starts.</summary>
    public AgentRuns? Agents { get; init; }

    public GitRepository? Git { get; init; }

    public FolderEventTiming FolderTiming { get; init; } = FolderEventTiming.Default;

    /// <summary>Looks at repositories for the Event cards.</summary>
    public RepositoryEvents? Repositories { get; init; }

    /// <summary>The one way to change a repository; it asks the user each time.</summary>
    public RepositoryControl? Changes { get; init; }

    public IAutomationWindow? Window { get; init; }

    /// <summary>How a hook waits; replaced in tests.</summary>
    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;
}

/// <summary>A question a hook asks before it runs a card or changes a repository: exactly what will happen.</summary>
public sealed record HookQuestion(string Title, string Details, string Fingerprint, Guid LineId, Guid TargetId)
{
    public string ConfirmLabel { get; init; } = "Allow";

    /// <summary>Set for a question about one change only: the answer ends the wait and is not kept as a permission.</summary>
    internal TaskCompletionSource<bool>? Once { get; init; }
}

/// <summary>What an Event or Hook card shows beside its stored text.</summary>
/// <param name="Problem">Why it cannot notice anything now, or null.</param>
public sealed record AutomationState(bool IsOn, string? OffReason, IReadOnlyList<Happened> History, string? Problem, HookQuestion? Question, bool IsWorking)
{
    /// <summary>When the repository was last read; null when it never was, or for another kind of card.</summary>
    public DateTimeOffset? LookedAt { get; init; }

    /// <summary>The first look is under way.</summary>
    public bool IsLooking { get; init; }
}

/// <summary>What the lines of a hook lead to.</summary>
/// <param name="Target">The card its action works on; null when none fits or the action needs none.</param>
public sealed record HookLinks(int Events, CanvasItem? Target, Guid? LineId);

/// <summary>
/// Watches what the switched-on Event cards ask for and runs the Hooks their lines lead to.
/// <list type="bullet">
/// <item>Nothing is watched that no switched-on card asks for. Cards that watch the same thing share one watcher.</item>
/// <item>An Event works while its pad is open, or while a switched-on Hook that also works on a closed pad hangs on it.</item>
/// <item>One background loop takes all events in turn; every Hook has its own line of waiting events, so a slow one holds up
/// nobody else. Nobody who reports something waits for any of this.</item>
/// <item>What a hook changes carries the hook's id (<see cref="HookChain"/>), through other hooks too, and never starts it again.</item>
/// </list>
/// </summary>
public sealed partial class AutomationEngine : IAsyncDisposable
{
    /// <summary>More runs than this in one minute switch a hook off.</summary>
    public const int MaxRunsPerMinute = 12;

    /// <summary>Events that wait for one hook.</summary>
    public const int MaxWaiting = 20;

    /// <summary>What a run left behind (a file it wrote, a commit) can show up this much later.</summary>
    private const long GraceMs = 3_000;

    /// <summary>The time from a commit to the report of the watcher, at most.</summary>
    private const long GitDelayMs = 8_000;

    private readonly AutomationParts _parts;
    private readonly Dictionary<CanvasItemType, ICardRunner> _runners;
    private readonly Channel<Func<Task>> _inbox = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _closing = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, IDisposable> _watches = [];
    private readonly Dictionary<string, string> _problems = [];
    private readonly Dictionary<Guid, Worker> _workers = [];
    private readonly Dictionary<Guid, (HookQuestion Question, EventOccurrence? Waiting)> _questions = [];
    private readonly List<Activity> _activities = [];
    private readonly Dictionary<Guid, DateTimeOffset> _lastTicks = [];
    private IReadOnlyList<Armed> _armed = [];
    private HashSet<Guid> _openPads = [];
    private Task? _loop;
    private bool _rearmIsQueued;

    public AutomationEngine(AutomationParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        _parts = parts;
        _runners = parts.Runners.DistinctBy(r => r.CardType).ToDictionary(r => r.CardType);
        parts.History.Changed += OnHistory;
    }

    /// <summary>Raised on a background thread with the id of an Event or Hook whose <see cref="StateOf"/> changed.</summary>
    public event Action<Guid>? Changed;

    public IReadOnlyDictionary<CanvasItemType, ICardRunner> Runners => _runners;

    /// <summary>How many things are watched now; 0 when no card asks for anything.</summary>
    public int Watching
    {
        get
        {
            lock (_gate)
            {
                return _watches.Count;
            }
        }
    }

    public bool CanNotice(EventKind kind) =>
        kind is EventKind.AtTime or EventKind.Every or EventKind.TimerEnds or EventKind.ReminderDue ? _parts.Time is not null
        : EventElementCore.IsProject(kind) ? _parts.Git is not null
        : EventElementCore.IsRepository(kind) ? _parts.Repositories is not null
        : kind == EventKind.AgentFinished ? _parts.Agents is not null
        : !EventElementCore.IsIdrak(kind) || _parts.Models is not null;

    /// <summary>Reads the switches and starts what they ask for. Call it once, off the thread of the window.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await _parts.Switches.LoadAsync(ct).ConfigureAwait(false);
        using (ExecutionContext.SuppressFlow())
        {
            _loop = Task.Run(TakeEventsAsync, CancellationToken.None);
        }

        Rearm();
        if (_parts.Agents is { } agents)
        {
            Post(agents.ReportCutOffAsync); // after the cards are armed
        }
    }

    /// <summary>The pads that are open in a tab now.</summary>
    public void SetOpenPads(IEnumerable<Guid> pads)
    {
        HashSet<Guid> now = [.. pads];
        lock (_gate)
        {
            if (_openPads.SetEquals(now))
            {
                return;
            }

            _openPads = now;
        }

        if (!_parts.Switches.IsEmpty)
        {
            Rearm();
        }
    }

    public AutomationState StateOf(Guid cardId, Guid padId, string? text)
    {
        CardSwitch? kept = _parts.Switches.Get(cardId);
        if (kept is null || kept.PadId != padId)
        {
            return new AutomationState(false, null, [], null, null, false);
        }

        bool isOn = _parts.Switches.IsOn(cardId, padId, text);
        lock (_gate)
        {
            Armed? armed = isOn ? _armed.FirstOrDefault(a => a.CardId == cardId) : null;
            string? problem = armed is null ? null : _problems.GetValueOrDefault(armed.Key);
            DateTimeOffset? looked = armed is not null && _looked.TryGetValue(armed.Key, out DateTimeOffset at) ? at : null;
            HookQuestion? question = isOn && _questions.TryGetValue(cardId, out var asked) ? asked.Question : null;
            return new AutomationState(isOn, isOn ? null : kept.OffReason, kept.History, problem, question, isOn && _workers.GetValueOrDefault(cardId) is { IsBusy: true })
            {
                LookedAt = looked,
                IsLooking = armed is not null && EventElementCore.IsRepository(armed.Data.Kind) && looked is null && problem is null
            };
        }
    }

    /// <summary>The user's switch. It holds for this card, on this pad, with this text, and for the lines it has now.</summary>
    public Task SwitchOnAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        return SwitchOnAsync(new HookAt(card.Id, card, null), ct);
    }

    private async Task SwitchOnAsync(HookAt at, CancellationToken ct)
    {
        CanvasItem card = at.Card;
        IReadOnlyList<CanvasConnection> lines = await _parts.Lines.GetByBoardIdAsync(card.BoardId, ct).ConfigureAwait(false);
        StopWorker(at.Id);
        _parts.Switches.Change(at.Id, kept => new CardSwitch
        {
            CardId = at.Id,
            OnCard = at.OnCard is null ? null : card.Id,
            PadId = card.BoardId,
            IsOn = true,
            Hash = AutomationSwitches.HashOf(at.Text),
            Lines = [.. lines.Where(l => l.SourceItemId == card.Id || l.TargetItemId == card.Id).Select(l => l.Id)],
            Permission = kept?.PadId == card.BoardId ? kept.Permission : null, // still tied to its fingerprint
            Made = kept?.PadId == card.BoardId ? kept.Made : [],
            History = kept?.PadId == card.BoardId ? kept.History : [] // and no memory: the first look after switching on only remembers
        });
        lock (_gate)
        {
            _questions.Remove(at.Id);
            _lastTicks.Remove(at.Id);
        }

        if (RunsACard(at))
        {
            Post(() => AskFirstAsync(at));
        }

        Rearm();
        Changed?.Invoke(at.Id);
    }

    public void SwitchOff(Guid cardId, string? reason = null)
    {
        _parts.Switches.Change(cardId, kept => kept is { IsOn: true } ? kept with { IsOn = false, OffReason = reason } : kept);
        StopWorker(cardId);
        lock (_gate)
        {
            _questions.Remove(cardId);
        }

        Rearm();
        Changed?.Invoke(cardId);
    }

    /// <summary>
    /// The user is changing the card in the card itself: a switched-on card stays on with <paramref name="newText"/>. Call it
    /// before the text is saved. Every other change of the text switches the card off.
    /// </summary>
    public void ExpectEdit(Guid cardId, Guid padId, string? oldText, string? newText)
    {
        if (!_parts.Switches.IsOn(cardId, padId, oldText))
        {
            return;
        }

        _parts.Switches.Change(cardId, kept => kept! with { Hash = AutomationSwitches.HashOf(newText), Permission = null });
        StopWorker(cardId); // what still waits was meant for the old text
        lock (_gate)
        {
            _questions.Remove(cardId);
            _lastTicks.Remove(cardId);
        }
    }

    /// <summary>The edited text is saved now.</summary>
    public void Edited(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        Edited(new HookAt(card.Id, card, null));
    }

    private void Edited(HookAt at)
    {
        if (IsOn(at) && RunsACard(at))
        {
            Post(() => AskFirstAsync(at));
        }

        Rearm();
    }

    private static bool RunsACard(HookAt at) => (at.OnCard is not null || at.Card.ItemType == CanvasItemType.Hook) && at.Data.Action == HookAction.Run;

    /// <summary>The user's answer to the question of a hook. Yes also runs the event that waits for it.</summary>
    public void Answer(Guid hookId, string fingerprint, bool allow)
    {
        EventOccurrence? waiting = null;
        lock (_gate)
        {
            if (!_questions.TryGetValue(hookId, out var asked) || asked.Question.Fingerprint != fingerprint)
            {
                return; // another question than the one the user saw
            }

            _questions.Remove(hookId);
            if (asked.Question.Once is { } once)
            {
                once.TrySetResult(allow);
                return;
            }

            if (allow)
            {
                waiting = asked.Waiting;
                _parts.Switches.Change(hookId, kept => kept is null ? null : kept with { Permission = new RunPermission(asked.Question.LineId, asked.Question.TargetId, fingerprint) });
            }
        }

        if (!allow)
        {
            Note(hookId, HappenedKind.Skipped, "Not allowed, so nothing was run");
        }
        else if (waiting is not null)
        {
            Post(() =>
            {
                Queue(hookId, waiting);
                return Task.CompletedTask;
            });
        }

        Changed?.Invoke(hookId);
    }

    /// <summary>Something outside the cards changed that an Event may depend on, such as the project of a pad.</summary>
    public void Recheck()
    {
        if (!_parts.Switches.IsEmpty)
        {
            Rearm();
        }
    }

    /// <summary>The pad was deleted.</summary>
    public void ForgetPad(Guid padId)
    {
        foreach (CardSwitch kept in _parts.Switches.All().Where(s => s.PadId == padId))
        {
            Forget(kept.CardId);
        }

        Rearm();
    }

    /// <summary>The events that lead to a hook and the card its action works on. While it is on, only lines the user has seen count.</summary>
    /// <param name="switchId">What the switch is kept under, when it is not the id of the card.</param>
    public async Task<HookLinks> LinksAsync(Guid padId, Guid hookId, HookAction action, CancellationToken ct = default, Guid? switchId = null)
    {
        IReadOnlyList<CanvasConnection> lines = await _parts.Lines.GetByBoardIdAsync(padId, ct).ConfigureAwait(false);
        CardSwitch? kept = _parts.Switches.Get(switchId ?? hookId);
        List<CanvasConnection> mine = [.. lines
            .Where(l => (l.SourceItemId == hookId || l.TargetItemId == hookId) && (kept is not { IsOn: true } || kept.Lines.Contains(l.Id)))
            .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id)];
        int events = 0;
        foreach (Guid source in mine.Where(l => l.TargetItemId == hookId).Select(l => l.SourceItemId).Distinct())
        {
            events += await _parts.Items.GetByIdAsync(source, ct).ConfigureAwait(false) is { ItemType: CanvasItemType.Event } ? 1 : 0;
        }

        if (HookElementCore.NeedsTarget(action))
        {
            foreach (CanvasConnection line in mine.Where(l => l.SourceItemId == hookId))
            {
                if (await _parts.Items.GetByIdAsync(line.TargetItemId, ct).ConfigureAwait(false) is { } card && card.BoardId == padId && HookActions.Fits(action, card, _runners))
                {
                    return new HookLinks(events, card, line.Id);
                }
            }
        }

        return new HookLinks(events, null, null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        _parts.History.Changed -= OnHistory;
        await _closing.CancelAsync().ConfigureAwait(false);
        _inbox.Writer.TryComplete();
        List<IDisposable> watches;
        List<Worker> workers;
        lock (_gate)
        {
            watches = [.. _watches.Values];
            workers = [.. _workers.Values];
            _watches.Clear();
            _workers.Clear();
            _armed = [];
        }

        watches.ForEach(w => w.Dispose());
        workers.ForEach(w => w.Stop());
        _parts.Repositories?.Dispose();
        await _parts.Switches.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Waits until everything reported so far was taken; hooks may still be at work.</summary>
    public Task WhenTakenAsync()
    {
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool isOpen = Post(() =>
        {
            taken.TrySetResult();
            return Task.CompletedTask;
        });
        return isOpen ? taken.Task : Task.CompletedTask;
    }

    // ---------------------------------------------------------------- what is watched

    private bool Post(Func<Task> work) => _inbox.Writer.TryWrite(work);

    private async Task TakeEventsAsync()
    {
        try
        {
            await foreach (Func<Task> work in _inbox.Reader.ReadAllAsync(_closing.Token).ConfigureAwait(false))
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _parts.Logger.LogWarning(ex, "An event could not be handled.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app closes.
        }
    }

    private void Rearm()
    {
        lock (_gate)
        {
            if (_rearmIsQueued)
            {
                return;
            }

            _rearmIsQueued = true;
        }

        Post(RearmAsync);
    }

    /// <summary>Compares what the switched-on cards ask for with what is watched, and starts and ends the difference.</summary>
    private async Task RearmAsync()
    {
        HashSet<Guid> open;
        lock (_gate)
        {
            _rearmIsQueued = false;
            open = _openPads;
        }

        List<Armed> armed = [];
        foreach (IGrouping<Guid, CardSwitch> pad in _parts.Switches.All().GroupBy(s => s.PadId))
        {
            List<CanvasItem> cards = [];
            foreach (CardSwitch kept in pad.Where(s => s.IsOn))
            {
                CanvasItem? card = await _parts.Items.GetByIdAsync(kept.Card, _closing.Token).ConfigureAwait(false);
                if (card is null)
                {
                    Forget(kept.CardId);
                }
                else if (At(kept, card) is { } at && IsOn(at))
                {
                    if (at.OnCard is null)
                    {
                        cards.Add(card);
                    }
                    else
                    {
                        await ArmAsync(armed, at, open.Contains(pad.Key)).ConfigureAwait(false);
                    }
                }
            }

            Dictionary<Guid, HookElementData> hooks = cards.Where(c => c.ItemType == CanvasItemType.Hook).ToDictionary(c => c.Id, c => HookElementCore.Load(c.TextContent).Data);
            List<CanvasItem> events = [.. cards.Where(c => c.ItemType == CanvasItemType.Event)];
            if (events.Count == 0)
            {
                continue;
            }

            HashSet<Guid> seenLines = [.. pad.Where(s => hooks.ContainsKey(s.CardId)).SelectMany(s => s.Lines)];
            ILookup<Guid, Guid> hooksOf = (hooks.Count == 0 ? [] : await _parts.Lines.GetByBoardIdAsync(pad.Key, _closing.Token).ConfigureAwait(false))
                .Where(l => seenLines.Contains(l.Id) && hooks.ContainsKey(l.TargetItemId))
                .ToLookup(l => l.SourceItemId, l => l.TargetItemId);
            string? project = null;
            foreach (CanvasItem card in events)
            {
                EventElementData data = EventElementCore.Load(card.TextContent).Data;
                List<Guid> mine = [.. hooksOf[card.Id].Distinct().Where(h => open.Contains(pad.Key) || hooks[h].WorksWhileClosed)];
                if (data.Kind == EventKind.None || !CanNotice(data.Kind) || (!open.Contains(pad.Key) && mine.Count == 0))
                {
                    continue;
                }

                if (EventElementCore.IsRepository(data.Kind) && data.Repository.Length == 0)
                {
                    continue;
                }

                if (EventElementCore.IsProject(data.Kind) && data.Folder.Length == 0)
                {
                    project ??= await ProjectOfAsync(pad.Key).ConfigureAwait(false);
                    data = data with { Folder = project };
                }

                armed.Add(new Armed(card.Id, pad.Key, data, KeyOf(data), mine));
            }
        }

        Watch(armed);
    }

    private static string KeyOf(EventElementData data) => data.Kind switch
    {
        EventKind.AtTime or EventKind.Every => "minute",
        EventKind.TimerEnds or EventKind.ReminderDue => "alerts",
        EventKind.FileNew or EventKind.FileChanged => $"{data.Kind}|{data.Folder.ToUpperInvariant()}|{data.Filter.ToUpperInvariant()}",
        EventKind.Commit or EventKind.BranchChanged => $"git|{data.Folder.ToUpperInvariant()}",
        EventKind.AgentFinished => "agents",
        _ when EventElementCore.IsRepository(data.Kind) => $"repository|{data.Kind}|{data.Repository.ToUpperInvariant()}",
        _ when EventElementCore.IsIdrak(data.Kind) => "idrak",
        _ => "pad"
    };

    private void Watch(List<Armed> armed)
    {
        // Idrak is asked for all wanted kinds at once; other kinds need another subscription.
        HashSet<EventKind> reported = [.. armed.Select(a => a.Data.Kind).Where(EventElementCore.IsIdrak)];
        string idrak = "idrak|" + string.Join(',', reported.Order());
        armed = [.. armed.Select(a => a.Key == "idrak" ? a with { Key = idrak } : a)];
        Dictionary<string, Armed> wanted = armed.Where(a => a.Key != "pad").DistinctBy(a => a.Key).ToDictionary(a => a.Key);
        List<IDisposable> ended = [];
        List<Guid> changed = [];
        List<RepositoryWatch> late = [];
        lock (_gate)
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            changed.AddRange(_armed.Select(a => a.CardId).Except(armed.Select(a => a.CardId)));

            // A card that joins a running watch needs its first look now, or it would miss what comes before the next one.
            HashSet<(Guid, string)> known = [.. _armed.Select(a => (a.CardId, a.Key))];
            late.AddRange(armed.Where(a => !known.Contains((a.CardId, a.Key)) && _parts.Switches.Get(a.CardId)?.Memory?.Key != a.Key)
                .Select(a => _watches.GetValueOrDefault(a.Key)).OfType<RepositoryWatch>().Distinct());
            _armed = armed;
            foreach (string key in _watches.Keys.Except(wanted.Keys).ToList())
            {
                ended.Add(_watches[key]);
                _watches.Remove(key);
                _problems.Remove(key);
                _looked.Remove(key);
            }

            foreach (Guid gone in _lastTicks.Keys.Except(armed.Select(a => a.CardId)).ToList())
            {
                _lastTicks.Remove(gone);
            }

            foreach (Armed timed in armed.Where(a => a.Key == "minute"))
            {
                _lastTicks.TryAdd(timed.CardId, _parts.Clock.UtcNow);
            }

            foreach ((string key, Armed first) in wanted)
            {
                if (!_watches.ContainsKey(key))
                {
                    changed.AddRange(armed.Where(a => a.Key == key).Select(a => a.CardId));
                    _watches[key] = Start(key, first.Data, reported);
                }
            }
        }

        ended.ForEach(w => w.Dispose());
        late.ForEach(w => w.LookNow());
        changed.ForEach(id => Changed?.Invoke(id));
    }

    /// <summary>Everything here only hands over: the reporting thread never waits.</summary>
    private IDisposable Start(string key, EventElementData data, IReadOnlySet<EventKind> reported)
    {
        void Problem(string? why)
        {
            List<Guid> cards;
            lock (_gate)
            {
                if (why is null ? !_problems.Remove(key) : _problems.GetValueOrDefault(key) == why)
                {
                    return;
                }

                if (why is not null)
                {
                    _problems[key] = why;
                }

                cards = [.. _armed.Where(a => a.Key == key).Select(a => a.CardId)];
            }

            cards.ForEach(id => Changed?.Invoke(id));
        }

        switch (data.Kind)
        {
            case EventKind.AtTime or EventKind.Every:
                return _parts.Time!.EveryMinute(() => Post(TickAsync));
            case EventKind.AgentFinished:
                return new AgentEndings(_parts.Agents!, end => Post(() => AgentEndedAsync(end)));
            case EventKind.TimerEnds or EventKind.ReminderDue:
                return _parts.Time!.Alerts(alert => Post(() => AlertAsync(alert)));
            case EventKind.FileNew or EventKind.FileChanged:
                if (data.Folder.Length == 0)
                {
                    return new Nothing();
                }

                return new FolderEvents(data.Folder, data.Filter, data.Kind == EventKind.FileNew, files =>
                {
                    string where = EventElementCore.FolderName(data.Folder);
                    string what = data.Kind == EventKind.FileNew ? $"added to {where}" : $"changed in {where}";
                    string names = string.Join('\n', files.Names.Select(n => OutsideText.Clean(n, 260)));
                    string title = files.Count == 1 ? $"{OutsideText.Clean(files.Names[0], 150)} {what}" : $"{files.Count:N0} files {what}";
                    Report(key, data.Kind, title, names, files.FirstSign, files.FirstSign);
                }, Problem, _parts.FolderTiming);
            case EventKind.Commit or EventKind.BranchChanged:
                if (data.Folder.Length == 0)
                {
                    _problems[key] = "This pad has no project yet. Link one to the pad, or choose a folder here.";
                    return new Nothing();
                }

                return new ProjectEvents(_parts.Git!, data.Folder, (kind, title, text) => Report(key, kind, title, text, Environment.TickCount64 - GitDelayMs, Environment.TickCount64), Problem);
            case EventKind.BuildFailed or EventKind.ReviewRequested or EventKind.NewIssue:
                RepositoryAddress repository = RepositoryAddress.ParseStored(data.Repository)!;
                return _parts.Repositories!.Watch(repository, data.Kind, page => Looked(key, repository, data.Kind, page), Problem);
            default:
                return _parts.Models!.Listen(reported, seen => Report(key, seen.Kind, seen.Title, string.Empty, Environment.TickCount64, Environment.TickCount64));
        }
    }

    // ---------------------------------------------------------------- what happened

    private void Report(string key, EventKind kind, string title, string text, long from, long to) => Post(() =>
    {
        IReadOnlyList<Guid> chain = ChainBetween(from, to, EventElementCore.IsIdrak(kind));
        foreach (Armed armed in Matching(a => a.Key == key && a.Data.Kind == kind))
        {
            Deliver(armed, title, text, chain);
        }

        return Task.CompletedTask;
    });

    private Task TickAsync()
    {
        DateTimeOffset now = _parts.Clock.UtcNow;
        foreach (Armed armed in Matching(a => a.Key == "minute"))
        {
            DateTimeOffset last;
            lock (_gate)
            {
                last = _lastTicks.GetValueOrDefault(armed.CardId, now);
            }

            if (armed.Data.Kind == EventKind.Every)
            {
                if (now - last < TimeSpan.FromMinutes(armed.Data.Minutes) - TimeSpan.FromSeconds(5))
                {
                    continue;
                }

                Deliver(armed, $"{EventElementCore.Span(armed.Data.Minutes)} passed", string.Empty, []);
            }
            else if (LastTime(armed.Data.At, now) is var due && due > last)
            {
                Deliver(armed, $"It is {armed.Data.At:HH\\:mm}", string.Empty, []);
            }

            lock (_gate)
            {
                _lastTicks[armed.CardId] = now;
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>The last moment, up to <paramref name="now"/>, that this computer's clock showed the time.</summary>
    private static DateTimeOffset LastTime(TimeOnly at, DateTimeOffset now)
    {
        DateTime local = now.LocalDateTime;
        DateTime due = local.Date + at.ToTimeSpan();
        due = due > local ? due.AddDays(-1) : due;
        return new DateTimeOffset(DateTime.SpecifyKind(due, DateTimeKind.Local));
    }

    private Task AlertAsync(ScheduledAlert alert)
    {
        EventKind kind = alert.ItemType == CanvasItemType.Timer ? EventKind.TimerEnds : EventKind.ReminderDue;
        string name = OutsideText.Clean(alert.Title, 100);
        foreach (Armed armed in Matching(a => a.PadId == alert.BoardId && a.Data.Kind == kind && (a.About is null || a.About == alert.ItemId)))
        {
            Deliver(armed, kind == EventKind.TimerEnds ? $"“{name}” ended" : $"“{name}” is due", OutsideText.Clean(alert.Message, 1_000, keepLines: true), []);
        }

        return Task.CompletedTask;
    }

    private void OnHistory(CanvasChangeEvent change)
    {
        if (!_parts.Switches.IsEmpty)
        {
            IReadOnlyList<Guid> chain = HookChain.Current;
            Post(() => HandleStepAsync(change, chain));
        }
    }

    private async Task HandleStepAsync(CanvasChangeEvent step, IReadOnlyList<Guid> chain)
    {
        CanvasChangeSet change = step.Kind == CanvasChangeKind.Undone ? step.Change.Inverse() : step.Change;
        Dictionary<Guid, CanvasItem> before = change.ItemsBefore.DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        Dictionary<Guid, CanvasItem> after = change.ItemsAfter.DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        HashSet<Guid> linesBefore = [.. change.ConnectionsBefore.Select(l => l.Id)];
        HashSet<Guid> linesAfter = [.. change.ConnectionsAfter.Select(l => l.Id)];
        bool isTouched = false;
        foreach (CardSwitch kept in _parts.Switches.All())
        {
            if (before.ContainsKey(kept.Card) && (!after.TryGetValue(kept.Card, out CanvasItem? now) || now.BoardId != kept.PadId || (At(kept, now) is null && await IsWithoutAsync(kept).ConfigureAwait(false))))
            {
                Forget(kept.CardId); // deleted, moved to another pad, or the hook was removed from its card: bringing it back brings it back switched off
                isTouched = true;
                continue;
            }

            if (after.TryGetValue(kept.Card, out now) && kept.IsOn && At(kept, now) is { } at && !IsOn(at)
                && await ReadSwitchedOnAsync(kept.CardId, _closing.Token).ConfigureAwait(false) is null)
            {
                SwitchOff(kept.CardId, "It was changed from outside the card. Look at it and switch it on again.");
                continue;
            }

            List<Guid> gone = [.. kept.Lines.Where(l => linesBefore.Contains(l) && !linesAfter.Contains(l))];
            List<Guid> added = [.. change.ConnectionsAfter.Where(l => (l.SourceItemId == kept.Card || l.TargetItemId == kept.Card) && !kept.Lines.Contains(l.Id)).Select(l => l.Id)];
            bool endsPermission = kept.Permission is { } permission && (gone.Contains(permission.LineId) || ContentDiffers(permission.TargetId));
            if (gone.Count > 0 || added.Count > 0 || endsPermission)
            {
                isTouched = true;
                _parts.Switches.Change(kept.CardId, k => k is null ? null : k with
                {
                    Lines = [.. k.Lines.Except(gone), .. added],
                    Permission = endsPermission ? null : k.Permission
                });
                Changed?.Invoke(kept.CardId);
            }

            DropQuestion(kept.CardId, q => gone.Contains(q.LineId) || (q.Once is null && ContentDiffers(q.TargetId))); // another tab on a Repository card is no other repository
        }

        if (step.Kind == CanvasChangeKind.Applied)
        {
            Dictionary<(Guid, EventKind, Guid?, string?, Guid?, bool), (string, string)?> events = []; // many cards may ask for the same
            foreach (Armed armed in Matching(a => a.Key == "pad" && change.AffectedBoardIds.Contains(a.PadId)))
            {
                Guid? except = armed.About is null ? armed.OnCard : null; // "another card" is not the one the hook is on
                var asked = (armed.PadId, armed.Data.Kind, armed.About, armed.Row, except, armed.LeavesOutPrivate);
                if (!events.TryGetValue(asked, out var happened))
                {
                    events[asked] = happened = PadEvents.Of(change, armed.PadId, armed.Data.Kind, armed.About, armed.Row,
                        c => c.Id != except && !(armed.LeavesOutPrivate && PrivateCards.Has(c.ItemType)));
                }

                if (happened is var (title, text))
                {
                    Deliver(armed, title, text, chain);
                }
            }
        }

        if (isTouched)
        {
            Rearm();
        }

        bool ContentDiffers(Guid id) => before.TryGetValue(id, out CanvasItem? old) && (!after.TryGetValue(id, out CanvasItem? next) || TextOf(next) != TextOf(old));

        string? TextOf(CanvasItem card) => _runners.TryGetValue(card.ItemType, out ICardRunner? runner) ? runner.PermissionTextOf(card) : card.TextContent;
    }

    /// <summary>The stored card has this hook no more. A step can be older than the hook, so the step alone does not say it.</summary>
    private async Task<bool> IsWithoutAsync(CardSwitch kept) =>
        await _parts.Items.GetByIdAsync(kept.Card, _closing.Token).ConfigureAwait(false) is not { } card || At(kept, card) is null;

    private List<Armed> Matching(Func<Armed, bool> wanted)
    {
        lock (_gate)
        {
            return [.. _armed.Where(wanted)];
        }
    }

    private void Deliver(Armed armed, string title, string text, IReadOnlyList<Guid> chain, AgentRunEnd? agent = null)
    {
        var occurrence = new EventOccurrence(armed.PadId, armed.CardId, OutsideText.Clean(title, EventOccurrence.MaxTitle), text, _parts.Clock.UtcNow) { Chain = chain, Agent = agent };
        if (armed.OnCard is null)
        {
            Note(armed.CardId, HappenedKind.Done, occurrence.Title); // a hook on a card says only what it did
        }

        foreach (Guid hook in armed.Hooks)
        {
            if (chain.Contains(hook))
            {
                Note(hook, HappenedKind.Skipped, "Left alone: this hook's own work led here");
            }
            else
            {
                Queue(hook, occurrence);
            }
        }
    }

    private void Note(Guid cardId, HappenedKind kind, string text)
    {
        _parts.Switches.Add(cardId, new Happened(_parts.Clock.UtcNow, OutsideText.Clean(text, 300), kind));
        Changed?.Invoke(cardId);
    }

    private void Forget(Guid cardId)
    {
        _parts.Switches.Change(cardId, _ => null);
        StopWorker(cardId);
        lock (_gate)
        {
            _questions.Remove(cardId);
        }

        Changed?.Invoke(cardId);
    }

    private void DropQuestion(Guid hookId, Func<HookQuestion, bool> isOver)
    {
        lock (_gate)
        {
            if (!_questions.TryGetValue(hookId, out var asked) || !isOver(asked.Question))
            {
                return;
            }

            _questions.Remove(hookId);
            asked.Question.Once?.TrySetResult(false); // the wait for it ends with a no
        }

        Changed?.Invoke(hookId);
    }

    // ---------------------------------------------------------------- hooks

    private void Queue(Guid hookId, EventOccurrence occurrence)
    {
        Worker worker;
        lock (_gate)
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            if (!_workers.TryGetValue(hookId, out worker!))
            {
                worker = new Worker(hookId, RunAsync, _parts.Logger, _closing.Token);
                _workers[hookId] = worker;
            }
        }

        if (!worker.TryAdd(occurrence))
        {
            Note(hookId, HappenedKind.Skipped, $"Left out: {MaxWaiting} events were waiting already");
        }
    }

    private void StopWorker(Guid hookId)
    {
        Worker? worker;
        lock (_gate)
        {
            _workers.Remove(hookId, out worker);
        }

        worker?.Stop();
    }

    private async Task RunAsync(Worker worker, EventOccurrence occurrence, CancellationToken ct)
    {
        Guid hookId = worker.HookId;
        if (await ReadSwitchedOnAsync(hookId, ct).ConfigureAwait(false) is not { } first)
        {
            return;
        }

        HookElementData data = first.Data;
        if (data.Check == HookCheck.Wait && occurrence.At.AddMinutes(data.WaitMinutes) - _parts.Clock.UtcNow is { Ticks: > 0 } wait)
        {
            await _parts.Wait(wait, ct).ConfigureAwait(false);
        }

        // Read again: while it waited, the hook, its lines or its target may have changed.
        if (await ReadSwitchedOnAsync(hookId, ct).ConfigureAwait(false) is not { } hook)
        {
            return;
        }

        data = hook.Data;
        if (hook.OnCard is null && !await IsLinkedAsync(hook.Card, occurrence.EventCardId, ct).ConfigureAwait(false))
        {
            Note(hookId, HappenedKind.Skipped, "The event is not linked any more");
            return;
        }

        if (!PassesCheck(data, occurrence) || data.Action == HookAction.None)
        {
            return; // nothing to say: it was not meant
        }

        if (!worker.MayRun(_parts.Clock.UtcNow))
        {
            string reason = $"More than {MaxRunsPerMinute} runs in a minute, so it switched itself off.";
            Note(hookId, HappenedKind.Failed, reason);
            SwitchOff(hookId, reason);
            return;
        }

        IReadOnlyList<Guid> chain = [.. occurrence.Chain, hookId];
        worker.IsBusy = true;
        Changed?.Invoke(hookId);
        HookOutcome outcome;
        var activity = new Activity(chain, data.Action == HookAction.Run);
        if (activity.IsRun || HookElementCore.UsesModel(data.Action) || data.Check == HookCheck.Ask)
        {
            lock (_gate)
            {
                _activities.Add(activity);
            }
        }

        try
        {
            outcome = await HookChain.RunAsync(chain, () => ActAsync(hook, data, occurrence, chain, ct)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _parts.Logger.LogWarning(ex, "A hook could not do its work.");
            outcome = HookOutcome.Failed("It did not work: " + ex.Message);
        }
        finally
        {
            activity.End();
            worker.IsBusy = false;
        }

        if (!ct.IsCancellationRequested)
        {
            Note(hookId, outcome.Kind, outcome.Text);
        }
    }

    /// <summary>The stored card, when it is still switched on as it is.</summary>
    private async Task<HookAt?> ReadSwitchedOnAsync(Guid cardId, CancellationToken ct)
    {
        for (int i = 0; i < 2; i++)
        {
            if (_parts.Switches.Get(cardId) is not { } kept)
            {
                return null;
            }

            CanvasItem? card = await _parts.Items.GetByIdAsync(kept.Card, ct).ConfigureAwait(false);
            if (card is null)
            {
                Forget(cardId);
                return null;
            }

            if (At(kept, card) is { } at && IsOn(at))
            {
                return at;
            }

            await Task.Delay(300, ct).ConfigureAwait(false); // an edit of the user may be on its way to the storage
        }

        return null;
    }

    private async Task<bool> IsLinkedAsync(CanvasItem hook, Guid eventId, CancellationToken ct)
    {
        IReadOnlyList<Guid> seen = _parts.Switches.Get(hook.Id)?.Lines ?? [];
        return (await _parts.Lines.GetByBoardIdAsync(hook.BoardId, ct).ConfigureAwait(false))
            .Any(l => l.SourceItemId == eventId && l.TargetItemId == hook.Id && seen.Contains(l.Id));
    }

    private bool PassesCheck(HookElementData data, EventOccurrence occurrence)
    {
        DayOfWeek today = _parts.Clock.UtcNow.LocalDateTime.DayOfWeek;
        return data.Check switch
        {
            HookCheck.Contains => occurrence.Title.Contains(data.CheckText, StringComparison.CurrentCultureIgnoreCase) || occurrence.Text.Contains(data.CheckText, StringComparison.CurrentCultureIgnoreCase),
            HookCheck.MondayToFriday => today is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            HookCheck.SundayToThursday => today is not (DayOfWeek.Friday or DayOfWeek.Saturday),
            _ => true
        };
    }

    private async Task<HookOutcome> ActAsync(HookAt hook, HookElementData data, EventOccurrence occurrence, IReadOnlyList<Guid> chain, CancellationToken ct)
    {
        if (hook.OnCard is { UsesModel: true } && PrivateCards.Has(hook.Card.ItemType))
        {
            return HookOutcome.Skipped(CardHookOffers.PrivateReason);
        }

        if (data.Check == HookCheck.Ask)
        {
            (bool? answer, string? problem) = await _parts.Actions.AskAsync(data.CheckText, occurrence, ct).ConfigureAwait(false);
            if (answer != true)
            {
                return answer is null ? HookOutcome.Failed(problem!) : HookOutcome.Skipped("The model said no");
            }

            ct.ThrowIfCancellationRequested();
        }

        HookLinks links = await TargetAsync(hook, ct).ConfigureAwait(false);
        if (HookElementCore.NeedsTarget(data.Action) && links.Target is null)
        {
            return HookOutcome.Failed(hook.OnCard?.ActOn == HookPlace.Picked ? "The chosen card is gone or can't take this" : "No linked card fits this action");
        }

        if (data.Action == HookAction.CreateIssue)
        {
            return await CreateIssueAsync(hook, links, HookActions.WithMessage(occurrence, data), chain, ct).ConfigureAwait(false);
        }

        return data.Action == HookAction.Run
            ? await RunCardAsync(hook, links, occurrence, ct).ConfigureAwait(false)
            : await _parts.Actions.DoAsync(hook.Card, data, links.Target, occurrence, ct, hook.OnCard).ConfigureAwait(false);
    }

    private async Task<HookOutcome> RunCardAsync(HookAt hook, HookLinks links, EventOccurrence occurrence, CancellationToken ct)
    {
        CanvasItem target = links.Target!;
        if (await QuestionAsync(hook, links, ct).ConfigureAwait(false) is not { } question)
        {
            return HookOutcome.Failed($"“{OutsideText.Clean(target.Title, 60)}” can't run now");
        }

        // What the user allowed is exactly what is described now, or it is asked again.
        if (_parts.Switches.Get(hook.Id)?.Permission is not { } permission || permission.Fingerprint != question.Fingerprint)
        {
            lock (_gate)
            {
                _questions[hook.Id] = (question, occurrence);
            }

            return new HookOutcome(HappenedKind.Asked, $"Waits for your yes to run “{OutsideText.Clean(target.Title, 60)}”");
        }

        string input = occurrence.Text.Length == 0 ? occurrence.Title : occurrence.Text;
        CardRunResult result = await _runners[target.ItemType].RunAsync(target, input, ct).ConfigureAwait(false);
        string name = $"“{OutsideText.Clean(target.Title, 60)}”";
        string details = OutsideText.Clean((result.Success ? result.Text : result.Error) ?? string.Empty, 200).Trim();
        return new HookOutcome(result.Success ? HappenedKind.Done : HappenedKind.Failed, (result.Success ? $"Ran {name}" : $"{name} failed") + (details.Length == 0 ? string.Empty : ": " + details));
    }

    /// <summary>Asks as soon as the hook is switched on, so that the first event does not have to wait for it.</summary>
    private async Task AskFirstAsync(HookAt hook)
    {
        HookLinks links = await TargetAsync(hook, _closing.Token).ConfigureAwait(false);
        if (links.Target is not null && await QuestionAsync(hook, links, _closing.Token).ConfigureAwait(false) is { } question
            && IsOn(hook) && _parts.Switches.Get(hook.Id)?.Permission?.Fingerprint != question.Fingerprint)
        {
            lock (_gate)
            {
                _questions.TryAdd(hook.Id, (question, null));
            }

            Changed?.Invoke(hook.Id);
        }
    }

    private async Task<HookQuestion?> QuestionAsync(HookAt hook, HookLinks links, CancellationToken ct)
    {
        CanvasItem target = links.Target!;
        if (await _runners[target.ItemType].DescribeAsync(target, ct).ConfigureAwait(false) is not { Length: > 0 } details)
        {
            return null;
        }

        string fingerprint = AutomationSwitches.HashOf(string.Join('\0', hook.Text, links.LineId, target.Id, _runners[target.ItemType].PermissionTextOf(target), details));
        return new HookQuestion($"Run “{OutsideText.Clean(target.Title, 60)}” whenever the event comes?", details, fingerprint, links.LineId!.Value, target.Id);
    }

    /// <summary>The hooks that were at work in this time, or had just stopped: what shows up then may be their doing.</summary>
    private IReadOnlyList<Guid> ChainBetween(long from, long to, bool isIdrak)
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            _activities.RemoveAll(a => a.Ended is { } ended && now - ended > 120_000);
            return [.. _activities.Where(a => (a.IsRun || isIdrak) && a.Started <= to && (a.Ended is not { } ended || ended + GraceMs >= from)).SelectMany(a => a.Chain).Distinct()];
        }
    }

    /// <summary>A switched-on Event with what it watches.</summary>
    /// <param name="Key">Cards with the same key share a watcher.</param>
    private sealed record Armed(Guid CardId, Guid PadId, EventElementData Data, string Key, IReadOnlyList<Guid> Hooks)
    {
        /// <summary>For a hook on a card: that card. <see cref="Hooks"/> is then the hook itself.</summary>
        public Guid? OnCard { get; init; }

        /// <summary>Only what is about this card counts; null for all of the pad.</summary>
        public Guid? About { get; init; }

        /// <summary>A model reads the text of the event, so what happens to a private card does not count.</summary>
        public bool LeavesOutPrivate { get; init; }

        /// <summary>Only what is about the task with this text counts.</summary>
        public string? Row { get; init; }
    }

    /// <summary>Work of a hook that can show up outside the pad: a run card may write files, a model may report something.</summary>
    private sealed class Activity(IReadOnlyList<Guid> chain, bool isRun)
    {
        private long _ended;

        public bool IsRun => isRun;

        public IReadOnlyList<Guid> Chain => chain;

        public long Started { get; } = Environment.TickCount64;

        public long? Ended => Interlocked.Read(ref _ended) is > 0 and var at ? at : null;

        public void End() => Interlocked.Exchange(ref _ended, Math.Max(1, Environment.TickCount64));
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
            // Nothing is watched yet: the card still misses a folder.
        }
    }

    /// <summary>The events that wait for one hook, worked on one after another.</summary>
    private sealed class Worker
    {
        private readonly Channel<EventOccurrence> _waiting = Channel.CreateBounded<EventOccurrence>(new BoundedChannelOptions(MaxWaiting) { SingleReader = true });
        private readonly CancellationTokenSource _stop;
        private readonly Queue<DateTimeOffset> _runs = [];
        private volatile bool _isBusy;

        public Worker(Guid hookId, Func<Worker, EventOccurrence, CancellationToken, Task> run, ILogger logger, CancellationToken closing)
        {
            HookId = hookId;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(closing);
            CancellationToken ct = _stop.Token;
            using (ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (EventOccurrence occurrence in _waiting.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                        {
                            try
                            {
                                await run(this, occurrence, ct).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                logger.LogWarning(ex, "A hook could not be run.");
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Switched off, or the app closes.
                    }
                }, CancellationToken.None);
            }
        }

        public Guid HookId { get; }

        public bool IsBusy
        {
            get => _isBusy;
            set => _isBusy = value;
        }

        public bool TryAdd(EventOccurrence occurrence) => _waiting.Writer.TryWrite(occurrence);

        /// <summary>Counts this run; false when the last minute already had as many as allowed.</summary>
        public bool MayRun(DateTimeOffset now)
        {
            while (_runs.TryPeek(out DateTimeOffset oldest) && now - oldest >= TimeSpan.FromMinutes(1))
            {
                _runs.Dequeue();
            }

            if (_runs.Count >= MaxRunsPerMinute)
            {
                return false;
            }

            _runs.Enqueue(now);
            return true;
        }

        public void Stop() => _stop.Cancel();
    }
}
