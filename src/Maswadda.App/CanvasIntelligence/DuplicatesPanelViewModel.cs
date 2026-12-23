using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>One near-duplicate pair shown side by side with its merge buttons.</summary>
public sealed class DuplicatePairViewModel
{
    public DuplicatePairViewModel(DuplicatePair pair, DuplicatesPanelViewModel owner)
    {
        Pair = pair;
        MergeIntoLeftCommand = new AsyncRelayCommand(() => owner.MergeAsync(this, keepLeft: true), () => pair.CannotMergeIntoLeft is null);
        MergeIntoRightCommand = new AsyncRelayCommand(() => owner.MergeAsync(this, keepLeft: false), () => pair.CannotMergeIntoRight is null);
        DismissCommand = new RelayCommand(() => owner.Dismiss(this));
        ShowLeftCommand = new AsyncRelayCommand(() => owner.ShowAsync(pair.Left));
        ShowRightCommand = new AsyncRelayCommand(() => owner.ShowAsync(pair.Right));
    }

    public DuplicatePair Pair { get; }
    public string LeftTitle => Pair.Left.Title;
    public string RightTitle => Pair.Right.Title;
    public string LeftText => Excerpt(Pair.Left.Text);
    public string RightText => Excerpt(Pair.Right.Text);
    public string LeftPad => $"{Pair.Left.BoardTitle} · {Pair.Left.ItemType}";
    public string RightPad => $"{Pair.Right.BoardTitle} · {Pair.Right.ItemType}";
    public string ScoreText => string.Create(CultureInfo.CurrentCulture, $"{Pair.Score * 100:0}% match");
    public string DetailText => string.Create(
        CultureInfo.CurrentCulture,
        $"Meaning {Pair.Cosine * 100:0}% · shared wording {Pair.Overlap * 100:0}%{(Pair.IsCrossPad ? " · on different pads" : string.Empty)}");
    public string MergeIntoLeftToolTip => Pair.CannotMergeIntoLeft
        ?? $"Keep “{Pair.Left.Title}” and fold the other card into it: text and rows are unioned, lines re-pointed, tasks and colours kept. Undo reverts it.";
    public string MergeIntoRightToolTip => Pair.CannotMergeIntoRight
        ?? $"Keep “{Pair.Right.Title}” and fold the other card into it: text and rows are unioned, lines re-pointed, tasks and colours kept. Undo reverts it.";

    public ICommand MergeIntoLeftCommand { get; }
    public ICommand MergeIntoRightCommand { get; }
    public ICommand DismissCommand { get; }
    public ICommand ShowLeftCommand { get; }
    public ICommand ShowRightCommand { get; }

    private static string Excerpt(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length > 600 ? $"{trimmed[..597]}…" : trimmed;
    }
}

/// <summary>
/// Duplicates tab (L3.15): scan this pad (optionally against every other pad), review pairs side by side with their
/// scores, and merge only on an explicit click plus confirmation. Merges are single undo steps.
/// </summary>
public sealed class DuplicatesPanelViewModel : ObservableObject
{
    private readonly ICanvasIntelligenceHost _host;
    private readonly DuplicateFinderService _finder;
    private readonly HashSet<(Guid, Guid)> _dismissed = [];

    private bool _includeOtherPads;
    private bool _showLooserMatches;
    private Guid? _focusItemId;
    private string _statusText = "Finds cards that say the same thing (by meaning and by shared wording). Nothing is merged without your click.";
    private string _modeText = string.Empty;

    public DuplicatesPanelViewModel(ICanvasIntelligenceHost host, DuplicateFinderService finder)
    {
        _host = host;
        _finder = finder;
        ScanCommand = new AsyncRelayCommand(ScanAsync);
        ClearFocusCommand = new AsyncRelayCommand(() =>
        {
            FocusItemId = null;
            return ScanCoreAsync(null);
        });
    }

    public ObservableCollection<DuplicatePairViewModel> Pairs { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];

    public ICommand ScanCommand { get; }
    public ICommand ClearFocusCommand { get; }

    /// <summary>Also compare this pad's cards with every other pad's cards.</summary>
    public bool IncludeOtherPads
    {
        get => _includeOtherPads;
        set => SetProperty(ref _includeOtherPads, value);
    }

    /// <summary>Use looser thresholds (shows "probably related" pairs too).</summary>
    public bool ShowLooserMatches
    {
        get => _showLooserMatches;
        set => SetProperty(ref _showLooserMatches, value);
    }

    /// <summary>When set, only pairs containing this card are listed.</summary>
    public Guid? FocusItemId
    {
        get => _focusItemId;
        private set
        {
            if (SetProperty(ref _focusItemId, value))
            {
                OnPropertyChanged(nameof(HasFocus));
            }
        }
    }

    public bool HasFocus => FocusItemId is not null;

    public bool HasPairs => Pairs.Count > 0;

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

    public Task ScanAsync() => ScanCoreAsync(FocusItemId);

    /// <summary>Scans this pad and the other pads for duplicates of one card.</summary>
    public Task ScanForCardAsync(Guid itemId)
    {
        IncludeOtherPads = true;
        return ScanCoreAsync(itemId);
    }

    public async Task MergeAsync(DuplicatePairViewModel row, bool keepLeft)
    {
        DuplicateCard survivor = keepLeft ? row.Pair.Left : row.Pair.Right;
        DuplicateCard merged = keepLeft ? row.Pair.Right : row.Pair.Left;
        string where = row.Pair.IsCrossPad ? $" (from pad “{merged.BoardTitle}”)" : string.Empty;
        bool confirmed = await _host.ConfirmAsync(
            "Merge duplicate cards",
            $"Fold “{merged.Title}”{where} into “{survivor.Title}”?\n\nText and list rows are combined, every connection line is re-pointed to the kept card, and task state and colours are kept. Undo reverts it.",
            "Merge");
        if (!confirmed)
        {
            return;
        }

        await _host.RunAsync("Merging cards", async (_, ct) =>
        {
            CardGraphResult result = await _finder.MergeAsync(row.Pair, keepLeft, ct);
            RemovePairsTouching(merged.ItemId);
            string notes = result.Notes.Count > 0 ? $" {string.Join(" ", result.Notes)}" : string.Empty;
            _host.Notify("Cards merged", $"“{merged.Title}” was merged into “{survivor.Title}”.{notes} Undo reverts it.", ToastSeverity.Success);
        });
    }

    public void Dismiss(DuplicatePairViewModel row)
    {
        _dismissed.Add(Key(row.Pair.Left.ItemId, row.Pair.Right.ItemId));
        Pairs.Remove(row);
        OnPropertyChanged(nameof(HasPairs));
    }

    public Task ShowAsync(DuplicateCard card) => _host.ShowCardAsync(card.BoardId, card.ItemId);

    /// <summary>Undo/redo changed cards: drop pairs whose cards were touched (scan again to refresh).</summary>
    public void OnCanvasChanged(CanvasChangeSet change)
    {
        HashSet<Guid> touched = [.. change.ItemsBefore.Select(i => i.Id), .. change.ItemsAfter.Select(i => i.Id)];
        foreach (DuplicatePairViewModel row in Pairs.Where(p => touched.Contains(p.Pair.Left.ItemId) || touched.Contains(p.Pair.Right.ItemId)).ToList())
        {
            Pairs.Remove(row);
        }

        OnPropertyChanged(nameof(HasPairs));
    }

    private Task ScanCoreAsync(Guid? focus)
    {
        if (_host.ActiveBoardId is not { } boardId)
        {
            _host.Notify("Find duplicates", "Open a pad first.");
            return Task.CompletedTask;
        }

        FocusItemId = focus;
        return _host.RunAsync("Finding duplicates", async (progress, ct) =>
        {
            DuplicateScope scope = IncludeOtherPads ? DuplicateScope.ThisPadAndOtherPads : DuplicateScope.ThisPad;
            DuplicateThresholds thresholds = ShowLooserMatches ? DuplicateThresholds.Loose : DuplicateThresholds.Default;
            DuplicateReport report = await _finder.FindAsync(boardId, scope, thresholds, progress, _host.ForcedMode, ct);

            Pairs.Clear();
            foreach (DuplicatePair pair in report.Pairs)
            {
                bool dismissed = _dismissed.Contains(Key(pair.Left.ItemId, pair.Right.ItemId));
                bool focused = focus is null || pair.Left.ItemId == focus || pair.Right.ItemId == focus;
                if (!dismissed && focused)
                {
                    Pairs.Add(new DuplicatePairViewModel(pair, this));
                }
            }

            Notes.Clear();
            foreach (string note in report.Notes)
            {
                Notes.Add(note);
            }

            ModeText = report.StatusMessage;
            string scopeText = IncludeOtherPads ? "this pad and the other pads" : "this pad";
            StatusText = Pairs.Count == 0
                ? $"No near-duplicates found among {report.CardsCompared} card(s) in {scopeText}."
                : $"{Pairs.Count} pair(s) found among {report.CardsCompared} card(s) in {scopeText}. Review each pair; nothing merges without your click.";
            OnPropertyChanged(nameof(HasPairs));
        });
    }

    private void RemovePairsTouching(Guid itemId)
    {
        foreach (DuplicatePairViewModel row in Pairs.Where(p => p.Pair.Left.ItemId == itemId || p.Pair.Right.ItemId == itemId).ToList())
        {
            Pairs.Remove(row);
        }

        OnPropertyChanged(nameof(HasPairs));
    }

    private static (Guid, Guid) Key(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
}
