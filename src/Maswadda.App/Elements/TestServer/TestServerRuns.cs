using System.Collections.Concurrent;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.TestServers;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

public enum TestServerState
{
    Stopped,
    Starting,
    Running,
    Failed
}

/// <summary>One start of a card's server and what became of it. Read on any thread.</summary>
public sealed class TestServerSession
{
    internal CancellationTokenSource Stop { get; } = new();

    public TestServerLog Log { get; } = new();

    public TestServerState State { get; internal set; } = TestServerState.Starting;

    /// <summary>What happens while it starts, or why it failed.</summary>
    public string Text { get; internal set; } = "Starting…";

    public ITestServerRun? Run { get; internal set; }
}

/// <summary>
/// The servers of the Test Server cards. They belong to the app and not to the window's view of a pad, so one runs on while another
/// pad is open. It ends, with its box and its copy, with its card, its pad or Maswadda.
/// </summary>
public sealed class TestServerRuns : IDisposable
{
    private const string NginxKey = "test-server-nginx";

    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);

    private readonly ITestServerPort _port;
    private readonly IUiStateStore _state;
    private readonly ICanvasItemRepository _cards;
    private readonly ICanvasChangeHistory _history;
    private readonly ILogger<TestServerRuns> _logger;
    private readonly ConcurrentDictionary<Guid, TestServerSession> _sessions = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private bool _isWatching;

    public TestServerRuns(ITestServerPort port, IUiStateStore state, ICanvasItemRepository cards, ICanvasChangeHistory history, ILogger<TestServerRuns> logger)
    {
        (_port, _state, _cards, _history, _logger) = (port, state, cards, history, logger);
        Switches = new TestServerSwitches(state);
        history.Changed += OnHistoryChanged;
    }

    /// <summary>Something of the card's server changed. Raised on any thread.</summary>
    public event Action<Guid>? Changed;

    /// <summary>What the user of this computer allowed the cards.</summary>
    public TestServerSwitches Switches { get; }

    /// <summary>Null when none was started since Maswadda opened, or it was stopped.</summary>
    public TestServerSession? Find(Guid card) => _sessions.GetValueOrDefault(card);

    /// <summary>What a crash left behind goes. In the background.</summary>
    public Task CleanUpAsync() => _port.CleanUpAsync();

    /// <summary>The folder of the user's nginx, which is a choice for this PC and not part of a card; null when there is none to use.</summary>
    public Task<string?> NginxAsync() => Task.Run(async () =>
        await _state.LoadAsync<NginxFolder>(NginxKey).ConfigureAwait(false) is { Folder: { } folder } && _port.NginxProblem(folder) is null ? folder : null);

    /// <summary>Keeps the folder, or says why it can't be used.</summary>
    public Task<string?> SetNginxAsync(string folder) => Task.Run(async () =>
    {
        if (_port.NginxProblem(folder) is { } problem)
        {
            return problem;
        }

        await _state.SaveAsync(NginxKey, new NginxFolder(folder)).ConfigureAwait(false);
        return null;
    });

    /// <summary>Starts the card's server; one that is there ends first. Only for a click of the user in the card.</summary>
    /// <returns>When it runs, failed or was stopped.</returns>
    public async Task StartAsync(Guid card, TestServerStart start)
    {
        await EndAsync(card).ConfigureAwait(false);
        var session = new TestServerSession();
        lock (_gate)
        {
            if (_closing.IsCancellationRequested || !_sessions.TryAdd(card, session))
            {
                return;
            }

            if (!_isWatching)
            {
                _isWatching = true;
                _ = Task.Run(WatchAsync, CancellationToken.None);
            }
        }

        Changed?.Invoke(card);
        try
        {
            await _port.CleanUpAsync().ConfigureAwait(false);
            ITestServerRun run = await _port.StartAsync(start, session.Log, new Report(text => Say(card, session, text)), session.Stop.Token).ConfigureAwait(false);
            bool isWanted;
            lock (_gate)
            {
                isWanted = Find(card) == session && !session.Stop.IsCancellationRequested;
                if (isWanted)
                {
                    (session.Run, session.State, session.Text) = (run, TestServerState.Running, string.Empty);
                }
            }

            if (!isWanted)
            {
                await Task.Run(run.Dispose).ConfigureAwait(false);
                return;
            }

            _ = FollowAsync(card, session, run);
        }
        catch (OperationCanceledException)
        {
            _ = _sessions.TryRemove(new KeyValuePair<Guid, TestServerSession>(card, session));
        }
        catch (TestServerException ex)
        {
            (session.Text, session.State) = (ex.Message, TestServerState.Failed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A test server could not start.");
            (session.Text, session.State) = ($"It could not start: {ex.Message}", TestServerState.Failed);
        }

        Changed?.Invoke(card);
    }

    /// <summary>Stops the card's server and removes its box. A start that goes on is given up.</summary>
    public async Task EndAsync(Guid card)
    {
        if (Take(card) is { } session)
        {
            await Task.Run(() => End(session)).ConfigureAwait(false);
            Changed?.Invoke(card);
        }
    }

    public void Dispose()
    {
        _history.Changed -= OnHistoryChanged;
        TestServerSession[] all;
        lock (_gate)
        {
            _closing.Cancel();
            all = [.. _sessions.Values];
            _sessions.Clear();
        }

        Parallel.ForEach(all, End);
    }

    private static void End(TestServerSession session)
    {
        session.Stop.Cancel();
        session.Run?.Dispose();
    }

    private TestServerSession? Take(Guid card)
    {
        lock (_gate)
        {
            return _sessions.TryRemove(card, out TestServerSession? session) ? session : null;
        }
    }

    private void Say(Guid card, TestServerSession session, string text)
    {
        if (session.State == TestServerState.Starting && !session.Stop.IsCancellationRequested)
        {
            session.Text = text;
            Changed?.Invoke(card);
        }
    }

    /// <summary>It can end by itself: then the card says why, and its log stays.</summary>
    private async Task FollowAsync(Guid card, TestServerSession session, ITestServerRun run)
    {
        string reason;
        try
        {
            reason = await run.Ended.WaitAsync(session.Stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // it was stopped
        }

        (session.Text, session.State) = (reason, TestServerState.Failed);
        Changed?.Invoke(card);
    }

    /// <summary>A card that was deleted ends its server at once, so an undo finds a stopped one.</summary>
    private void OnHistoryChanged(CanvasChangeEvent evt)
    {
        CanvasChangeSet change = evt.Kind == CanvasChangeKind.Undone ? evt.Change.Inverse() : evt.Change;
        Guid[] gone = [.. change.ItemsBefore.Where(b => b.ItemType == CanvasItemType.TestServer && !change.ItemsAfter.Any(a => a.Id == b.Id && a.ItemType == CanvasItemType.TestServer)).Select(b => b.Id)];
        if (gone.Length == 0)
        {
            return;
        }

        _ = Switches.ForgetAsync(gone);
        foreach (Guid card in gone.Where(_sessions.ContainsKey))
        {
            _ = EndAsync(card);
        }
    }

    /// <summary>For the cards that go without a step in the history: with their pad, or by a guest.</summary>
    private async Task WatchAsync()
    {
        try
        {
            while (HasAny())
            {
                await Task.Delay(CheckEvery, _closing.Token).ConfigureAwait(false);
                foreach (Guid card in _sessions.Keys)
                {
                    if ((await _cards.GetByIdAsync(card, _closing.Token).ConfigureAwait(false))?.ItemType != CanvasItemType.TestServer)
                    {
                        await EndAsync(card).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Maswadda closes.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Looking for the cards of running test servers failed.");
            lock (_gate)
            {
                _isWatching = false;
            }
        }
    }

    private bool HasAny()
    {
        lock (_gate)
        {
            return _isWatching = !_sessions.IsEmpty;
        }
    }

    private sealed record NginxFolder(string? Folder);

    /// <summary>Unlike <see cref="Progress{T}"/> it keeps the order.</summary>
    private sealed class Report(Action<string> say) : IProgress<string>
    {
        void IProgress<string>.Report(string value) => say(value);
    }
}
