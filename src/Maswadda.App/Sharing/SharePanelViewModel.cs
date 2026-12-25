using System.Collections.ObjectModel;
using System.Net.Sockets;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>One person in the share panel.</summary>
public sealed record SharePersonRow(Guid Id, string Name, string StateText, bool IsWaiting, string ToolTip);

/// <summary>The share panel of one pad. Everything in it takes effect at once.</summary>
public sealed class SharePanelViewModel : ObservableObject, IDisposable
{
    private readonly PadShares _shares;
    private readonly IUiDeliveryBus _bus;
    private readonly Action<string> _copyText;
    private readonly Action<string> _nameUsed;
    private PadShare? _share;
    private string _ownerName;
    private ShareAddress? _address;
    private string? _problem;
    private string? _copiedLink;

    public SharePanelViewModel(
        Guid boardId, string padTitle, string ownerName, PadShares shares, IShareAddresses addresses, IUiDeliveryBus bus, Action<string> copyText, Action<string> nameUsed)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        BoardId = boardId;
        PadTitle = padTitle;
        _ownerName = ownerName;
        _shares = shares ?? throw new ArgumentNullException(nameof(shares));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _copyText = copyText;
        _nameUsed = nameUsed;
        Addresses = addresses.All();
        _address = Addresses.Count > 0 ? Addresses[0] : null;
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsSharing && Address is not null, Report);
        StopCommand = new AsyncRelayCommand(() => _shares.StopAsync(BoardId), () => IsSharing, Report);
        CopyLinkCommand = new RelayCommand(CopyLink, () => IsSharing, Report);
        NewLinkCommand = new RelayCommand(() => _share?.NewLink(), () => IsSharing, Report);
        AllowCommand = new RelayCommand<Guid>(id => _share?.Allow(id), onError: Report);
        DenyCommand = new RelayCommand<Guid>(id => _share?.Deny(id), onError: Report);
        RemoveCommand = new RelayCommand<Guid>(id => _share?.Remove(id), onError: Report);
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

        List<SharePersonRow> rows = [.. (_share?.People ?? []).OrderBy(p => p.State).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new SharePersonRow(
            p.Id,
            p.Name,
            p.State switch { SharePersonState.Waiting => "wants to look", SharePersonState.Here => "is here, preview only", _ => "is not connected" },
            p.State == SharePersonState.Waiting,
            $"From {p.Address}. The name is what they typed."))];
        if (!rows.SequenceEqual(People))
        {
            People.Clear();
            rows.ForEach(People.Add);
        }

        OnPropertyChanged(string.Empty);
        NotifyCommands(StartCommand, StopCommand, CopyLinkCommand, NewLinkCommand);
    }
}
