using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels;

public enum QuickOpenKind
{
    Command = 0,
    Element = 1,
    Board = 2,
    Folder = 3
}

public sealed record QuickOpenEntry(
    QuickOpenKind Kind,
    string Badge,
    string Title,
    string Subtitle,
    string? ShortcutHint,
    Action ExecuteAction);

/// <summary>
/// Dynamic Island / VS Code Spotlight &amp; Command Palette overlay (<c>Ctrl+P</c> / <c>Ctrl+Shift+P</c> / <c>Ctrl+K</c>).
/// </summary>
public sealed class QuickOpenViewModel : ObservableObject
{
    private readonly INotificationCenter _notifications;
    private readonly List<QuickOpenEntry> _allEntries = [];

    private bool _isOpen;
    private bool _isCommandMode;
    private string _query = string.Empty;
    private QuickOpenEntry? _selectedEntry;

    public QuickOpenViewModel(INotificationCenter notifications)
    {
        _notifications = notifications;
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

    public string ModeBadge => IsCommandMode ? "COMMANDS" : "QUICK OPEN";

    public string ModePlaceholder => IsCommandMode
        ? "Run any command or shortcut (e.g. Export, Theme, Code, Line Numbers)..."
        : "Jump to element, card, scratchpad, or folder... (Type > for commands)";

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
