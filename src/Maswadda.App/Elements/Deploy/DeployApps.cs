using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>A few words between the apps of the list: "9 up to date".</summary>
public sealed class DeployHeading : ObservableObject
{
    private string _text = string.Empty;

    public string Text
    {
        get => _text;
        internal set => SetProperty(ref _text, value);
    }
}

/// <summary>Stands for the lines that are not drawn yet.</summary>
public sealed class DeployMore(ICommand command) : ObservableObject
{
    private string _text = string.Empty;

    public string Text
    {
        get => _text;
        internal set => SetProperty(ref _text, value);
    }

    public ICommand Command { get; } = command;
}

/// <summary>What the list shows. Many changes at once are told as one.</summary>
public sealed class DeployShown : ObservableCollection<object>
{
    private const int MostSingleChanges = 40;

    internal void Show(IReadOnlyList<object> wanted)
    {
        if (Items.SequenceEqual(wanted))
        {
            return;
        }

        HashSet<object> next = [.. wanted], had = [.. Items];
        if (Items.Count(i => !next.Contains(i)) + wanted.Count(i => !had.Contains(i)) > MostSingleChanges)
        {
            Items.Clear();
            ((List<object>)Items).AddRange(wanted);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }

        for (int i = Count - 1; i >= 0; i--)
        {
            if (!next.Contains(this[i]))
            {
                RemoveAt(i);
            }
        }

        // What stays keeps its button and the keyboard; what moves is one move.
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = i < Count && Equals(this[i], wanted[i]) ? i : IndexOf(wanted[i]);
            if (at < 0)
            {
                Insert(i, wanted[i]);
            }
            else if (wanted[i] is DeployRow { HasKeyboard: true })
            {
                for (int by = at; by > i; by--)
                {
                    Move(i, at); // what moves is drawn anew, and would lose the keyboard and a name that is being typed
                }
            }
            else if (at != i)
            {
                Move(at, i);
            }
        }
    }
}

/// <summary>
/// The apps as the card lists them: what does not run first, then what waits or goes on, then what is stopped, and what needs nothing as
/// calm lines. Inside each part they have the order that the user gave them. Nothing changes its place while somebody points at the list,
/// and an app with the keyboard in it stays as it is until the keyboard has left it.
/// </summary>
public sealed class DeployApps : ObservableObject
{
    /// <summary>More open pipelines at once are no overview any more, so the others are lines with their one button.</summary>
    private const int MostOpen = 8;

    /// <summary>So few that there is room for each one's pipeline.</summary>
    private const int FewApps = 3;

    private const int LinesAtFirst = 40;

    private const int LinesAtOnce = 12;

    /// <summary>With fewer apps there is nothing to look for.</summary>
    private const int SearchFrom = 8;

    private readonly DeployElementViewModel _card;
    private readonly DeployHeading _heading = new();
    private readonly DeployMore _more;
    private int _lines = LinesAtFirst;
    private bool _isHeld;
    private string _search = string.Empty;
    private DeployRow? _anchor;

    internal DeployApps(DeployElementViewModel card)
    {
        _card = card;
        _more = new DeployMore(new AsyncRelayCommand(ShowAllAsync, onError: ex => card.Report("Show All", ex)));
        ClearSearchCommand = new RelayCommand(() => Search = string.Empty);
    }

    public DeployShown Shown { get; } = [];

    /// <summary>In names, places, pools and states. It is kept nowhere.</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                _lines = LinesAtFirst;
                OnPropertyChanged(nameof(IsSearching));
                Arrange();
            }
        }
    }

    public bool IsSearching => Search.Length > 0;

    public bool CanSearch => _card.Rows.Count >= SearchFrom || IsSearching;

    public ICommand ClearSearchCommand { get; }

    /// <summary>Stands in place of the apps when none fits.</summary>
    public string EmptyText => IsSearching && Shown.Count == 0 ? $"No app fits “{Search.Trim()}”" : string.Empty;

    internal IReadOnlyList<DeployRow> Chosen => [.. _card.Rows.Where(r => r.IsSelected)];

    /// <summary>Somebody points at the list or has a menu of it open.</summary>
    public bool IsHeld
    {
        get => _isHeld;
        set
        {
            if (_isHeld != value)
            {
                _isHeld = value;
                if (!value)
                {
                    Arrange();
                }
            }
        }
    }

    public void Arrange()
    {
        string[] words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (DeployRow row in _card.Rows)
        {
            row.Settle(IsHeld);
        }

        DeployRow[] rows = [.. _card.Rows.Where(r => words.Length == 0 || r.Fits(words)).OrderBy(r => r.Rank)];
        int opened = 0;
        foreach (DeployRow row in rows)
        {
            row.OpenByItself((_card.Rows.Count <= FewApps || row.Rank < DeployRank.Stopped) && opened++ < MostOpen, IsHeld);
        }

        List<object> shown = [];
        int lines = 0, calm = rows.Count(r => r.Rank == DeployRank.Calm);
        foreach (DeployRow row in rows)
        {
            if (!row.IsOpen && ++lines > _lines)
            {
                continue;
            }

            if (row.Rank == DeployRank.Calm && _card.Rows.Count > FewApps && calm < rows.Length && !shown.Contains(_heading))
            {
                _heading.Text = rows.All(r => r.Rank != DeployRank.Calm || r.IsUpToDate) ? $"{calm} up to date" : calm == 1 ? "1 other" : $"{calm} others";
                shown.Add(_heading);
            }

            shown.Add(row);
        }

        if (lines > _lines)
        {
            _more.Text = $"Show {lines - _lines} more";
            shown.Add(_more);
        }

        Shown.Show(shown);
        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(EmptyText));
    }

    /// <summary>A few at a time, so that the window answers between them.</summary>
    private async Task ShowAllAsync()
    {
        while (_lines < _card.Rows.Count)
        {
            _lines += LinesAtOnce;
            Arrange();
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    /// <summary>Shows an app with its pipeline, also when a search or the rest of a long list hides it.</summary>
    public void Reveal(DeployRow row)
    {
        if (!row.IsOpen)
        {
            row.ToggleOpen();
        }

        if (!Shown.Contains(row))
        {
            Search = string.Empty;
        }

        Arrange();
    }

    /// <summary>The next app above or below in the same part of the list; null at its end.</summary>
    internal DeployRow? Beside(DeployRow row, int by)
    {
        row.SettleNow();
        DeployRow[] part = [.. Shown.OfType<DeployRow>().Where(r => r.Rank == row.Rank)];
        int at = Array.IndexOf(part, row) + by;
        return at >= 0 && at < part.Length && part.Contains(row) ? part[at] : null;
    }

    // ---------------------------------------------------------------- choosing several

    /// <param name="isRange">From the one that was chosen before to this one.</param>
    public void Choose(DeployRow row, bool isRange)
    {
        DeployRow[] rows = [.. Shown.OfType<DeployRow>()];
        if (isRange && _anchor is not null && Array.IndexOf(rows, _anchor) is >= 0 and int from && Array.IndexOf(rows, row) is >= 0 and int to)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].IsSelected = i >= Math.Min(from, to) && i <= Math.Max(from, to);
            }
        }
        else
        {
            row.IsSelected = !row.IsSelected;
            _anchor = row;
        }

        _card.NotifyChosen();
    }

    public void ChooseAll()
    {
        foreach (DeployRow row in Shown.OfType<DeployRow>())
        {
            row.IsSelected = true;
        }

        _card.NotifyChosen();
    }

    /// <returns>False when none was chosen.</returns>
    public bool ChooseNone()
    {
        IReadOnlyList<DeployRow> chosen = Chosen;
        foreach (DeployRow row in chosen)
        {
            row.IsSelected = false;
        }

        _anchor = null;
        _card.NotifyChosen();
        return chosen.Count > 0;
    }
}
