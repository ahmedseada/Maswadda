using System.Collections.Concurrent;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Terminal;

/// <summary>
/// The shells of the Terminal cards and the connections of the SSH cards. They belong to the app and not to the window's view of a pad, so one runs on while another
/// pad is open. It ends, with everything it started, with its card, its pad or Maswadda.
/// </summary>
/// <remarks>Nothing that is typed or shown is written to a file or the log.</remarks>
public sealed class TerminalCardSessions : IDisposable
{
    public const double DefaultFontSize = 13;

    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);

    private readonly ShellProfileCatalog _shells;
    private readonly IPseudoTerminalFactory _factory;
    private readonly ICanvasItemRepository _cards;
    private readonly ICanvasChangeHistory _history;
    private readonly ILogger<TerminalCardSessions> _logger;
    private readonly ConcurrentDictionary<Guid, TerminalSession> _sessions = new();
    private readonly ConcurrentDictionary<Guid, double> _fontSizes = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly object _gate = new();
    private bool _isWatching;

    public TerminalCardSessions(
        ShellProfileCatalog shells, IPseudoTerminalFactory factory, ICanvasItemRepository cards, ICanvasChangeHistory history, ILogger<TerminalCardSessions> logger)
    {
        (_shells, _factory, _cards, _history, _logger) = (shells, factory, cards, history, logger);
        history.Changed += OnHistoryChanged;
    }

    /// <summary>The card got another session, or has none any more. Raised on any thread.</summary>
    public event Action<Guid>? Changed;

    /// <summary>The card's session, whose shell may have ended; null when none was started since Maswadda opened.</summary>
    public TerminalSession? Find(Guid card) => _sessions.GetValueOrDefault(card);

    /// <summary>The size of the text, as the user last zoomed it. Like the panel's, it is not stored.</summary>
    public double FontSizeOf(Guid card) => _fontSizes.GetValueOrDefault(card, DefaultFontSize);

    public void SetFontSize(Guid card, double size) => _fontSizes[card] = size;

    /// <summary>The shells of this computer, the app's default first. The first time it looks for them on the disk.</summary>
    public Task<IReadOnlyList<ShellProfile>> ShellsAsync() => Task.Run(() => _shells.Profiles);

    /// <summary>Starts a shell in the card; one that is there ends first. Only for a click or a key of the user in the card.</summary>
    /// <param name="shell">A name of <see cref="TerminalShellKind"/>; the default shell when it is null or not installed.</param>
    /// <param name="folder">The home folder when it is null or gone.</param>
    /// <returns>Null when this computer has no shell.</returns>
    public async Task<TerminalSession?> StartAsync(Guid card, string? shell, string? folder, (int Columns, int Rows) size)
    {
        TerminalSession? session = await Task.Run(() => Start(card, shell, folder, size));
        Changed?.Invoke(card);
        return session;
    }

    /// <summary>Starts another program in the card's terminal; the one that is there ends first. Only for a click of the user in the card.</summary>
    /// <param name="make">Makes the session in the background, without starting it.</param>
    /// <returns>Null while Maswadda closes.</returns>
    public async Task<TerminalSession?> StartAsync(Guid card, Func<IPseudoTerminalFactory, TerminalSession> make)
    {
        TerminalSession? session = await Task.Run(() => Start(card, make(_factory)));
        Changed?.Invoke(card);
        return session;
    }

    private TerminalSession? Start(Guid card, string? shell, string? folder, (int Columns, int Rows) size)
    {
        ShellProfile? profile = _shells.Profiles.FirstOrDefault(p => p.Id == shell) ?? _shells.DefaultProfile;
        if (profile is null)
        {
            return null;
        }

        return Start(card, new TerminalSession(profile, TerminalSessionService.ResolveWorkingDirectory(folder), _factory, columns: size.Columns, rows: size.Rows));
    }

    private TerminalSession? Start(Guid card, TerminalSession session)
    {
        TerminalSession? before;
        lock (_gate)
        {
            if (_closing.IsCancellationRequested)
            {
                session.Dispose();
                return null;
            }

            before = Find(card);
            _sessions[card] = session;
            if (!_isWatching)
            {
                _isWatching = true;
                _ = Task.Run(WatchAsync, CancellationToken.None);
            }
        }

        before?.Dispose();
        session.Start();
        return session;
    }

    /// <summary>Ends the shell of the card with everything it started.</summary>
    public async Task EndAsync(Guid card)
    {
        if (_sessions.TryRemove(card, out TerminalSession? session))
        {
            await Task.Run(session.Dispose);
            Changed?.Invoke(card);
        }
    }

    public void Dispose()
    {
        _history.Changed -= OnHistoryChanged;
        lock (_gate)
        {
            _closing.Cancel();
        }

        foreach (Guid card in _sessions.Keys)
        {
            if (_sessions.TryRemove(card, out TerminalSession? session))
            {
                session.Dispose();
            }
        }
    }

    /// <summary>A card that was deleted ends its shell at once, so an undo finds an ended terminal.</summary>
    private void OnHistoryChanged(CanvasChangeEvent evt)
    {
        if (_sessions.IsEmpty)
        {
            return;
        }

        CanvasChangeSet change = evt.Kind == CanvasChangeKind.Undone ? evt.Change.Inverse() : evt.Change;
        foreach (CanvasItem card in change.ItemsBefore.Where(b => _sessions.ContainsKey(b.Id) && !change.ItemsAfter.Any(a => a.Id == b.Id && IsTerminal(a))))
        {
            _ = EndAsync(card.Id);
        }
    }

    private static bool IsTerminal(CanvasItem? card) => card?.ItemType is CanvasItemType.Terminal or CanvasItemType.Ssh;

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
                    if (!IsTerminal(await _cards.GetByIdAsync(card, _closing.Token).ConfigureAwait(false)))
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
            _logger.LogWarning(ex, "Looking for the cards of running terminals failed.");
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
}
