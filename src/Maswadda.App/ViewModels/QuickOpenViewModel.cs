using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels;

public enum QuickOpenKind
{
    Command = 0,
    Element = 1,
    Board = 2,
    Folder = 3,

    /// <summary>"Ask Maswadda: …" — switches Quick Open into the natural-language command mode (S-D2).</summary>
    Ask = 4
}

public sealed record QuickOpenEntry(
    QuickOpenKind Kind,
    string Badge,
    string Title,
    string Subtitle,
    string? ShortcutHint,
    Action ExecuteAction);

// WAVE2-MERGE: B1 rewrites Quick Open (search merge, grouped results). Keep Ask Maswadda as a MODE of it, not a second
// bar: the "?" prefix and the "Ask Maswadda: …" entry (QuickOpenKind.Ask) switch to AskMaswaddaPanel in place of the
// result list; Enter calls Ask.SubmitAsync(), Esc calls Ask.CancelCommand. ">" stays the commands-only filter.

/// <summary>
/// Dynamic Island / VS Code Spotlight &amp; Command Palette overlay (<c>Ctrl+P</c> / <c>Ctrl+Shift+P</c> / <c>Ctrl+K</c>).
/// </summary>
public sealed class QuickOpenViewModel : ObservableObject
{
    /// <summary>Typing this prefix switches Quick Open into Ask Maswadda mode.</summary>
    public const string AskPrefix = "?";

    private readonly INotificationCenter _notifications;
    private readonly List<QuickOpenEntry> _allEntries = [];

    private bool _isOpen;
    private bool _isCommandMode;
    private bool _isAskMode;
    private string _query = string.Empty;
    private QuickOpenEntry? _selectedEntry;

    public QuickOpenViewModel(INotificationCenter notifications, AskMaswaddaViewModel? ask = null)
    {
        _notifications = notifications;
        Ask = ask;
        if (Ask is not null)
        {
            Ask.CloseRequested += (_, _) => Close();
        }

        CloseCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Quick Open", ex));
        ExecuteSelectedCommand = new RelayCommand(ExecuteSelected, () => SelectedEntry is not null, ex => _notifications.ReportCrash("Execute Quick Open", ex));
    }

    public event EventHandler? Opened;

    public ObservableCollection<QuickOpenEntry> FilteredEntries { get; } = [];
    public ICommand CloseCommand { get; }
    public ICommand ExecuteSelectedCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsCommandMode
    {
        get => _isCommandMode;
        private set
        {
            if (SetProperty(ref _isCommandMode, value))
            {
                OnPropertyChanged(nameof(ModePlaceholder));
                OnPropertyChanged(nameof(ModeBadge));
            }
        }
    }

    /// <summary>Natural-language board commands (S-D2); null when the feature is not wired (tests).</summary>
    public AskMaswaddaViewModel? Ask { get; }

    /// <summary>True while Quick Open shows the Ask Maswadda preview instead of results ("?" prefix).</summary>
    public bool IsAskMode
    {
        get => _isAskMode;
        private set
        {
            if (SetProperty(ref _isAskMode, value))
            {
                OnPropertyChanged(nameof(ModePlaceholder));
                OnPropertyChanged(nameof(ModeBadge));
            }
        }
    }

    public string ModeBadge => IsAskMode ? "ASK MASWADDA" : IsCommandMode ? "COMMANDS" : "QUICK OPEN";

    public string ModePlaceholder => IsAskMode
        ? "Describe a change, e.g. colour the selected cards red"
        : IsCommandMode
            ? "Run any command or shortcut (e.g. Export, Theme, Code, Line Numbers)..."
            : Ask is null
                ? "Jump to element, card, scratchpad, or folder... (Type > for commands)"
                : "Jump to a card, pad or folder... (> for commands, ? to ask Maswadda to change this pad)";

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                ApplyFilter();
            }
        }
    }

    public QuickOpenEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value))
            {
                ((RelayCommand)ExecuteSelectedCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public void Open(bool commandMode, IReadOnlyList<QuickOpenEntry> entries)
    {
        _allEntries.Clear();
        if (Ask is not null)
        {
            _allEntries.Add(new QuickOpenEntry(
                QuickOpenKind.Command,
                "ASK",
                "Ask Maswadda…",
                "Describe a change to this pad in plain words; preview it, then run or cancel",
                AskPrefix,
                () => EnterAskMode(string.Empty)));
            if (Ask.LastUndo is { } undo)
            {
                _allEntries.Add(new QuickOpenEntry(
                    QuickOpenKind.Command,
                    "ASK",
                    $"Undo last Ask Maswadda change ({undo.ChangeCount})",
                    undo.Label,
                    null,
                    () => _ = Ask.UndoAsync()));
            }
        }

        _allEntries.AddRange(entries);
        IsCommandMode = commandMode;
        Query = commandMode ? ">" : string.Empty;
        ApplyFilter();
        IsOpen = true;
        Opened?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        IsOpen = false;
        Query = string.Empty;
        IsAskMode = false;
    }

    /// <summary>Switches to Ask Maswadda mode with <paramref name="request"/> as the request text.</summary>
    public void EnterAskMode(string request)
    {
        if (Ask is null)
        {
            return;
        }

        IsOpen = true;
        Query = $"{AskPrefix} {request}".TrimEnd() + (request.Length == 0 ? " " : string.Empty);
        Opened?.Invoke(this, EventArgs.Empty);
    }

    public void MoveSelection(int delta)
    {
        if (FilteredEntries.Count == 0)
        {
            return;
        }

        int currentIndex = SelectedEntry is null ? -1 : FilteredEntries.IndexOf(SelectedEntry);
        int next = currentIndex < 0
            ? 0
            : (currentIndex + delta + FilteredEntries.Count) % FilteredEntries.Count;
        SelectedEntry = FilteredEntries[next];
    }

    public void ExecuteEntry(QuickOpenEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        if (entry.Kind == QuickOpenKind.Ask)
        {
            entry.ExecuteAction();
            return;
        }

        Close();
        try
        {
            entry.ExecuteAction();
        }
        catch (Exception ex)
        {
            _notifications.ReportCrash(entry.Title, ex);
        }
    }

    private void ExecuteSelected() => ExecuteEntry(SelectedEntry ?? FilteredEntries.FirstOrDefault());

    private void ApplyFilter()
    {
        string raw = Query.Trim();
        if (Ask is not null && raw.StartsWith(AskPrefix, StringComparison.Ordinal))
        {
            string request = raw[AskPrefix.Length..].Trim();
            if (!IsAskMode)
            {
                IsAskMode = true;
                Ask.Begin(request);
            }
            else
            {
                Ask.Request = request;
            }

            FilteredEntries.Clear();
            SelectedEntry = null;
            return;
        }

        IsAskMode = false;
        bool filterCommandsOnly = raw.StartsWith('>');
        string term = filterCommandsOnly ? raw[1..].Trim() : raw;

        IEnumerable<QuickOpenEntry> pool = filterCommandsOnly
            ? _allEntries.Where(e => e.Kind == QuickOpenKind.Command)
            : _allEntries;

        if (!string.IsNullOrWhiteSpace(term))
        {
            string[] tokens = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            pool = pool.Where(e => MatchesAllTokens(e, tokens));
        }

        FilteredEntries.Clear();
        foreach (QuickOpenEntry entry in pool.Take(40))
        {
            FilteredEntries.Add(entry);
        }

        // A phrase of two or more words may be a request to change the pad: offer Ask Maswadda for it.
        if (Ask is not null && !filterCommandsOnly && term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2)
        {
            string request = term;
            FilteredEntries.Add(new QuickOpenEntry(
                QuickOpenKind.Ask,
                "ASK",
                $"Ask Maswadda: “{request}”",
                "Preview this change to the pad, then run or cancel (nothing changes until you press Run)",
                "Enter",
                () => EnterAskMode(request)));
        }

        SelectedEntry = FilteredEntries.FirstOrDefault();
    }

    private static bool MatchesAllTokens(QuickOpenEntry entry, string[] tokens)
    {
        foreach (string token in tokens)
        {
            bool match = entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                         || entry.Subtitle.Contains(token, StringComparison.OrdinalIgnoreCase)
                         || entry.Badge.Contains(token, StringComparison.OrdinalIgnoreCase);
            if (!match)
            {
                return false;
            }
        }

        return true;
    }
}
