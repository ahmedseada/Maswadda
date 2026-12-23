using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>A ranked destination pad with Move / Copy buttons.</summary>
public sealed class AutoFileSuggestionViewModel
{
    public AutoFileSuggestionViewModel(AutoFileSuggestion suggestion, Func<AutoFileSuggestion, bool, Task> file)
    {
        Suggestion = suggestion;
        MoveCommand = new AsyncRelayCommand(() => file(suggestion, false));
        CopyCommand = new AsyncRelayCommand(() => file(suggestion, true));
    }

    public AutoFileSuggestion Suggestion { get; }
    public string BoardTitle => Suggestion.BoardTitle;
    public double ScorePercent => Math.Round(Suggestion.Score * 100);
    public string ScoreText => string.Create(CultureInfo.CurrentCulture, $"{Suggestion.Score * 100:0}%");

    public string ReasonText => Suggestion.ClosestCards.Count == 0
        ? $"Matches the pad's name · {CardCountText}"
        : $"Closest: {string.Join(", ", Suggestion.ClosestCards.Select(c => string.Create(CultureInfo.CurrentCulture, $"“\u2068{Shorten(c.Title)}\u2069” ({c.Similarity * 100:0}%)")))} · {CardCountText}";

    public string MoveToolTip => $"Move the card to “{BoardTitle}” (its lines to cards left here are removed; Undo restores everything).";
    public string CopyToolTip => $"Put a copy of the card on “{BoardTitle}” and keep this one.";

    public ICommand MoveCommand { get; }
    public ICommand CopyCommand { get; }

    private string CardCountText => Suggestion.CardCount == 1 ? "1 card" : $"{Suggestion.CardCount} cards";

    private static string Shorten(string title) => title.Length > 28 ? $"{title[..25]}…" : title;
}

/// <summary>The compact "Move to ▸" suggestion shown after a card lands in an Inbox pad.</summary>
public sealed class AutoFilePopupViewModel : ObservableObject
{
    private bool _isOpen;
    private string _title = string.Empty;

    public AutoFilePopupViewModel()
    {
        DismissCommand = new RelayCommand(() => IsOpen = false);
    }

    public ObservableCollection<AutoFileSuggestionViewModel> Suggestions { get; } = [];

    public ICommand DismissCommand { get; }

    /// <summary>Opens the full Auto-file tab for the card.</summary>
    public ICommand? OpenPanelCommand { get; set; }

    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }
}

/// <summary>
/// Auto-file tab (S-D1): ranks the other pads for the selected card by similarity to each pad's content, shows why
/// (closest cards), and moves or copies the card in one undoable click. Optional: suggest automatically when a card
/// lands in a pad named "Inbox" (off by default).
/// </summary>
public sealed class AutoFilePanelViewModel : ObservableObject
{
    private readonly ICanvasIntelligenceHost _host;
    private readonly AutoFileService _autoFile;
    private readonly ISettingsService _settings;

    private Guid? _itemId;
    private string _itemTitle = "No card selected";
    private string _statusText = "Select a card on the canvas, then press Suggest pads.";
    private string _modeText = string.Empty;
    private CancellationTokenSource? _inboxCts;

    public AutoFilePanelViewModel(ICanvasIntelligenceHost host, AutoFileService autoFile, ISettingsService settings)
    {
        _host = host;
        _autoFile = autoFile;
        _settings = settings;
        SuggestForSelectionCommand = new AsyncRelayCommand(
            () => _host.Board.PrimarySelectedItem is { } selected ? SuggestForAsync(selected.Id) : NoSelectionAsync());
        InboxPopup.OpenPanelCommand = new RelayCommand(() =>
        {
            InboxPopup.IsOpen = false;
            if (host is CanvasIntelligenceViewModel drawer)
            {
                drawer.OpenTab(CanvasIntelligenceViewModel.AutoFileTab);
            }
        });
    }

    public ObservableCollection<AutoFileSuggestionViewModel> Suggestions { get; } = [];

    public AutoFilePopupViewModel InboxPopup { get; } = new();

    public ICommand SuggestForSelectionCommand { get; }

    public string ItemTitle
    {
        get => _itemTitle;
        private set => SetProperty(ref _itemTitle, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ModeText
    {
        get => _modeText;
        private set => SetProperty(ref _modeText, value);
    }

    /// <summary>Suggest pads automatically when a card lands in a pad named "Inbox" (persisted; off by default).</summary>
    public bool SuggestOnInboxPaste
    {
        get => _settings.Current.AutoFileSuggestOnInboxPaste;
        set
        {
            if (value == _settings.Current.AutoFileSuggestOnInboxPaste)
            {
                return;
            }

            _ = _settings.SaveAsync(_settings.Current with { AutoFileSuggestOnInboxPaste = value });
            OnPropertyChanged();
        }
    }

    /// <summary>True for the pad that acts as the Inbox (named "Inbox", any case).</summary>
    public static bool IsInboxPad(string? title) =>
        string.Equals(title?.Trim(), "Inbox", StringComparison.OrdinalIgnoreCase);

    public Task SuggestForAsync(Guid itemId) =>
        _host.RunAsync("Ranking pads", async (progress, ct) =>
        {
            AutoFileResult result = await _autoFile.SuggestForItemAsync(itemId, 5, progress, _host.ForcedMode, ct);
            Show(result);
        });

    /// <summary>Debounced Inbox suggestion: waits for the card to settle, then shows the compact popup.</summary>
    public void QueueInboxSuggestion(Guid itemId)
    {
        _inboxCts?.Cancel();
        var cts = new CancellationTokenSource();
        _inboxCts = cts;
        _ = ShowInboxSuggestionAsync(itemId, cts.Token);
    }

    private async Task ShowInboxSuggestionAsync(Guid itemId, CancellationToken ct)
    {
        try
        {
            await Task.Delay(1200, ct);
            AutoFileResult result = await _autoFile.SuggestForItemAsync(itemId, 3, null, _host.ForcedMode, ct);
            if (ct.IsCancellationRequested || result.Suggestions.Count == 0)
            {
                return;
            }

            Show(result);
            InboxPopup.Title = $"File “{result.ItemTitle}” to:";
            InboxPopup.Suggestions.Clear();
            foreach (AutoFileSuggestion s in result.Suggestions)
            {
                InboxPopup.Suggestions.Add(new AutoFileSuggestionViewModel(s, FileAsync));
            }

            InboxPopup.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            // A newer card replaced this one.
        }
        catch (Exception ex) when (ex is CardGraphException or InvalidOperationException)
        {
            // The card disappeared or cannot be read; no suggestion.
        }
    }

    private void Show(AutoFileResult result)
    {
        _itemId = result.ItemId;
        ItemTitle = string.IsNullOrWhiteSpace(result.ItemTitle) ? "Untitled" : result.ItemTitle;
        ModeText = result.StatusMessage;
        Suggestions.Clear();
        foreach (AutoFileSuggestion suggestion in result.Suggestions)
        {
            Suggestions.Add(new AutoFileSuggestionViewModel(suggestion, FileAsync));
        }

        StatusText = result.Message
            ?? $"Best fit: “{result.Suggestions[0].BoardTitle}”. Move sends the card there; Copy keeps it here too.";
    }

    private Task FileAsync(AutoFileSuggestion target, bool copy)
    {
        if (_itemId is not { } itemId)
        {
            return Task.CompletedTask;
        }

        InboxPopup.IsOpen = false;
        return _host.RunAsync(copy ? "Copying card" : "Moving card", async (_, ct) =>
        {
            CardGraphResult result = await _autoFile.FileAsync(itemId, target.BoardId, copy, ct);
            string notes = result.Notes.Count > 0 ? $" {string.Join(" ", result.Notes)}" : string.Empty;
            _host.Notify(
                copy ? "Card copied" : "Card moved",
                $"“{ItemTitle}” {(copy ? "copied" : "moved")} to “{target.BoardTitle}”.{notes} Undo reverts it.",
                ToastSeverity.Success);
            Suggestions.Clear();
            StatusText = copy
                ? $"Copied to “{target.BoardTitle}”."
                : $"Moved to “{target.BoardTitle}”. Select another card to file it.";
            if (!copy)
            {
                _itemId = null;
            }
        });
    }

    private Task NoSelectionAsync()
    {
        StatusText = "Select a card on the canvas first (click it), then press Suggest pads.";
        return Task.CompletedTask;
    }
}
