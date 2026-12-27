using System.Collections.Concurrent;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Tests.Automation;

/// <summary>A real pad (SQLite in a temp folder), the real undo history and the engine, with stand-ins for time, Idrak, the model and the cards that run.</summary>
public sealed class AutomationFixture : IAsyncDisposable
{
    private AgentRuns? _agents;

    private AutomationFixture(ElementBoardHarness pads, Board pad)
    {
        Pads = pads;
        Pad = pad;
    }

    public ElementBoardHarness Pads { get; }

    public Board Pad { get; }

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 6, 16, 12, 0, 0, TimeSpan.Zero)); // a Tuesday

    public ICanvasChangeHistory History { get; private set; } = null!;

    public AutomationEngine Engine { get; private set; } = null!;

    public FakeState State { get; } = new();

    public FakeTime Time { get; } = new();

    public FakeModels Models { get; } = new();

    public FakeModel Model { get; } = new();

    public FakeWindow Window { get; } = new();

    public FakeRunner Runner { get; } = new();

    /// <summary>Only heard when the test puts it into the parts of the engine.</summary>
    public AgentRuns Agents => _agents ??= new AgentRuns(State);

    /// <summary>"When…" in the menus of the cards.</summary>
    public CardHooksHost Hooks { get; } = new();

    public ICanvasItemRepository Items => Pads.Items;

    public IConnectionRepository Lines => Pads.Provider.GetRequiredService<IConnectionRepository>();

    public static async Task<AutomationFixture> CreateAsync(Func<AutomationFixture, AutomationParts, AutomationParts>? change = null, IUiDeliveryBus? uiBus = null)
    {
        var late = new DictionaryServiceProvider();
        ElementBoardHarness pads = await ElementBoardHarness.CreateAsync((_, _) => late, uiBus: uiBus);
        Board pad = await pads.OpenPadAsync();
        var f = new AutomationFixture(pads, pad);
        f.History = new CanvasChangeHistory(f.Items, f.Lines) { ActivePadId = pad.Id };
        f.Engine = f.NewEngine(change);
        await f.Engine.StartAsync();
        f.Engine.SetOpenPads([pad.Id]);
        late.Add(f.Engine).Add<IDateTimeProvider>(f.Clock).Add(f.History).Add(f.Hooks);
        return f;
    }

    public AutomationEngine NewEngine(Func<AutomationFixture, AutomationParts, AutomationParts>? change = null)
    {
        var parts = new AutomationParts(
            new AutomationSwitches(State), Items, Lines, Pads.Provider.GetRequiredService<IBoardRepository>(), History, Clock,
            new HookActions(Items, Lines, History, Clock, Window, Model, Model), NullLogger.Instance)
        {
            Runners = [Runner],
            Time = Time,
            Models = Models,
            FolderTiming = new FolderEventTiming(TimeSpan.FromMilliseconds(60), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(200))
        };
        return new AutomationEngine(change?.Invoke(this, parts) ?? parts);
    }

    public async Task<CanvasItem> AddAsync(CanvasItemType type, string title, string? text, Guid? pad = null, double x = 0)
    {
        CanvasItem card = CanvasItem.Create(pad ?? Pad.Id, type, title, CanvasRect.Create(x, 0, 200, 120), StorageMode.Inline, Clock.UtcNow, text);
        await Items.SaveAsync(card);
        History.Record(new CanvasChangeSet("Add", [], [CanvasItemCopy.Clone(card)], [], []), card.BoardId);
        return card;
    }

    public Task<CanvasItem> AddEventAsync(EventKind kind = EventKind.CardAdded, Func<EventElementData, EventElementData>? more = null)
    {
        var data = new EventElementData { Kind = kind };
        return AddAsync(CanvasItemType.Event, "Event", new EventElementCore(more?.Invoke(data) ?? data).Save());
    }

    public Task<CanvasItem> AddHookAsync(HookAction action = HookAction.Notify, Func<HookElementData, HookElementData>? more = null)
    {
        var data = new HookElementData { Action = action };
        return AddAsync(CanvasItemType.Hook, "Hook", new HookElementCore(more?.Invoke(data) ?? data).Save(), x: 300);
    }

    public async Task<CanvasConnection> ConnectAsync(CanvasItem from, CanvasItem to, bool byGuest = false)
    {
        CanvasConnection line = CanvasConnection.Create(from.BoardId, from.Id, to.Id, Clock.UtcNow);
        await Lines.SaveAsync(line);
        if (byGuest)
        {
            History.ChangedByOthers(from.BoardId, [line.Id], [], "Sara");
        }
        else
        {
            History.Record(new CanvasChangeSet("Link", [], [], [], [line]), from.BoardId);
        }

        return line;
    }

    /// <summary>A change the user makes to a card: saved, and one undo step.</summary>
    public async Task<CanvasItem> ChangeAsync(CanvasItem card, Action<CanvasItem> change)
    {
        CanvasItem before = (await Items.GetByIdAsync(card.Id))!;
        CanvasItem after = CanvasItemCopy.Clone(before);
        change(after);
        await Items.SaveAsync(after);
        History.Record(CanvasChangeSet.Between("Change", [before], [after], [], []), card.BoardId);
        return after;
    }

    public async Task DeleteAsync(CanvasItem card)
    {
        CanvasItem before = (await Items.GetByIdAsync(card.Id))!;
        List<CanvasConnection> lines = [.. (await Lines.GetByBoardIdAsync(card.BoardId)).Where(l => l.SourceItemId == card.Id || l.TargetItemId == card.Id)];
        var change = new CanvasChangeSet("Delete", [before], [], lines, []);
        await CanvasChangeApplier.ApplyAsync(change, Items, Lines);
        History.Record(change, card.BoardId);
    }

    /// <summary>Event → hook (→ target), both switched on.</summary>
    public async Task<(CanvasItem Event, CanvasItem Hook)> ChainAsync(CanvasItem @event, CanvasItem hook, CanvasItem? target = null)
    {
        await ConnectAsync(@event, hook);
        if (target is not null)
        {
            await ConnectAsync(hook, target);
        }

        await Engine.SwitchOnAsync(@event);
        await Engine.SwitchOnAsync(hook);
        await Engine.WhenTakenAsync();
        await Engine.WhenTakenAsync();
        return (@event, hook);
    }

    public AutomationState StateOf(CanvasItem card) => Engine.StateOf(card.Id, card.BoardId, card.TextContent);

    public IReadOnlyList<Happened> Happened(CanvasItem card) => StateOf(card).History;

    public Task UntilAsync(CanvasItem card, int count) => Eventually.TrueAsync(() => Happened(card).Count >= count);

    public async Task<string?> TextAsync(CanvasItem card) => (await Items.GetByIdAsync(card.Id))?.TextContent;

    /// <summary>Long enough for a hook that must not run to have run.</summary>
    public async Task QuietAsync()
    {
        await Engine.WhenTakenAsync();
        await Task.Delay(250);
        await Engine.WhenTakenAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        await Pads.DisposeAsync();
    }
}

public sealed class FakeState : IUiStateStore
{
    private readonly ConcurrentDictionary<string, string> _values = [];

    public int Saves { get; private set; }

    public string? Raw => _values.GetValueOrDefault(AutomationSwitches.StateKey);

    public Task<T?> LoadAsync<T>(string key, CancellationToken ct = default) where T : class => Task.FromResult(ElementJson.Deserialize<T>(_values.GetValueOrDefault(key)));

    public Task SaveAsync<T>(string key, T value, CancellationToken ct = default) where T : class
    {
        Saves++;
        _values[key] = ElementJson.Serialize(value);
        return Task.CompletedTask;
    }
}

public sealed class FakeTime : ITimeSignals
{
    private readonly List<Action> _ticks = [];
    private readonly List<Action<ScheduledAlert>> _alerts = [];

    public int Listeners => _ticks.Count + _alerts.Count;

    public IDisposable EveryMinute(Action tick)
    {
        _ticks.Add(tick);
        return new End(() => _ticks.Remove(tick));
    }

    public IDisposable Alerts(Action<ScheduledAlert> due)
    {
        _alerts.Add(due);
        return new End(() => _alerts.Remove(due));
    }

    public void Tick() => _ticks.ToList().ForEach(t => t());

    public void Alert(ScheduledAlert alert) => _alerts.ToList().ForEach(a => a(alert));
}

public sealed class End(Action end) : IDisposable
{
    public void Dispose() => end();
}

public sealed class FakeModels : IModelEventSource
{
    private Action<ModelEvent>? _seen;

    public IReadOnlySet<EventKind>? Kinds { get; private set; }

    public IDisposable Listen(IReadOnlySet<EventKind> kinds, Action<ModelEvent> seen)
    {
        (Kinds, _seen) = (kinds, seen);
        return new End(() => (Kinds, _seen) = (_seen == seen ? null : Kinds, _seen == seen ? null : _seen));
    }

    public void Report(EventKind kind, string title) => _seen?.Invoke(new ModelEvent(kind, title));
}

public sealed class FakeModel : IAiTextAssistant, ICardLanguagePort
{
    public ConcurrentQueue<AiTextRequest> Requests { get; } = [];

    public string Answer { get; set; } = """{"answer":"yes"}""";

    public TaskCompletionSource? Gate { get; set; }

    public async Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        Requests.Enqueue(request);
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(ct);
        }

        return AiResult<string>.Ok(Answer);
    }

    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) => Task.FromResult(AiResult<string>.Ok("Summary of " + texts[0]));

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Ok("ترجمة"));

    public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) => throw new NotSupportedException();
}

public sealed class FakeWindow : IAutomationWindow
{
    public ConcurrentQueue<string> Notes { get; } = [];

    public Func<Guid, Guid, Task> Commit { get; set; } = (_, _) => Task.CompletedTask;

    public Task CommitEditsAsync(Guid padId, Guid cardId) => Commit(padId, cardId);

    public void Notify(string title, string text, Guid padId, Guid cardId) => Notes.Enqueue(text);

    /// <summary>The switch of the Repository card; null while its pad is closed.</summary>
    public RepositoryControlSwitch? Changes { get; set; }

    public Task<RepositoryControlSwitch?> ChangesOfAsync(Guid padId, Guid cardId) => Task.FromResult(Changes);
}

/// <summary>Code cards "run" here: the text of the card is the command that is shown.</summary>
public sealed class FakeRunner : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.Code;

    public ConcurrentQueue<(string? Text, string? Input)> Runs { get; } = [];

    public Func<CancellationToken, Task>? Work { get; set; }

    public Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default) => Task.FromResult(string.IsNullOrEmpty(card.TextContent) ? null : card.TextContent);

    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        Runs.Enqueue((card.TextContent, input));
        if (Work is { } work)
        {
            await work(ct);
        }

        return CardRunResult.Ok("done");
    }
}
