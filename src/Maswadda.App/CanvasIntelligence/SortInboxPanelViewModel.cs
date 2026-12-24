using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>One card of the Inbox: its tick, and the pad it would move to.</summary>
public sealed class InboxCardViewModel : ObservableObject
{
    private readonly Action _changed;
    private PadChoice? _selectedPad;
    private bool _isTicked;

    public InboxCardViewModel(InboxCard card, IReadOnlyList<PadChoice> pads, Func<Guid, Task> show, Action changed)
    {
        Card = card;
        Pads = pads;
        _changed = changed;
        _selectedPad = card.Suggestion is { } best ? pads.FirstOrDefault(p => p.Id == best.BoardId) : null;
        _isTicked = card.IsClear && _selectedPad is not null;
        ShowCommand = new AsyncRelayCommand(() => show(card.ItemId));
    }

    public InboxCard Card { get; }

    /// <summary>Every pad the card can go to.</summary>
    public IReadOnlyList<PadChoice> Pads { get; }

    public ICommand ShowCommand { get; }

    public string Title => string.IsNullOrWhiteSpace(Card.Title) ? "Untitled" : Card.Title;

    /// <summary>Why this pad, or why there is no suggestion.</summary>
    public string ReasonText => Card.Suggestion is not { } s
        ? Card.Message ?? string.Empty
        : string.Create(CultureInfo.CurrentCulture, $"{(Card.IsClear ? string.Empty : "Not sure: ")}{s.Score * 100:0}% ")
            + (s.ClosestCards.Count == 0 ? "like the pad's name" : $"like “\u2068{s.ClosestCards[0].Title}\u2069”");

    public bool CanTick => SelectedPad is not null;

    /// <summary>Choosing another pad ticks the card.</summary>
    public PadChoice? SelectedPad
    {
        get => _selectedPad;
        set
        {
            if (SetProperty(ref _selectedPad, value))
            {
                OnPropertyChanged(nameof(CanTick));
                IsTicked = value is not null;
            }
        }
    }

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (SetProperty(ref _isTicked, value && CanTick))
            {
                _changed();
            }
        }
    }
}

/// <summary>
/// "Sort this Inbox" (O13): every card of the open Inbox pad with the pad it fits best and a tick. The ticked cards move
/// together, as one undo step; nothing moves before that.
/// </summary>
public sealed class SortInboxPanelViewModel : ObservableObject
{
    private readonly ICanvasIntelligenceHost _host;
    private readonly AutoFileService _autoFile;
    private string _statusText = string.Empty;

    public SortInboxPanelViewModel(ICanvasIntelligenceHost host, AutoFileService autoFile)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _autoFile = autoFile ?? throw new ArgumentNullException(nameof(autoFile));
        SuggestCommand = new AsyncRelayCommand(SuggestAsync);
        MoveCommand = new AsyncRelayCommand(MoveAsync, () => TickedCount > 0);
        Reset();
    }

    public ObservableCollection<InboxCardViewModel> Cards { get; } = [];

    public ICommand SuggestCommand { get; }

    public ICommand MoveCommand { get; }

    public int TickedCount => Cards.Count(c => c.IsTicked);

    public string MoveLabel => TickedCount == 1 ? "Move 1 card" : $"Move {TickedCount} cards";

    public bool HasCards => Cards.Count > 0;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public Task SuggestAsync()
    {
        if (_host.Board.ActiveBoard is not { } inbox || !AutoFilePanelViewModel.IsInboxPad(inbox.Title))
        {
            Reset();
            return Task.CompletedTask;
        }

        return _host.RunAsync("Sorting the Inbox", async (progress, ct) =>
        {
            InboxSortResult result = await _autoFile.SuggestForPadAsync(inbox.Id, progress, ct);
            if (_host.ActiveBoardId != inbox.Id)
            {
                return;
            }

            Cards.Clear();
            List<PadChoice> pads = [.. result.Pads.Select(p => new PadChoice(p.BoardId, p.Title))];
            foreach (InboxCard card in result.Cards)
            {
                Cards.Add(new InboxCardViewModel(card, pads, id => _host.ShowCardAsync(inbox.Id, id), OnTicksChanged));
            }

            int clear = result.Cards.Count(c => c.IsClear);
            StatusText = result.Message ?? (clear == result.Cards.Count
                ? "Check the pads, then move the ticked cards."
                : $"{clear} of {result.Cards.Count} cards have a clear match and are ticked. Choose a pad for the others, or leave them here.");
            OnTicksChanged();
        });
    }

    /// <summary>Drops the list (another pad was opened).</summary>
    public void Reset()
    {
        Cards.Clear();
        StatusText = "Open the pad named “Inbox”, then choose “Sort this Inbox…” in Pad ▾.";
        OnTicksChanged();
    }

    private Task MoveAsync()
    {
        List<InboxCardViewModel> ticked = [.. Cards.Where(c => c.IsTicked)];
        return _host.RunAsync("Moving cards", async (_, ct) =>
        {
            CardGraphResult result = await _autoFile.FileManyAsync([.. ticked.Select(c => new InboxMove(c.Card.ItemId, c.SelectedPad!.Id))], ct);
            foreach (InboxCardViewModel card in ticked)
            {
                Cards.Remove(card);
            }

            int pads = ticked.Select(c => c.SelectedPad!.Id).Distinct().Count();
            string moved = $"{(ticked.Count == 1 ? "1 card" : $"{ticked.Count} cards")} moved to {(pads == 1 ? "1 pad" : $"{pads} pads")}.";
            _host.Notify("Inbox sorted", $"{moved} {string.Join(" ", result.Notes)} Undo brings them back.".Replace("  ", " ", StringComparison.Ordinal), ToastSeverity.Success);
            StatusText = moved;
            OnTicksChanged();
        });
    }

    private void OnTicksChanged()
    {
        OnPropertyChanged(nameof(TickedCount));
        OnPropertyChanged(nameof(MoveLabel));
        OnPropertyChanged(nameof(HasCards));
        ((AsyncRelayCommand)MoveCommand).NotifyCanExecuteChanged();
    }
}
