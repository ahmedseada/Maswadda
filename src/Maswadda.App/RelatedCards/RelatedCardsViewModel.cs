using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.RelatedCards;

/// <summary>One related card in the list.</summary>
public sealed class RelatedCardRow(RelatedCard card, string padName, ICommand openCommand)
{
    public RelatedCard Card { get; } = card;
    public string Title { get; } = string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Title;
    public string PadName { get; } = padName;
    public string Snippet { get; } = card.Snippet;
    public ICommand OpenCommand { get; } = openCommand;
    public string ToolTip => $"Go to “\u2068{Title}\u2069” on the pad “\u2068{PadName}\u2069” (similarity {Card.Score:P0})";

    public FlowDirection Direction { get; } =
        TextDirectionRules.DetectRightToLeft(card.Title, card.Snippet) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>
/// The "Related cards" part of a card's preview: the five cards of all pads closest in meaning to the open one. It compares
/// only while it is open, in the background, and drops the work when the preview shows another card or closes.
/// </summary>
public sealed class RelatedCardsViewModel : ObservableObject, ICardActionProvider
{
    public const string ActionId = "ai.related";

    private const int Shown = 5;

    private readonly IRelatedCardsPort _port;
    private CanvasItemViewModel? _card;
    private Func<Guid, string?>? _padName;
    private Func<Guid, Guid, Task>? _openCard;
    private Action<CanvasItemViewModel>? _openPreview;
    private CancellationTokenSource? _running;
    private bool _isExpanded;
    private string? _message;

    public RelatedCardsViewModel(IRelatedCardsPort port)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
    }

    public ObservableCollection<RelatedCardRow> Cards { get; } = [];

    /// <summary>Whether the list is open; it stays so from one previewed card to the next.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _ = RefreshAsync();
            }
        }
    }

    /// <summary>What is going on, or why there is no list; null while cards are listed.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>Connects the list to the shell: pad names and opening a card (its open tab, else a new one).</summary>
    public void AttachShell(Func<Guid, string?> padName, Func<Guid, Guid, Task> openCard) => (_padName, _openCard) = (padName, openCard);

    /// <summary>The preview says which card it shows, or null when it closes.</summary>
    internal void AttachPreview(Action<CanvasItemViewModel> openPreview) => _openPreview = openPreview;

    /// <summary>Lists the cards related to <paramref name="card"/> if the list is open; null stops and clears it.</summary>
    public Task ShowForAsync(CanvasItemViewModel? card)
    {
        _card = card;
        return RefreshAsync();
    }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (element.ItemType is CanvasItemType.Secret or CanvasItemType.Frame or CanvasItemType.BoardPortal)
        {
            return;
        }

        actions.Add(new ActionDescriptor(ActionId, "Related Cards", new RelayCommand(() =>
        {
            IsExpanded = true;
            _openPreview?.Invoke(element);
        }))
        {
            Group = ActionGroups.Ai,
            Order = 50,
            RequiresAi = true,
            Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
            ToolTip = "Open the card's preview with the five closest cards from all pads"
        });
    }

    private async Task RefreshAsync()
    {
        _running?.Cancel();
        _running = null;
        Cards.Clear();
        Message = null;
        if (!IsExpanded || _card is not { } card)
        {
            return;
        }

        if (card.ItemType == CanvasItemType.Secret)
        {
            Message = "Secret cards are never read, so there is nothing to compare.";
            return;
        }

        using var running = new CancellationTokenSource();
        _running = running;
        Message = "Comparing with the cards on all pads… The first time takes longer, because every card is read once.";
        try
        {
            RelatedCardsResult result = await _port.FindForCardAsync(card.Id, Shown, ct: running.Token);
            if (running.IsCancellationRequested)
            {
                return;
            }

            foreach (RelatedCard related in result.Cards)
            {
                Cards.Add(new RelatedCardRow(related, _padName?.Invoke(related.BoardId) ?? "another pad",
                    new AsyncRelayCommand(() => _openCard?.Invoke(related.BoardId, related.ItemId) ?? Task.CompletedTask)));
            }

            Message = result.State switch
            {
                RelatedCardsState.Unavailable => result.Message,
                RelatedCardsState.NothingToCompare => "This card has no text to compare.",
                _ => Cards.Count == 0 ? "No other card is close enough in meaning." : null
            };
        }
        catch (OperationCanceledException)
        {
            // Another card or a closed list: nothing to show.
        }
        catch (Exception ex)
        {
            Message = $"Related cards could not be found: {ex.Message}";
        }
        finally
        {
            if (_running == running)
            {
                _running = null;
            }
        }
    }
}
