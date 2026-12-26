using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>What a <see cref="FolderTreeViewModel"/> leaves to the one that shows it.</summary>
public interface IFolderTreeHost
{
    /// <summary>The right-click menu of a file or folder.</summary>
    IReadOnlyList<ActionDescriptor> ActionsFor(FolderRow row);

    /// <summary>A double-click or Enter on a file.</summary>
    Task OpenFileAsync(FolderRow row);

    /// <summary>"Open": shows the folder in Explorer.</summary>
    Task OpenFolderAsync(FolderRow folder);
}

/// <summary>One line under the list, with what can be done about it.</summary>
public sealed record FolderNotice(string Text, string? Label = null, ICommand? Command = null);

public enum FolderRowKind
{
    Entry = 0,
    Loading = 1,

    /// <summary>What is wrong with the folder above it, or that it is empty.</summary>
    Note = 2,

    /// <summary>Shows more of a long folder.</summary>
    More = 3
}

/// <summary>A row of the folder view. A folder keeps its row, so what was open in it stays open.</summary>
public sealed class FolderRow : ObservableObject
{
    public const int FirstPage = 200;
    public const int NextPage = 1000;

    private readonly Dictionary<string, FolderRow> _known = new(StringComparer.Ordinal);
    private FolderRow? _extra;
    private FolderRow? _more;
    private FolderEntry _entry;
    private string _text = string.Empty;
    private double _indent;
    private bool _isOpen;

    public FolderRow(string path, FolderRow? parent, FolderEntry entry)
    {
        Path = path;
        Parent = parent;
        _entry = entry;
    }

    private FolderRow(FolderRow parent, FolderRowKind kind)
        : this(parent.Path, parent, new FolderEntry(string.Empty, false, 0, 0, default))
    {
        Kind = kind;
    }

    public FolderRowKind Kind { get; }

    public string Path { get; }

    public FolderRow? Parent { get; }

    public FolderEntry Entry
    {
        get => _entry;
        private set
        {
            if (SetProperty(ref _entry, value))
            {
                OnPropertyChanged(nameof(ToolTip));
            }
        }
    }

    public bool IsEntry => Kind == FolderRowKind.Entry;

    public bool IsFolder => Entry.IsFolder;

    /// <summary>The name, and what typing a letter looks for. Other rows show <see cref="Text"/>.</summary>
    public string Name => Entry.Name;

    /// <summary>What a row that is no entry says; for a search result, the folder it is in.</summary>
    public string Text { get => _text; internal set => SetProperty(ref _text, value); }

    public string IconKey => IsFolder ? "IconFolder"
        : FileTypeClassifier.ClassifyFile(Name).Type is var type && type == CanvasItemType.File && CodeLanguageDetector.FromExtension(Name) != CodeLanguageDetector.PlainText ? "IconCode"
        : ElementRegistry.Default.Get(type).IconKey;

    public string? ToolTip => !IsEntry ? null
        : IsFolder ? $"{Path}{(Entry.IsLink ? "\nA link to another folder" : string.Empty)}{Changed}"
        : $"{Path}\n{Size(Entry.Size)}{Changed}";

    public double Indent { get => _indent; private set => SetProperty(ref _indent, value); }

    public bool IsOpen { get => _isOpen; internal set => SetProperty(ref _isOpen, value); }

    /// <summary>What the folder holds; null before it was read.</summary>
    internal FolderListing? Listing { get; private set; }

    internal IReadOnlyList<FolderRow> Children { get; private set; } = [];

    internal int Shown { get; private set; } = FirstPage;

    /// <summary>The read that goes on: one at a time, so a disk that hangs holds one thread per folder.</summary>
    internal Task<FolderListing>? Reading { get; set; }

    internal void Apply(FolderListing listing)
    {
        Listing = listing;
        if (_known.Count > listing.Entries.Count + NextPage)
        {
            HashSet<string> names = [.. listing.Entries.Select(e => e.Name)];
            foreach (string gone in _known.Keys.Where(k => !names.Contains(k)).ToList())
            {
                _known.Remove(gone);
            }
        }

        ShowChildren();
    }

    internal void ShowMore()
    {
        Shown += NextPage;
        ShowChildren();
    }

    /// <summary>The row of <paramref name="entry"/> in this folder.</summary>
    internal FolderRow Child(FolderEntry entry)
    {
        if (!_known.TryGetValue(entry.Name, out FolderRow? row) || row.IsFolder != entry.IsFolder)
        {
            _known[entry.Name] = row = new FolderRow(System.IO.Path.Combine(Path, entry.Name), this, entry);
        }

        row.Entry = entry;
        return row;
    }

    /// <summary>Adds what is seen of this folder to <paramref name="rows"/>.</summary>
    internal void AddTo(List<FolderRow> rows, int level)
    {
        foreach (FolderRow child in Children)
        {
            child.Indent = level * 14;
            rows.Add(child);
            if (child.IsOpen)
            {
                child.AddTo(rows, level + 1);
            }
        }

        if (Listing is null)
        {
            rows.Add(Extra(FolderRowKind.Loading, string.Empty, level));
        }
        else if (Listing.Problem is { } problem)
        {
            rows.Add(Extra(FolderRowKind.Note, problem, level));
        }
        else if (Children.Count == 0)
        {
            rows.Add(Extra(FolderRowKind.Note, Listing.Hidden == 0 ? "Empty" : $"Nothing but {Listing.Hidden:N0} hidden", level));
        }
        else if (Listing.Entries.Count > Children.Count)
        {
            _more ??= new FolderRow(this, FolderRowKind.More);
            _more.Text = $"… {Listing.Entries.Count - Children.Count:N0}{(Listing.IsCut ? "+" : string.Empty)} more";
            _more.Indent = level * 14;
            rows.Add(_more);
        }
        else if (Listing.IsCut)
        {
            rows.Add(Extra(FolderRowKind.Note, $"Only the first {FolderDisk.MaxEntries:N0} are listed.", level));
        }
    }

    private void ShowChildren() => Children = [.. Listing!.Entries.Take(Shown).Select(Child)];

    private FolderRow Extra(FolderRowKind kind, string text, int level)
    {
        if (_extra?.Kind != kind)
        {
            _extra = new FolderRow(this, kind);
        }

        _extra.Text = text;
        _extra.Indent = level * 14;
        return _extra;
    }

    private string Changed => Entry.ChangedUtc == default ? string.Empty : $"\nChanged {Entry.ChangedUtc.ToLocalTime():g}";

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes:N0} bytes" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:N0} KB" : $"{bytes / 1024.0 / 1024.0:N1} MB";
}

/// <summary>The rows of a list. Many changes at once are told as one, as a list with thousands of single ones would hold up the window.</summary>
public sealed class FolderRows : ObservableCollection<FolderRow>
{
    private const int MostSingleChanges = 60;

    /// <summary>Before and after <see cref="Show"/>, for the list to keep its place.</summary>
    public event Action? Changing;

    public event Action? Changed;

    internal void Show(IReadOnlyList<FolderRow> rows)
    {
        if (Items.SequenceEqual(rows))
        {
            return;
        }

        Changing?.Invoke();
        HashSet<FolderRow> wanted = [.. rows], had = [.. Items];
        int changes = Items.Count(r => !wanted.Contains(r)) + rows.Count(r => !had.Contains(r));
        if (changes <= MostSingleChanges && Items.Where(wanted.Contains).SequenceEqual(rows.Where(had.Contains)))
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(this[i]))
                {
                    RemoveAt(i);
                }
            }

            for (int i = 0; i < rows.Count; i++)
            {
                if (i >= Count || this[i] != rows[i])
                {
                    Insert(i, rows[i]);
                }
            }
        }
        else
        {
            Items.Clear();
            foreach (FolderRow row in rows)
            {
                Items.Add(row);
            }

            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        Changed?.Invoke();
    }
}

/// <summary>
/// A small Explorer of one folder: opens folders in place, browses into them, never above the first one, and finds names in
/// them. It only reads, only while it is <see cref="Activate"/>d, and never on the window's thread. What it lists is kept
/// nowhere: not in the card, not in the search index, not in an export.
/// </summary>
public sealed class FolderTreeViewModel : ObservableObject
{
    public const int MaxResults = 200;

    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan BatchPause = TimeSpan.FromMilliseconds(100);

    private readonly IFolderDisk _disk;
    private readonly IFolderTreeHost? _host;
    private readonly QuickOpenMatcher _matcher;
    private readonly TimeSpan _patience;
    private readonly Stack<FolderRow> _back = new();
    private FolderRow _current;
    private FolderRow? _selected;
    private FolderRow? _selectedResult;
    private FolderNotice? _notice;
    private FolderWatcher? _watcher;
    private CancellationTokenSource _active = new();
    private CancellationTokenSource? _search;
    private Task _searching = Task.CompletedTask;
    private string _query = string.Empty;
    private string _searchState = string.Empty;
    private int _viewers;
    private bool _isSearchOpen;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isRefreshDue;
    private bool _showHidden;

    public FolderTreeViewModel(string path, IFolderDisk disk, IFolderTreeHost? host = null, ITextSearchMatcherPort? matcher = null, TimeSpan? patience = null)
    {
        _disk = disk;
        _host = host;
        _matcher = new QuickOpenMatcher(matcher ?? QuickOpenViewModel.PlainMatcher);
        _patience = patience ?? FolderDisk.Patience;
        string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        Root = _current = new FolderRow(path, null, new FolderEntry(name.Length == 0 ? path : name, true, FileAttributes.Directory, 0, default));
        BackCommand = new RelayCommand(() => Go(_back.Pop(), remember: false), () => _back.Count > 0);
        UpCommand = new RelayCommand(Up, () => IsBelowRoot);
        RootCommand = new RelayCommand(() => Go(Root), () => IsBelowRoot);
        ToggleCommand = new RelayCommand<FolderRow>(Toggle);
        MoreCommand = new RelayCommand<FolderRow>(ShowMore);
        SearchCommand = new RelayCommand(() => IsSearchOpen = !IsSearchOpen);
        OpenCommand = new AsyncRelayCommand(() => _host?.OpenFolderAsync(_current) ?? Task.CompletedTask);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
    }

    public FolderRow Root { get; }

    /// <summary>The folder whose content is listed.</summary>
    public FolderRow Current => _current;

    public FolderRows Rows { get; } = new();

    public FolderRows Results { get; } = new();

    public FolderRow? Selected { get => _selected; set => SetProperty(ref _selected, value); }

    public FolderRow? SelectedResult { get => _selectedResult; set => SetProperty(ref _selectedResult, value); }

    public ICommand BackCommand { get; }

    public ICommand UpCommand { get; }

    public ICommand RootCommand { get; }

    /// <summary>The arrow: opens or closes a folder in place.</summary>
    public ICommand ToggleCommand { get; }

    public ICommand MoreCommand { get; }

    public ICommand SearchCommand { get; }

    /// <summary>Opens the present folder in Explorer.</summary>
    public ICommand OpenCommand { get; }

    public ICommand DismissNoticeCommand { get; }

    public bool IsBelowRoot => _current != Root;

    public bool CanGoBack => _back.Count > 0;

    /// <summary>The folder above the present one, when that is not the first one: the "…" of the path line.</summary>
    public string? Between => _current.Parent is { } parent && parent != Root ? parent.Path : null;

    /// <summary>The first folder's place, short enough for one line.</summary>
    public string Where
    {
        get
        {
            string[] parts = Root.Path.TrimEnd('\\', '/').Split('\\', '/');
            return parts.Length <= 4 ? Root.Path : $"{parts[0]}\\…\\{parts[^2]}\\{parts[^1]}";
        }
    }

    /// <summary>The first read of a folder takes its time.</summary>
    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }

    /// <summary>What is wrong with the present folder, instead of its content.</summary>
    public string? Problem => _current.Listing?.Problem;

    public FolderNotice? Notice { get => _notice; set => SetProperty(ref _notice, value); }

    /// <summary>For this session only.</summary>
    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value))
            {
                _ = RefreshAsync();
                StartSearch();
            }
        }
    }

    public int HiddenCount => _current.Listing?.Hidden ?? 0;

    /// <summary>Told after every read of the first folder.</summary>
    public event Action? RootRead;

    // ---------------------------------------------------------------- on and off the screen

    /// <summary>The view is on the screen: reads the folder, and follows its changes.</summary>
    public void Activate()
    {
        if (_viewers++ == 0)
        {
            _active = new CancellationTokenSource();
            Watch();
            _ = RefreshAsync();
        }
    }

    /// <summary>The view left the screen: nothing is read or watched any more.</summary>
    public void Deactivate()
    {
        if (_viewers == 0 || --_viewers > 0)
        {
            return;
        }

        _active.Cancel();
        _search?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
        IsLoading = false;
    }

    /// <summary>Reads the present folder and the open ones in it again. What is open, selected and in view stays.</summary>
    public async Task RefreshAsync()
    {
        if (_viewers == 0 || _isRefreshing)
        {
            _isRefreshDue = _viewers > 0;
            return;
        }

        _isRefreshing = true;
        try
        {
            do
            {
                _isRefreshDue = false;
                CancellationToken ct = _active.Token;
                var folders = new Queue<FolderRow>([_current]);
                while (folders.TryDequeue(out FolderRow? folder) && await ReadAsync(folder, ct))
                {
                    foreach (FolderRow open in folder.Children.Where(c => c is { IsFolder: true, IsOpen: true }))
                    {
                        folders.Enqueue(open);
                    }
                }
            }
            while (_isRefreshDue && _viewers > 0);
        }
        catch (OperationCanceledException)
        {
            // Off the screen again, or in another folder, which is read next.
        }
        finally
        {
            _isRefreshing = false;
        }

        if (_isRefreshDue && _viewers > 0)
        {
            _ = RefreshAsync();
        }
    }

    // ---------------------------------------------------------------- going around

    /// <summary>A double-click or Enter: browses into a folder, opens a file.</summary>
    public async Task OpenAsync(FolderRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Notice = null;
        if (row.Kind == FolderRowKind.More)
        {
            ShowMore(row);
        }
        else if (row.IsEntry && row.IsFolder)
        {
            // A search result has its own row; the tree knows the folder by its place.
            FolderRow folder = InTree(row);
            IsSearchOpen = false;
            Go(folder);
        }
        else if (row.IsEntry && _host is not null)
        {
            await _host.OpenFileAsync(row);
        }
    }

    public void Up()
    {
        if (_current.Parent is { } parent)
        {
            FolderRow from = _current;
            Go(parent);
            Selected = Rows.Contains(from) ? from : null;
        }
    }

    public void Toggle(FolderRow? row)
    {
        if (row is not { IsEntry: true, IsFolder: true })
        {
            return;
        }

        row.IsOpen = !row.IsOpen;
        if (!row.IsOpen && IsUnder(Selected, row))
        {
            Selected = row;
        }

        ShowRows();
        if (row.IsOpen)
        {
            _ = ReadGuardedAsync(row);
        }
    }

    public IReadOnlyList<ActionDescriptor> ActionsFor(FolderRow row) => row.IsEntry && _host is not null ? _host.ActionsFor(row) : [];

    private void ShowMore(FolderRow? row)
    {
        if (row is { Kind: FolderRowKind.More, Parent: { } folder })
        {
            int first = folder.Children.Count;
            folder.ShowMore();
            ShowRows();
            Selected = folder.Children.ElementAtOrDefault(first);
        }
    }

    private void Go(FolderRow folder, bool remember = true)
    {
        if (folder == _current)
        {
            return;
        }

        if (remember)
        {
            _back.Push(_current);
        }

        _current = folder;
        Selected = null;
        Notice = null;
        IsSearchOpen = false;
        IsLoading = _viewers > 0 && folder.Listing is null;
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(IsBelowRoot));
        OnPropertyChanged(nameof(Between));
        OnPropertyChanged(nameof(CanGoBack));
        NotifyCommands(BackCommand, UpCommand, RootCommand);
        ShowRows();
        if (_viewers > 0)
        {
            // The reads of the folder that was left end here.
            _active.Cancel();
            _active = new CancellationTokenSource();
            Watch();
            _ = RefreshAsync();
        }
    }

    private FolderRow InTree(FolderRow row)
    {
        if (row.Parent is not null || row == Root)
        {
            return row;
        }

        string from = System.IO.Path.TrimEndingDirectorySeparator(Root.Path);
        FolderRow folder = Root;
        foreach (string name in row.Path[from.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            folder = folder.Child(folder.Listing?.Entries.FirstOrDefault(e => e.Name == name) ?? row.Entry with { Name = name });
        }

        return folder;
    }

    private static bool IsUnder(FolderRow? row, FolderRow folder)
    {
        for (FolderRow? at = row?.Parent; at is not null; at = at.Parent)
        {
            if (at == folder)
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- reading

    private static IEnumerable<FolderRow> OpenFolders(FolderRow folder) =>
        folder.Children.Where(c => c is { IsFolder: true, IsOpen: true }).SelectMany(OpenFolders).Prepend(folder);

    private async Task ReadGuardedAsync(FolderRow folder)
    {
        try
        {
            await ReadAsync(folder, _active.Token);
        }
        catch (OperationCanceledException)
        {
            // Left meanwhile.
        }
    }

    /// <summary>False when the disk does not answer.</summary>
    private async Task<bool> ReadAsync(FolderRow folder, CancellationToken ct)
    {
        FolderListing? listing;
        IsLoading = _current.Listing is null;
        try
        {
            bool showHidden = ShowHidden;
            if (folder.Reading is { IsCompleted: false } before)
            {
                await Task.WhenAny(before, Task.Delay(_patience, ct));
                ct.ThrowIfCancellationRequested();
                listing = before.IsCompleted ? null : NoAnswer;
            }
            else
            {
                listing = null;
            }

            if (listing is null)
            {
                Task<FolderListing> reading = folder.Reading = FolderDisk.RunAsync(() => _disk.Read(folder.Path, showHidden, ct));
                try
                {
                    listing = await reading.WaitAsync(_patience, ct);
                }
                catch (TimeoutException)
                {
                    listing = NoAnswer;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            listing = FolderListing.Wrong("Windows can't read this folder now.");
        }
        finally
        {
            if (folder == _current)
            {
                IsLoading = false;
            }
        }

        bool answered = !ReferenceEquals(listing, NoAnswer);
        if (!answered && folder.Listing is { Problem: null })
        {
            Notice = new FolderNotice(NoAnswer.Problem!); // the last known content stays
            return false;
        }

        folder.Apply(listing);
        ShowRows();
        if (folder == Root && answered)
        {
            RootRead?.Invoke();
        }

        return answered;
    }

    private static readonly FolderListing NoAnswer = FolderListing.Wrong("The folder does not answer. It may be on a network or a drive that is asleep.");

    private void ShowRows()
    {
        var rows = new List<FolderRow>();
        if (_current.Listing is { Problem: null })
        {
            _current.AddTo(rows, 0);
        }

        Rows.Show(rows);
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HiddenCount));
        if (_watcher is not null)
        {
            _watcher.Shown = Watched();
        }
    }

    private void Watch()
    {
        _watcher?.Dispose();
        SynchronizationContext? window = SynchronizationContext.Current;
        FolderWatcher? mine = null;
        mine = new FolderWatcher(_current.Path, () =>
        {
            void Refresh()
            {
                if (_watcher == mine)
                {
                    _ = RefreshAsync();
                }
            }

            if (window is null)
            {
                Refresh();
            }
            else
            {
                window.Post(_ => Refresh(), null);
            }
        });
        _watcher = mine;
        mine.Shown = Watched();
    }

    private HashSet<string> Watched() =>
        new(OpenFolders(_current).Select(f => System.IO.Path.TrimEndingDirectorySeparator(f.Path.Replace('/', '\\'))), StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- searching

    /// <summary>The search box is there. Closing it shows the tree as it was.</summary>
    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        set
        {
            if (SetProperty(ref _isSearchOpen, value))
            {
                Query = string.Empty;
                OnPropertyChanged(nameof(IsFinding));
            }
        }
    }

    /// <summary>The results take the place of the tree.</summary>
    public bool IsFinding => IsSearchOpen && _query.Trim().Length > 0;

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsFinding));
                StartSearch();
            }
        }
    }

    /// <summary>"Searching…", "3 found", "Nothing found".</summary>
    public string SearchState { get => _searchState; private set => SetProperty(ref _searchState, value); }

    private void StartSearch()
    {
        _search?.Cancel();
        _search = null;
        if (!IsFinding)
        {
            SearchState = string.Empty;
            Results.Show([]);
            return;
        }

        _search = new CancellationTokenSource();
        _ = SearchAsync(_query.Trim(), _search.Token);
    }

    private async Task SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            SearchState = "Searching…";
            await Task.Delay(TypingPause, ct);
            Results.Show([]);

            // The last search ends at once, unless its disk hangs: then a new one would only hang too.
            await Task.WhenAny(_searching, Task.Delay(_patience, ct));
            ct.ThrowIfCancellationRequested();
            if (!_searching.IsCompleted)
            {
                SearchState = NoAnswer.Problem!;
                return;
            }

            var found = new ConcurrentQueue<FolderRow>();
            var progress = new Progress();
            string folder = _current.Path;
            bool showHidden = ShowHidden;
            Task walk = _searching = FolderDisk.RunAsync(() => Find(folder, query, showHidden, found, progress, ct));
            List<FolderRow> rows = [];
            int read = -1;
            DateTime since = DateTime.UtcNow;
            bool ended;
            do
            {
                await Task.WhenAny(walk, Task.Delay(BatchPause, ct));
                ct.ThrowIfCancellationRequested();
                ended = walk.IsCompleted; // before the queue is emptied, so nothing is left in it
                while (found.TryDequeue(out FolderRow? row))
                {
                    rows.Add(row);
                }

                Results.Show([.. rows]);
                if (progress.Folders != read)
                {
                    read = progress.Folders;
                    since = DateTime.UtcNow;
                }

                SearchState = !ended && DateTime.UtcNow - since > _patience ? NoAnswer.Problem!
                    : rows.Count >= MaxResults ? $"The first {MaxResults}"
                    : !ended ? $"Searching… {(rows.Count == 0 ? string.Empty : $"{rows.Count:N0} found")}"
                    : rows.Count == 0 ? "Nothing found" : $"{rows.Count:N0} found";
            }
            while (!ended);
        }
        catch (OperationCanceledException)
        {
            // The next letter, or the box was closed.
        }
    }

    private bool Find(string folder, string query, bool showHidden, ConcurrentQueue<FolderRow> found, Progress progress, CancellationToken ct)
    {
        var folders = new Queue<string>([folder]);
        int count = 0;
        while (folders.TryDequeue(out string? path) && !ct.IsCancellationRequested)
        {
            string where = System.IO.Path.GetRelativePath(folder, path);
            foreach (FolderEntry entry in _disk.Read(path, showHidden, ct).Entries)
            {
                if (ct.IsCancellationRequested)
                {
                    return false;
                }

                if (_matcher.Match(query, entry.Name, allowTypos: false) is not null)
                {
                    found.Enqueue(new FolderRow(System.IO.Path.Combine(path, entry.Name), null, entry) { Text = where == "." ? string.Empty : where });
                    if (++count == MaxResults)
                    {
                        return true;
                    }
                }

                if (entry.IsFolder && !entry.IsLink)
                {
                    folders.Enqueue(System.IO.Path.Combine(path, entry.Name));
                }
            }

            progress.Folders++;
        }

        return true;
    }

    private sealed class Progress
    {
        public volatile int Folders;
    }
}
