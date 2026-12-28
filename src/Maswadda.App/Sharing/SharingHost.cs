using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Sharing;

/// <summary>Opens the share panel, the Join window and the windows of shared pads, and tells the owner who knocks.</summary>
public sealed class SharingHost(
    MainViewModel main, PadShares shares, IShareTransport transport, IShareAddresses addresses, IJoinLinkRegistration registration, IUiDeliveryBus bus, ISettingsService settings,
    IDateTimeProvider clock, INotificationCenter notifications, IClipboardPort clipboard, IUiStateStore state, ICardGraphRewriter rewriter, IVaultStorageService vault,
    MaswaddaStorageOptions storage, ILogger<PadVisit> logger) : IAsyncDisposable
{
    internal const string NameKey = "sharing.name";

    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<Guid, ShareWindow> _panels = [];
    private readonly HashSet<PadShare> _followed = [];
    private readonly HashSet<Guid> _announced = [];
    private readonly HashSet<Guid> _asking = [];
    private readonly OwnerBoard _board = new(main.Board, shares, bus, notifications);
    private readonly List<SharedPadViewModel> _visits = [];
    private readonly List<OwnerBoard> _windows = [];
    private MainWindow? _mainWindow;
    private JoinWindow? _joinWindow;

    /// <summary>The name typed last, on either side. A saved setting, not something guests or owners can read before a click.</summary>
    public sealed record SharingName(string Name);

    public void Attach(MainWindow mainWindow)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        _mainWindow = mainWindow;
        main.CommandEntryProviders.Add(CommandEntries);
        main.SharePad = pad => _ = GuardAsync(() => OpenPanelAsync(pad, activate: true));
        mainWindow.SharePadButton.Click += (_, _) => ShareActivePad();
        mainWindow.SharedNowButton.Click += (_, _) => ShareActivePad();
        shares.Changed += OnSharesChanged;
        _board.Attach(mainWindow.CanvasControl);

        // While the program still runs, so that guests are told instead of losing the connection.
        mainWindow.Closed += (_, _) => shares.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        _ = Task.Run(() => GuestFolder.DeleteLeftovers(storage.DataDirectory));
        _ = Task.Run(() => JoinLinkPipe.ListenAsync(
            storage.DataDirectory,
            link => bus.RunOnUiAsync(() =>
            {
                _mainWindow?.Activate();
                OpenJoin(link);
            }),
            _closed.Token));
    }

    /// <summary>
    /// A window of its own with a pad of the user: cards that guests type in are held there too, and what the user types in it is
    /// held for the user. Dispose it with the window.
    /// </summary>
    internal IDisposable Follow(BoardViewModel board, UIElement canvas)
    {
        var window = new OwnerBoard(board, shares, bus, notifications);
        window.Attach(canvas);
        _windows.Add(window);
        return new Following(() => _windows.Remove(window));
    }

    private sealed class Following(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    private void ShowHolds()
    {
        foreach (OwnerBoard board in _windows.Prepend(_board))
        {
            board.ShowHolds();
        }
    }

    public IEnumerable<QuickOpenEntry> CommandEntries() =>
    [
        Entry("Share this pad…", "Let teammates on your network see the open pad, live, or change it with you", ShareActivePad),
        Entry("Join a shared pad…", "Open a teammate's pad with the link they sent", () => OpenJoin(null))
    ];

    /// <summary>Opens the Join window, filled with <paramref name="link"/>. Nothing connects before the user clicks Join.</summary>
    public void OpenJoin(string? link) => _ = GuardAsync(async () =>
    {
        string name = await NameAsync();
        _joinWindow?.Close();
        var viewModel = new JoinViewModel(link?.Trim() ?? string.Empty, name, registration, Join);
        _joinWindow = new JoinWindow(viewModel) { Owner = _mainWindow };
        _joinWindow.Closed += (_, _) => _joinWindow = null;
        _joinWindow.Show();
    });

    public async ValueTask DisposeAsync()
    {
        shares.Changed -= OnSharesChanged;
        await _closed.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_visits.ToList().Select(v => v.DisposeAsync().AsTask())).ConfigureAwait(false);
    }

    private static QuickOpenEntry Entry(string title, string description, Action open) =>
        new(QuickOpenKind.Command, "CMD", title, description, null, open) { Group = QuickOpenViewModel.CommandsGroup };

    private void ShareActivePad()
    {
        if (main.Board.ActiveBoard is { } pad)
        {
            _ = GuardAsync(() => OpenPanelAsync(pad.Id, activate: true));
        }
        else
        {
            notifications.Publish("Share pad", "Open a pad first.");
        }
    }

    private async Task OpenPanelAsync(Guid pad, bool activate)
    {
        if (!_panels.TryGetValue(pad, out ShareWindow? panel))
        {
            string name = await NameAsync();
            string title = main.Boards.FirstOrDefault(b => b.Id == pad)?.Title ?? "Pad";
            panel = new ShareWindow(new SharePanelViewModel(pad, title, name, shares, addresses, bus, clipboard.SetText, SaveName, _board.Mirror)) { Owner = _mainWindow, ShowActivated = activate };
            if (_panels.TryAdd(pad, panel))
            {
                panel.Closed += (_, _) => _panels.Remove(pad);
                panel.Show();
            }
        }
        else if (activate)
        {
            panel.Activate();
        }
    }

    private void Join(ShareLink link, string name)
    {
        SaveName(name);
        _joinWindow?.Close();
        var viewModel = new SharedPadViewModel(new PadVisit(transport, link, name, logger), bus, settings, clock, storage.DataDirectory, CopyToOpenPadAsync, clipboard.SetText, new DialogViewModel(bus));

        // Not owned by the main window: a guest wants both side by side.
        var window = new SharedPadWindow(viewModel);
        _visits.Add(viewModel);
        window.JoinAgain += (_, _) => OpenJoin(link.Write());
        window.Closed += (_, _) => _visits.Remove(viewModel);
        window.Show();
        viewModel.Start();
    }

    /// <summary>Puts copies on the open pad, right of its cards, as one step that Undo takes back.</summary>
    private async Task<string> CopyToOpenPadAsync(IReadOnlyList<CopiedCard> cards, IReadOnlyList<SharedLine> lines)
    {
        if (main.Board.ActiveBoard is not { } pad)
        {
            return "Open one of your own pads in Maswadda first.";
        }

        if (cards.Count == 0)
        {
            return "Nothing was copied.";
        }

        Dictionary<Guid, Guid> ids = cards.ToDictionary(c => c.Card.Id, _ => Guid.NewGuid());
        List<CanvasItemViewModel> there = [.. main.Board.Items];
        double x = (there.Count == 0 ? 0 : there.Max(i => i.X + i.Width) + 80) - cards.Min(c => c.Card.X);
        double y = (there.Count == 0 ? 0 : there.Min(i => i.Y)) - cards.Min(c => c.Card.Y);
        var items = new List<CanvasItem>();
        foreach (CopiedCard card in cards)
        {
            string? stored = card.File is null ? null : await vault.SaveBytesAsync(pad.Id, card.Extension!, card.File, _closed.Token);
            SharedCard mapped = card.Card;
            items.Add(SharedCards.ToItem(mapped with { X = mapped.X + x, Y = mapped.Y + y, In = mapped.In is { } panel && ids.TryGetValue(panel, out Guid copy) ? copy : null }, ids[card.Card.Id], pad.Id, clock.UtcNow, stored));
        }

        List<CanvasConnection> copies = [.. lines.Select(l => CanvasConnection.Create(pad.Id, ids[l.From], ids[l.To], clock.UtcNow, l.Label, (Domain.Enums.ConnectionStyle)l.Style))];
        await rewriter.ApplyAsync(new CardGraphEdit("Copy from a shared pad", items, [], copies, []), _closed.Token);
        return $"Copied to “{pad.Title}”: {items.Count} {(items.Count == 1 ? "card" : "cards")}.";
    }

    private void OnSharesChanged() => _ = bus.RunOnUiAsync(() =>
    {
        foreach (BoardListItemViewModel pad in main.Boards)
        {
            if (shares.Of(pad.Id) is { } share && _followed.Add(share))
            {
                share.Changed += () => _ = bus.RunOnUiAsync(() => FollowShare(share));
                _board.Follow(share);
                FollowShare(share);
            }
        }

        _followed.RemoveWhere(s => !s.IsOn);
        ShowHolds();
        ShowSharedNow();
    });

    private void FollowShare(PadShare share)
    {
        foreach (SharePerson person in share.People.Where(p => p.State == SharePersonState.Waiting && _announced.Add(p.Id)))
        {
            string title = main.Boards.FirstOrDefault(b => b.Id == share.BoardId)?.Title ?? "your pad";
            notifications.Publish("Someone wants to join your pad", $"{person.Name} asks to see “{title}”. Allow or deny in the share panel.");

            // Without taking the keyboard from what the owner is doing.
            _ = GuardAsync(() => OpenPanelAsync(share.BoardId, activate: false));
        }

        _asking.IntersectWith(share.People.Where(p => p.AsksControl).Select(p => p.Id).Concat(_followed.Where(s => s != share).SelectMany(s => s.People).Select(p => p.Id)));
        foreach (SharePerson person in share.People.Where(p => p.AsksControl && _asking.Add(p.Id)))
        {
            string title = main.Boards.FirstOrDefault(b => b.Id == share.BoardId)?.Title ?? "your pad";
            notifications.Publish("Someone asks for control", $"{person.Name} would like to change “{title}”. Allow or deny in the share panel.");
            _ = GuardAsync(() => OpenPanelAsync(share.BoardId, activate: false));
        }

        ShowHolds();
        ShowSharedNow();
    }

    /// <summary>A sign that stays in sight while something is shared.</summary>
    private void ShowSharedNow()
    {
        List<PadShare> on = [.. _followed.Where(s => s.IsOn)];
        if (_mainWindow is not null)
        {
            _mainWindow.SharedNowButton.Visibility = on.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            int here = on.Sum(s => s.People.Count(p => p.State == SharePersonState.Here));
            _mainWindow.SharedNowButton.Content = here == 0 ? "Shared" : $"Shared · {here}";
            _mainWindow.SharedNowButton.ToolTip = "Shared now: " + string.Join(", ", on.Select(s => main.Boards.FirstOrDefault(b => b.Id == s.BoardId)?.Title ?? "Pad"));
        }
    }

    private async Task<string> NameAsync() => (await state.LoadAsync<SharingName>(NameKey))?.Name ?? string.Empty;

    private void SaveName(string name) => _ = GuardAsync(() => state.SaveAsync(NameKey, new SharingName(SharedCards.CleanName(name, string.Empty))));

    private async Task GuardAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            notifications.ReportCrash("Shared pads", ex);
        }
    }
}
