using System.Collections.ObjectModel;
using System.Net.Sockets;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>One person in the share panel.</summary>
public sealed record SharePersonRow(Guid Id, string Name, string StateText, bool IsWaiting, bool AsksControl, ShareRight Right, string ToolTip, PadShare Share)
{
    /// <summary>The choice in the row: preview only, or control. It counts at once.</summary>
    public int RightIndex
    {
        get => (int)Right;
        set
        {
            if (value >= 0 && value != (int)Right)
            {
                Share.SetRight(Id, (ShareRight)value);
            }
        }
    }
}

/// <summary>Cards that a guest deleted, which the owner can bring back.</summary>
public sealed record DeletedByGuestRow(Guid Id, string Text);

/// <summary>The share panel of one pad. Everything in it takes effect at once.</summary>
public sealed class SharePanelViewModel : ObservableObject, IDisposable
{
    private readonly PadShares _shares;
    private readonly IUiDeliveryBus _bus;
    private readonly Action<string> _copyText;
    private readonly Action<string> _nameUsed;
    private readonly Action<Guid, CanvasChangeSet>? _broughtBack;
    private PadShare? _share;
    private string _ownerName;
    private ShareAddress? _address;
    private string? _problem;
    private string? _copiedLink;

    public SharePanelViewModel(
        Guid boardId, string padTitle, string ownerName, PadShares shares, IShareAddresses addresses, IUiDeliveryBus bus, Action<string> copyText, Action<string> nameUsed,
        Action<Guid, CanvasChangeSet>? broughtBack = null)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        BoardId = boardId;
        PadTitle = padTitle;
        _ownerName = ownerName;
        _shares = shares ?? throw new ArgumentNullException(nameof(shares));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _copyText = copyText;
        _nameUsed = nameUsed;
        _broughtBack = broughtBack;
        Addresses = addresses.All();
        _address = Addresses.Count > 0 ? Addresses[0] : null;
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsSharing && Address is not null, Report);
        StopCommand = new AsyncRelayCommand(() => _shares.StopAsync(BoardId), () => IsSharing, Report);
        CopyLinkCommand = new RelayCommand(CopyLink, () => IsSharing, Report);
        NewLinkCommand = new RelayCommand(() => _share?.NewLink(), () => IsSharing, Report);
        AllowCommand = new RelayCommand<Guid>(id => _share?.Allow(id), onError: Report);
        DenyCommand = new RelayCommand<Guid>(id => _share?.Deny(id), onError: Report);
        RemoveCommand = new RelayCommand<Guid>(id => _share?.Remove(id), onError: Report);
        GiveControlCommand = new RelayCommand<Guid>(id => _share?.SetRight(id, ShareRight.Control), onError: Report);
        RefuseControlCommand = new RelayCommand<Guid>(id => _share?.SetRight(id, ShareRight.Preview), onError: Report);
        BringBackCommand = new AsyncRelayCommand<object>(p => p is Guid id ? BringBackAsync(id) : Task.CompletedTask, onError: Report);
        _shares.Changed += OnChanged;
        Follow(_shares.Of(boardId));
        Refresh();
    }

    public Guid BoardId { get; }

    public string PadTitle { get; }

    public IReadOnlyList<ShareAddress> Addresses { get; }

    public bool HasSeveralAddresses => Addresses.Count > 1;

    public bool HasNoAddress => Addresses.Count == 0;

    public ObservableCollection<SharePersonRow> People { get; } = [];

    public ICommand StartCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand CopyLinkCommand { get; }

    public ICommand NewLinkCommand { get; }

    public ICommand AllowCommand { get; }

    public ICommand DenyCommand { get; }

    public ICommand RemoveCommand { get; }

    /// <summary>The answers to a guest who asks for control.</summary>
    public ICommand GiveControlCommand { get; }

    public ICommand RefuseControlCommand { get; }

    public ICommand BringBackCommand { get; }

    /// <summary>What guests deleted since Maswadda started, also after the sharing ended.</summary>
    public ObservableCollection<DeletedByGuestRow> Deleted { get; } = [];

    public bool HasDeleted => Deleted.Count > 0;

    public bool IsSharing => _share is not null;

    /// <summary>What guests see; typed by the owner, never taken from Windows.</summary>
    public string OwnerName
    {
        get => _ownerName;
        set => SetProperty(ref _ownerName, value);
    }

    public ShareAddress? Address
    {
        get => _address;
        set => SetProperty(ref _address, value, () => NotifyCommands(StartCommand));
    }

    public string Link => _share?.Link.Write() ?? string.Empty;

    public bool AskFirst
    {
        get => _share?.AskFirst ?? true;
        set
        {
            if (_share is not null)
            {
                _share.AskFirst = value;
            }
        }
    }

    public bool AllowCopy
    {
        get => _share?.AllowCopy ?? false;
        set
        {
            if (_share is not null)
            {
                _share.AllowCopy = value;
            }
        }
    }

    /// <summary>The right of people who join from now on.</summary>
    public int NewPeopleIndex
    {
        get => (int)(_share?.NewPeopleGet ?? ShareRight.Preview);
        set
        {
            if (_share is not null && value >= 0)
            {
                _share.NewPeopleGet = (ShareRight)value;
            }
        }
    }

    public bool HasNoPeople => People.Count == 0;

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public string CopyLinkText => _copiedLink is not null && _copiedLink == Link ? "Copied" : "Copy link";

    public void Dispose()
    {
        _shares.Changed -= OnChanged;
        Follow(null);
    }

    private async Task StartAsync()
    {
        Problem = null;
        _nameUsed(OwnerName);
        await _shares.StartAsync(BoardId, OwnerName, Address!.Address);
    }

    private async Task BringBackAsync(Guid deletion)
    {
        if (await _shares.BringBackAsync(deletion) is { } change)
        {
            _broughtBack?.Invoke(BoardId, change);
        }
    }

    private void CopyLink()
    {
        _copiedLink = Link;
        _copyText(_copiedLink);
        OnPropertyChanged(nameof(CopyLinkText));
    }

    private void Report(Exception ex) => Problem = ex is SocketException
        ? "This address cannot be used right now. The network may have changed: close this window, open it again and pick another address."
        : $"Sharing did not work: {ex.Message}";

    private void OnChanged() => _ = _bus.RunOnUiAsync(Refresh);

    private void Follow(PadShare? share)
    {
        if (_share is not null)
        {
            _share.Changed -= OnChanged;
        }

        _share = share;
        if (share is not null)
        {
            share.Changed += OnChanged;
        }
    }

    private void Refresh()
    {
        if (_shares.Of(BoardId) is var now && now != _share)
        {
            Follow(now);
        }

        PadShare? share = _share;
        List<SharePersonRow> rows = share is null ? [] : [.. share.People.OrderBy(p => p.State).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new SharePersonRow(
            p.Id,
            p.Name,
            p.State switch { SharePersonState.Waiting => "wants to join", SharePersonState.Here => "is here", _ => "is not connected" },
            p.State == SharePersonState.Waiting,
            p is { AsksControl: true, State: not SharePersonState.Waiting },
            p.Right,
            $"From {p.Address}. The name is what they typed.",
            share))];
        if (!rows.SequenceEqual(People))
        {
            People.Clear();
            rows.ForEach(People.Add);
        }

        List<DeletedByGuestRow> deleted = [.. _shares.DeletedByGuests(BoardId).Take(100).Select(d => new DeletedByGuestRow(d.Id, Describe(d)))];
        if (!deleted.SequenceEqual(Deleted))
        {
            Deleted.Clear();
            deleted.ForEach(Deleted.Add);
        }

        OnPropertyChanged(string.Empty);
        NotifyCommands(StartCommand, StopCommand, CopyLinkCommand, NewLinkCommand);
    }

    private static string Describe(GuestDeletion deletion)
    {
        string title = string.IsNullOrWhiteSpace(deletion.Cards[0].Title) ? "Card" : deletion.Cards[0].Title;
        string what = deletion.Cards.Count == 1 ? $"“{title}”" : $"“{title}” and {deletion.Cards.Count - 1} more";
        return $"{deletion.Name} deleted {what} at {deletion.At:t}";
    }
}
