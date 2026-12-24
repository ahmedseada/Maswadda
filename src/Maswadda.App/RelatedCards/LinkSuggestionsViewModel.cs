using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.App.RelatedCards;

/// <summary>A dotted line between two cards that belong together. It is not saved until it is kept.</summary>
public sealed class SuggestedLinkViewModel(ConnectionViewModel line, double score, ICommand keep, ICommand dismiss)
{
    public ConnectionViewModel Line { get; } = line;
    public ICommand KeepCommand { get; } = keep;
    public ICommand DismissCommand { get; } = dismiss;
    public string ToolTip { get; } =
        $"“\u2068{line.Source.Title}\u2069” and “\u2068{line.Target.Title}\u2069” look related (similarity {score:P0}). Click to keep the line.";
}

/// <summary>
/// Pad ▾ › "Suggest links": dotted lines between the pad's cards that are closest in meaning and not connected yet. A click
/// keeps one as a normal connection (one undo step); the others are only on screen and go away with the pad.
/// </summary>
public sealed class LinkSuggestionsViewModel : ObservableObject
{
    /// <summary>More lines than this would hide the pad.</summary>
    public const int MaxLinks = 12;

    private readonly BoardViewModel _board;
    private readonly IRelatedCardsPort _port;
    private readonly INotificationCenter? _notifications;
    private readonly HashSet<(Guid, Guid)> _dismissed = [];
    private CancellationTokenSource? _running;
    private string? _message;

    public LinkSuggestionsViewModel(BoardViewModel board, IRelatedCardsPort port, INotificationCenter? notifications = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _notifications = notifications;
        SuggestCommand = new AsyncRelayCommand(SuggestAsync, onError: Report, allowReentrancy: true);
        DismissAllCommand = new RelayCommand(Clear, onError: Report);
        _board.PropertyChanged += OnBoardPropertyChanged;
        _board.Items.CollectionChanged += (_, _) => DropOutdated();
        _board.Connections.CollectionChanged += (_, _) => DropOutdated();
        _board.LinkSuggestions = this;
    }

    public ObservableCollection<SuggestedLinkViewModel> Links { get; } = [];

    public ICommand SuggestCommand { get; }

    /// <summary>Removes every suggestion, or stops looking for them.</summary>
    public ICommand DismissAllCommand { get; }

    /// <summary>The bar over the pad: what is going on, what to do, or why there is nothing; null when it is closed.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            SetProperty(ref _message, value);
            OnPropertyChanged(nameof(DismissLabel));
        }
    }

    public string DismissLabel => _running is not null ? "Cancel" : Links.Count > 0 ? "Dismiss all" : "Close";

    public async Task SuggestAsync()
    {
        Clear();
        if (_board.ActiveBoard is not { } pad)
        {
            return;
        }

        using var running = new CancellationTokenSource();
        _running = running;
        Message = "Looking for cards that belong together… The first time takes longer, because every card is read once.";
        try
        {
            // Pairs that are connected or dismissed are among the closest, so room is made for them.
            RelatedPairsResult result = await _port.FindPairsAsync(pad.Id, MaxLinks + _board.Connections.Count + _dismissed.Count, running.Token);
            if (running.IsCancellationRequested)
            {
                return;
            }

            _running = null;
            Show(pad.Id, result.Pairs);
            Message = result.State == RelatedCardsState.Unavailable
                ? $"Links cannot be suggested. {result.Message}"
                : Links.Count == 0 ? "No links to suggest: no two unconnected cards are close enough in meaning." : Count();
        }
        catch (OperationCanceledException)
        {
            // Dismissed, or another pad was opened.
        }
        catch (Exception ex) when (!running.IsCancellationRequested)
        {
            _running = null;
            Message = $"Links cannot be suggested: {ex.Message}";
        }
    }

    /// <summary>Closes the suggestions; false when there were none (Esc then does the next thing).</summary>
    public bool CloseOnEscape()
    {
        bool wasOpen = Message is not null;
        Clear();
        return wasOpen;
    }

    private static (Guid, Guid) PairOf(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);

    private string Count() => Links.Count == 1
        ? "1 suggested link. Click the dotted line or its ✓ to keep it."
        : $"{Links.Count} suggested links. Click a dotted line or its ✓ to keep it.";

    private void Show(Guid padId, IReadOnlyList<RelatedPair> pairs)
    {
        Dictionary<Guid, CanvasItemViewModel> cards = _board.Items.ToDictionary(i => i.Id);
        HashSet<(Guid, Guid)> connected = [.. _board.Connections.Select(c => PairOf(c.Source.Id, c.Target.Id))];
        foreach (RelatedPair pair in pairs)
        {
            (Guid, Guid) key = PairOf(pair.FirstItemId, pair.SecondItemId);
            if (Links.Count == MaxLinks)
            {
                return;
            }

            if (connected.Contains(key) || _dismissed.Contains(key)
                || !cards.TryGetValue(pair.FirstItemId, out CanvasItemViewModel? first) || !cards.TryGetValue(pair.SecondItemId, out CanvasItemViewModel? second))
            {
                continue;
            }

            // Drawn like a connection, but this one is never stored.
            var line = new ConnectionViewModel(CanvasConnection.Create(padId, first.Id, second.Id, DateTimeOffset.UtcNow), first, second);
            SuggestedLinkViewModel link = null!;
            link = new SuggestedLinkViewModel(line, pair.Score,
                new AsyncRelayCommand(() => KeepAsync(link), onError: Report),
                new RelayCommand(() => Dismiss(link), onError: Report));
            Links.Add(link);
        }
    }

    private async Task KeepAsync(SuggestedLinkViewModel link)
    {
        if (!Remove(link))
        {
            return; // a double click
        }

        await _board.RunAsOneStepAsync("Keep a suggested link", async () =>
        {
            await _board.ConnectCardsAsync(link.Line.Source, link.Line.Target);
            return true;
        });
    }

    private void Dismiss(SuggestedLinkViewModel link)
    {
        _dismissed.Add(PairOf(link.Line.Source.Id, link.Line.Target.Id));
        Remove(link);
    }

    private bool Remove(SuggestedLinkViewModel link)
    {
        if (!Links.Remove(link))
        {
            return false;
        }

        link.Line.Dispose();
        Message = Links.Count == 0 ? null : Count();
        return true;
    }

    private void Clear()
    {
        _running?.Cancel();
        _running = null;
        foreach (SuggestedLinkViewModel link in Links)
        {
            link.Line.Dispose();
        }

        Links.Clear();
        Message = null;
    }

    // A card was deleted, or two cards were connected by hand.
    private void DropOutdated()
    {
        if (Links.Count == 0)
        {
            return;
        }

        HashSet<CanvasItemViewModel> cards = [.. _board.Items];
        HashSet<(Guid, Guid)> connected = [.. _board.Connections.Select(c => PairOf(c.Source.Id, c.Target.Id))];
        foreach (SuggestedLinkViewModel link in Links.ToList())
        {
            if (!cards.Contains(link.Line.Source) || !cards.Contains(link.Line.Target) || connected.Contains(PairOf(link.Line.Source.Id, link.Line.Target.Id)))
            {
                Remove(link);
            }
        }
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
        {
            Clear();
        }
    }

    private void Report(Exception ex) => _notifications?.ReportCrash("Suggest Links", ex);
}
