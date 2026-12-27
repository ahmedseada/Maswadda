using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;

namespace Maswadda.App.ViewModels;

public enum QuickOpenKind
{
    Command = 0,
    Element = 1,
    Board = 2,
    Folder = 3,

    /// <summary>"Ask Maswadda: …" — switches Quick Open into the natural-language command mode (S-D2).</summary>
    Ask = 4,

    /// <summary>A Settings row (opens the Settings page on it).</summary>
    Setting = 5,

    /// <summary>An element to add to the pad (<see cref="Element"/> is a card that is there already).</summary>
    AddElement = 6
}

/// <summary>One result row: badge, title (with the match highlighted), subtitle or snippet, keys, and what it does.</summary>
public sealed record QuickOpenEntry(
    QuickOpenKind Kind,
    string Badge,
    string Title,
    string Subtitle,
    string? ShortcutHint,
    Action ExecuteAction)
{
    /// <summary>The group heading the row is listed under (Pads, Cards, Commands, Settings…).</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>The group's name on its first row, which shows it; null on the others.</summary>
    public string? Heading { get; init; }

    /// <summary>The icon shown instead of the badge (elements to add).</summary>
    public string? IconKey { get; init; }

    /// <summary>The title split around the match.</summary>
    public TextHighlight? TitleMatch { get; init; }

    /// <summary>A one-line excerpt around the match in the card's content.</summary>
    public TextHighlight? Snippet { get; init; }

    /// <summary>Small text on the right (the pad a card lives on).</summary>
    public string? Detail { get; init; }

    /// <summary>The pad, card, element, command or setting the row stands for, so it is found again in newer results.</summary>
    public object? Target { get; init; }

    public bool IsSameAs(QuickOpenEntry other) =>
        ReferenceEquals(this, other) || (Target is not null && ReferenceEquals(Target, other.Target));

    public TextHighlight TitleParts => TitleMatch ?? TextHighlight.Plain(Title);

    public bool HasSnippet => Snippet is { } s && s.ToString().Length > 0;

    public bool ShowSubtitle => !HasSnippet && !string.IsNullOrWhiteSpace(Subtitle);
}

/// <summary>A pad Quick Open can open.</summary>
public sealed record QuickOpenPad(Guid Id, string Title, bool IsPinned, string? FolderName, DateTimeOffset LastEdited, bool IsOpen);

/// <summary>A Settings row Quick Open can jump to.</summary>
public sealed record QuickOpenSetting(string Key, string Label, string Category, string Description, IReadOnlyList<string> Keywords);

/// <summary>Everything Quick Open searches, built when it opens (see <c>MainViewModel.OpenQuickOpenAsync</c>).</summary>
public sealed class QuickOpenCatalog
{
    public IReadOnlyList<QuickOpenPad> Pads { get; init; } = [];

    /// <summary>Cards of the open pad, with their live (unsaved) text.</summary>
    public IReadOnlyList<SearchableCard> OpenPadCards { get; init; } = [];

    /// <summary>Loads the cards of every other pad (in the background, after Quick Open shows).</summary>
    public Func<CancellationToken, Task<IReadOnlyList<SearchableCard>>>? LoadOtherCards { get; init; }

    public IReadOnlyList<ActionDescriptor> Commands { get; init; } = [];

    /// <summary>The elements "Add an element" offers, in the toolbar's order.</summary>
    public IReadOnlyList<ElementDefinition> Elements { get; init; } = [];

    /// <summary>Elements added lately, newest first.</summary>
    public IReadOnlyList<ElementDefinition> RecentElements { get; init; } = [];

    /// <summary>Adds an element as the toolbar does.</summary>
    public Action<ElementDefinition>? AddElement { get; init; }

    /// <summary>Command entries of features that build their own (voice commands, tour, quiz).</summary>
    public IReadOnlyList<QuickOpenEntry> ExtraCommands { get; init; } = [];

    public IReadOnlyList<QuickOpenSetting> Settings { get; init; } = [];

    public Action<QuickOpenPad>? OpenPad { get; init; }

    public Action<SearchableCard>? OpenCard { get; init; }

    public Action<QuickOpenSetting>? OpenSetting { get; init; }

    /// <summary>Asks a question over every pad; null when it cannot be offered.</summary>
    public Action<string>? AskPads { get; init; }
}

/// <summary>
/// Quick Open (Ctrl+P), the command palette (Ctrl+Shift+P / Ctrl+K, the "&gt;" filter), Ask Maswadda (the "?" mode)
/// and "Add an element" (Ctrl+Shift+A, the "+" filter): ONE search over pads, card titles and ALL card content on every pad, commands and settings. Matching and the
/// highlighted snippets come from <see cref="ITextSearchMatcherPort"/> (Arabic folding, romanized Arabic, typos); cards go
/// through <see cref="ICardSearchProvider"/> (E1's hybrid search can replace the keyword one). An empty query shows recent
/// pads, pinned pads and recent cards, so it is never empty; zero hits show a helpful message.
/// While the user types, the search waits for <see cref="TypingPause"/> and then runs off the UI thread; the rows of the text
/// before stay until its results are ready. What the user chooses in between is done on the new results.
/// </summary>
public sealed class QuickOpenViewModel : ObservableObject
{
    /// <summary>Typing this prefix switches Quick Open into Ask Maswadda mode.</summary>
    public const string AskPrefix = "?";

    /// <summary>Typing this prefix lists only the elements that can be added to the pad.</summary>
    public const string AddElementPrefix = "+";

    public const string AddElementGroup = "Add an element";
    public const string RecentElementsGroup = "Recently added";
    public const string PadsGroup = "Pads";
    public const string CardsGroup = "Cards";
    public const string CommandsGroup = "Commands";
    public const string SettingsGroup = "Settings";
    public const string RecentPadsGroup = "Recent pads";
    public const string PinnedPadsGroup = "Pinned pads";
    public const string RecentCardsGroup = "Recent cards";

    /// <summary>How long no key must come before a text that is being typed is searched.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(100);

    /// <summary>A search that takes longer says so; a shorter one would only make a word flash.</summary>
    public static readonly TimeSpan SlowAfter = TimeSpan.FromMilliseconds(300);

    private const int MaxPads = 6;
    private const int MaxCards = 12;
    private const int MaxCommands = 8;
    private const int MaxElements = 5;
    private const int MaxSettings = 6;

    private readonly INotificationCenter _notifications;
    private readonly QuickOpenMatcher _matcher;
    private readonly ICardSearchProvider _cardSearch;
    private readonly TimeProvider _clock;
    private readonly List<Action> _whenShown = []; // chosen by the user before the results of the text were there

    // Read off the UI thread: replaced when Quick Open opens, never changed.
    private IReadOnlyList<QuickOpenEntry> _legacyEntries = [];
    private IReadOnlyList<QuickOpenEntry> _extraCommands = [];
    private QuickOpenCatalog _catalog = new();
    private IReadOnlyList<SearchableCard> _otherCards = [];
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _busyCts;

    private bool _isOpen;
    private bool _isCommandMode;
    private bool _isAskMode;
    private bool _isAddMode;
    private bool _askedForOtherCards;
    private bool _isSearching;
    private bool _isLoadingCards;
    private bool _isEmptyResult;
    private bool _isWaiting;
    private bool _isSlow;
    private bool _isComplete; // no more cards follow for the listed text
    private string? _shownQuery; // the text whose results are listed
    private string _query = string.Empty;
    private QuickOpenEntry? _selectedEntry;

    public QuickOpenViewModel(
        INotificationCenter notifications,
        AskMaswaddaViewModel? ask = null,
        ITextSearchMatcherPort? matcher = null,
        ICardSearchProvider? cardSearch = null,
        TimeProvider? clock = null)
    {
        _notifications = notifications;
        _clock = clock ?? TimeProvider.System;
        ITextSearchMatcherPort port = matcher ?? PlainMatcher;
        _matcher = new QuickOpenMatcher(port);
        _cardSearch = cardSearch ?? new KeywordCardSearchProvider(port);
        Ask = ask;
        if (Ask is not null)
        {
            Ask.CloseRequested += (_, _) => Close();
        }

        CloseCommand = new RelayCommand(Close, onError: ex => _notifications.ReportCrash("Close Quick Open", ex));
        ExecuteSelectedCommand = new RelayCommand(ExecuteSelected, () => SelectedEntry is not null || IsBehind, ex => _notifications.ReportCrash("Execute Quick Open", ex));
    }

    public event EventHandler? Opened;

    /// <summary>The rows have changed; true when they are the results of another text, which are read from the top.</summary>
    public event EventHandler<bool>? RowsChanged;

    public ObservableCollection<QuickOpenEntry> FilteredEntries { get; } = [];
    public ICommand CloseCommand { get; }
    public ICommand ExecuteSelectedCommand { get; }

    /// <summary>The search running for the current query (tests await it).</summary>
    public Task PendingSearch { get; private set; } = Task.CompletedTask;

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

    /// <summary>True while only elements to add are listed ("+" prefix).</summary>
    public bool IsAddMode
    {
        get => _isAddMode;
        private set
        {
            if (SetProperty(ref _isAddMode, value))
            {
                OnPropertyChanged(nameof(ModePlaceholder));
                OnPropertyChanged(nameof(ModeBadge));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    /// <summary>True while nothing is typed; in the "+" mode the prefix alone counts as nothing.</summary>
    public bool ShowPlaceholder => Query.Length == 0 || (IsAddMode && SearchTerm.Length == 0);

    /// <summary>True while the cards of every pad are being searched.</summary>
    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            if (SetProperty(ref _isSearching, value))
            {
                OnBusyChanged(isOver: !value && !IsLoadingCards);
            }
        }
    }

    /// <summary>True while the other pads' cards are loading (the first results come from the open pad).</summary>
    public bool IsLoadingCards
    {
        get => _isLoadingCards;
        private set
        {
            if (SetProperty(ref _isLoadingCards, value))
            {
                OnBusyChanged(isOver: !value); // the search that follows is timed for itself
            }
        }
    }

    public string StatusText => IsAddMode || !_isSlow ? string.Empty : IsLoadingCards ? "Reading every pad…" : IsSearching ? "Searching…" : string.Empty;

    /// <summary>Zero hits for a real query: the overlay shows <see cref="EmptyStateText"/> instead of a blank list.</summary>
    public bool IsEmptyResult
    {
        get => _isEmptyResult;
        private set => SetProperty(ref _isEmptyResult, value);
    }

    /// <summary>True while the list still shows the results of an older text.</summary>
    private bool IsBehind => IsOpen && _shownQuery != Query;

    public string EmptyStateText => IsAddMode
        ? $"No element matches “{SearchTerm}”. Try a plain word (for example “photo”, “task” or “جدول”), or clear it to see them all."
        : IsCommandMode || Query.TrimStart().StartsWith('>')
        ? $"No command matches “{SearchTerm}”. Try a shorter word (for example “theme”, “export” or “undo”)."
        : $"Nothing matches “{SearchTerm}” in pads, cards, commands or settings.\n"
          + "Try fewer letters or one word; Arabic also matches in Latin letters (taqrir finds تقرير)."
          + (Ask is null ? string.Empty : $"\nTo change this pad, type ? first: ? {SearchTerm}");

    public string ModeBadge => IsAskMode ? "ASK MASWADDA" : IsAddMode ? "ADD AN ELEMENT" : IsCommandMode ? "COMMANDS" : "QUICK OPEN";

    public string ModePlaceholder => IsAskMode
        ? "Describe a change, e.g. colour the selected cards red"
        : IsAddMode
            ? "Find an element: table, photo, to-do, equation, مهمة…"
            : IsCommandMode
                ? "Run a command (e.g. theme, export, undo, copy)…"
                : Ask is null
                    ? "Search pads, cards, commands… (> commands, + add an element)"
                    : "Search pads, cards, commands… (> commands, + add an element, ? ask)";

    public string Query
    {
        get => _query;
        set
        {
            bool isFirstLetter = SearchTerm.Length == 0;
            if (SetProperty(ref _query, value ?? string.Empty))
            {
                _whenShown.Clear();
                if (IsOpen)
                {
                    ApplyFilter(wait: !isFirstLetter);
                }

                OnPropertyChanged(nameof(ShowPlaceholder));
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

    /// <summary>The query without its mode prefix.</summary>
    private string SearchTerm => TermOf(Query.Trim());

    private static string TermOf(string raw) =>
        raw.StartsWith('>') || raw.StartsWith(AddElementPrefix, StringComparison.Ordinal) ? raw[1..].Trim() : raw;

    /// <summary>Opens on <paramref name="catalog"/>; <paramref name="commandMode"/> starts with the "&gt;" filter.</summary>
    public void Open(QuickOpenCatalog catalog, bool commandMode = false, string initialQuery = "") => Open(catalog, commandMode, initialQuery, []);

    /// <summary>Opens with a fixed list of entries (commands), for callers without a catalog.</summary>
    public void Open(bool commandMode, IReadOnlyList<QuickOpenEntry> entries) => Open(new QuickOpenCatalog(), commandMode, string.Empty, entries);

    private void Open(QuickOpenCatalog catalog, bool commandMode, string initialQuery, IReadOnlyList<QuickOpenEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _legacyEntries = entries.Select(c => c with { Group = c.Group.Length == 0 ? CommandsGroup : c.Group, Target = c }).ToList();
        _extraCommands = catalog.ExtraCommands.Select(c => c with { Group = CommandsGroup, Target = c }).ToList();
        _otherCards = [];
        _whenShown.Clear();
        _shownQuery = null;
        IsSearching = false;
        IsLoadingCards = false;
        IsCommandMode = commandMode;
        _query = commandMode ? ">" : initialQuery;
        OnPropertyChanged(nameof(Query));
        IsOpen = true;
        _askedForOtherCards = false;
        ApplyFilter();
        OnPropertyChanged(nameof(ShowPlaceholder));
        Opened?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        _loadCts?.Cancel();
        _searchCts?.Cancel();
        _whenShown.Clear();
        IsOpen = false;
        _query = string.Empty;
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(ShowPlaceholder));
        IsAskMode = false;
        IsAddMode = false;
        IsSearching = false;
        IsLoadingCards = false;
        _otherCards = [];
        ClearRows();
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
        if (!HasResults(() => MoveSelection(delta)) || FilteredEntries.Count == 0)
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
        // A row of an older text runs only if the new results have it too.
        if (entry is null || !HasResults(() => ExecuteEntry(FilteredEntries.FirstOrDefault(entry.IsSameAs))))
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

    private void ExecuteSelected()
    {
        if (HasResults(ExecuteSelected))
        {
            ExecuteEntry(SelectedEntry ?? FilteredEntries.FirstOrDefault());
        }
    }

    /// <summary>False while the list is behind the text: then it is searched at once and <paramref name="later"/> runs on its results.</summary>
    private bool HasResults(Action later)
    {
        if (!IsBehind)
        {
            return true;
        }

        _whenShown.Add(later);
        if (_isWaiting)
        {
            ApplyFilter();
        }

        return false;
    }

    private void StartLoadingOtherCards()
    {
        _askedForOtherCards = true;
        _loadCts?.Cancel();
        if (_catalog.LoadOtherCards is not { } load)
        {
            IsLoadingCards = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        IsLoadingCards = true;
        _ = LoadAsync();

        async Task LoadAsync()
        {
            try
            {
                // Awaiting resumes on the caller's (UI) context, so the results are applied there.
                IReadOnlyList<SearchableCard> cards = await load(cts.Token);
                if (!cts.IsCancellationRequested)
                {
                    _otherCards = cards;
                    if (!IsAddMode && !_isWaiting)
                    {
                        ApplyFilter();
                    }

                    IsLoadingCards = false;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                IsLoadingCards = false;
                _notifications.Publish("Quick Open", $"Could not read the other pads: {ex.Message}", ToastSeverity.Warning);
            }
        }
    }

    /// <param name="wait">The user is typing: more letters may follow.</param>
    private void ApplyFilter(bool wait = false)
    {
        _searchCts?.Cancel();
        _isWaiting = false;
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

            IsSearching = false;
            ClearRows();
            return;
        }

        IsAskMode = false;
        IsAddMode = raw.StartsWith(AddElementPrefix, StringComparison.Ordinal);
        if (IsOpen && !IsAddMode && !_askedForOtherCards)
        {
            StartLoadingOtherCards();
        }

        Search(raw, wait && SearchTerm.Length > 0);
    }

    private void Search(string raw, bool wait)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        _searchCts = cts;
        _isWaiting = wait;
        bool isComplete = _isComplete && _shownQuery == Query; // the same text again, now with the cards of the other pads
        PendingSearch = RunAsync();

        async Task RunAsync()
        {
            try
            {
                if (TermOf(raw).Length == 0)
                {
                    IsSearching = false;
                    Show(IsAddMode ? AllElementEntries() : raw.Length > 0 ? CommandEntries(string.Empty, 120) : BrowseEntries());
                    RunChosen(ct);
                    return;
                }

                if (wait)
                {
                    await Task.Delay(TypingPause, _clock, ct);
                    ct.ThrowIfCancellationRequested(); // a key came just as the pause ended
                    _isWaiting = false;
                }

                // Matching runs off the UI thread; awaiting resumes on the caller's (UI) context to show the results.
                Task<(List<QuickOpenEntry>, List<QuickOpenEntry>)> rows = Task.Run(() => FindRows(raw, ct), ct);
                List<SearchableCard> corpus = raw[0] is '>' or '+' ? [] : [.. _catalog.OpenPadCards, .. _otherCards];
                IsSearching = corpus.Count > 0;
                var early = new EarlyHits();
                Task<IReadOnlyList<CardSearchHit>> cards = corpus.Count == 0
                    ? Task.FromResult<IReadOnlyList<CardSearchHit>>([])
                    : Task.Run(() => _cardSearch.SearchAsync(raw, corpus, MaxCards, ct, early), ct);

                (List<QuickOpenEntry> first, List<QuickOpenEntry> rest) = await rows;
                IReadOnlyList<CardSearchHit> shown;
                try
                {
                    shown = await await Task.WhenAny(early.Hits, cards);

                    // Rows that would go and come back, or an empty list that fills a moment later: the old rows stay a little longer.
                    if (!cards.IsCompleted && (isComplete || first.Count + shown.Count + rest.Count == 0))
                    {
                        await Task.WhenAny(cards, Task.Delay(SlowAfter, _clock, ct));
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Warn(ex);
                    cards = Task.FromResult(shown = []);
                }

                ct.ThrowIfCancellationRequested();
                bool mayGrow = !cards.IsCompletedSuccessfully;
                ShowWith(mayGrow ? shown : await cards);
                RunChosen(ct);

                if (mayGrow)
                {
                    IReadOnlyList<CardSearchHit> all = await cards;
                    ct.ThrowIfCancellationRequested();
                    mayGrow = false;
                    ShowWith(all);
                }

                IsSearching = false;

                void ShowWith(IReadOnlyList<CardSearchHit> hits) => Show([.. first, .. hits.Select(h => CardEntry(h, CardsGroup)), .. rest], mayGrow);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                IsSearching = false;
                Warn(ex);
            }
        }

        void Warn(Exception ex) => _notifications.Publish("Quick Open", $"Card search failed: {ex.Message}", ToastSeverity.Warning);
    }

    /// <summary>Does what the user chose while the results were on their way, until one of it closes Quick Open.</summary>
    private void RunChosen(CancellationToken ct)
    {
        List<Action> chosen = [.. _whenShown];
        _whenShown.Clear();
        foreach (Action action in chosen.TakeWhile(_ => !ct.IsCancellationRequested))
        {
            action();
        }
    }

    /// <summary>Everything but the cards, which are listed between the two.</summary>
    private (List<QuickOpenEntry> Above, List<QuickOpenEntry> Below) FindRows(string raw, CancellationToken ct)
    {
        string term = TermOf(raw);
        if (raw[0] is '>' or '+')
        {
            return (raw[0] == '>' ? CommandEntries(term, 40) : ElementEntries(term), []);
        }

        List<QuickOpenEntry> pads = [.. PadEntries(term), .. _legacyEntries.Where(e => e.Kind != QuickOpenKind.Command && Matches(term, e))];
        ct.ThrowIfCancellationRequested();
        List<QuickOpenEntry> elements = ElementEntries(term).Take(MaxElements).ToList();
        ct.ThrowIfCancellationRequested();
        List<QuickOpenEntry> commands = CommandEntries(term, MaxCommands, elements);
        ct.ThrowIfCancellationRequested();
        List<QuickOpenEntry> rest = [.. elements, .. commands, .. SettingEntries(term), .. AskEntry(term)];
        if (AskPadsEntry(term) is { } askPads)
        {
            // A typed question mark says it is a question; otherwise the row waits below what was found.
            (term[^1] is '?' or '؟' ? pads : rest).Insert(0, askPads);
        }

        return (pads, rest);
    }

    /// <summary>Recent pads, pinned pads and recent cards (the empty query).</summary>
    private List<QuickOpenEntry> BrowseEntries()
    {
        var entries = new List<QuickOpenEntry>();
        entries.AddRange(_catalog.Pads
            .Where(p => !p.IsPinned)
            .OrderByDescending(p => p.IsOpen)
            .ThenByDescending(p => p.LastEdited)
            .Take(5)
            .Select(p => PadEntry(p, RecentPadsGroup, null)));
        entries.AddRange(_catalog.Pads.Where(p => p.IsPinned).Take(8).Select(p => PadEntry(p, PinnedPadsGroup, null)));
        entries.AddRange(_catalog.OpenPadCards.Concat(_otherCards)
            .OrderByDescending(c => c.UpdatedAt)
            .Take(6)
            .Select(c => CardEntry(new CardSearchHit(c, 0, null, null), RecentCardsGroup)));
        entries.AddRange(_legacyEntries);
        return entries;
    }

    private List<QuickOpenEntry> PadEntries(string term)
    {
        var matches = new List<(QuickOpenPad Pad, int Score, TextSearchHit? TitleHit)>();
        foreach (QuickOpenPad pad in _catalog.Pads)
        {
            if (_matcher.Match(term, pad.Title) is { } title)
            {
                matches.Add((pad, title.Score, title.Hit));
            }
            else if (_matcher.Match(term, pad.FolderName) is { } folder)
            {
                matches.Add((pad, folder.Score + 400, null)); // found by its folder's name
            }
        }

        return matches
            .OrderBy(m => m.Score)
            .ThenByDescending(m => m.Pad.LastEdited)
            .Take(MaxPads)
            .Select(m => PadEntry(m.Pad, PadsGroup, m.TitleHit))
            .ToList();
    }

    private bool Matches(string term, QuickOpenEntry entry) =>
        term.Length == 0 || _matcher.Match(term, $"{entry.Title} {entry.Subtitle} {entry.Badge}", allowTypos: false) is not null;

    /// <summary>Every element: those added lately, then the others by their toolbar group.</summary>
    private List<QuickOpenEntry> AllElementEntries() =>
    [
        .. _catalog.RecentElements.Select(e => ElementEntry(e, RecentElementsGroup, null)),
        .. _catalog.Elements.Where(e => !_catalog.RecentElements.Any(r => r == e || e.Modes.Contains(r.Type))).Select(e => ElementEntry(e, e.Category.ToString(), null))
    ];

    /// <summary>
    /// The elements that match, best first, each once: one with modes in the mode the words fit best. By name, another name, group, then description. Typing mistakes are only
    /// forgiven when nothing matches as typed; one or two letters are not looked for in descriptions, which hold them by chance.
    /// </summary>
    private List<QuickOpenEntry> ElementEntries(string term)
    {
        // "new code" and "add code" ask for the same element as "code".
        if (term.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var verb, var name]
            && (verb.Equals("new", StringComparison.OrdinalIgnoreCase) || verb.Equals("add", StringComparison.OrdinalIgnoreCase)))
        {
            term = name;
        }

        List<QuickOpenEntry> found = Find(allowTypos: false);
        return found.Count > 0 ? found : Find(allowTypos: true);

        List<QuickOpenEntry> Find(bool allowTypos)
        {
            return _catalog.Elements
                .Select(element => element.Modes.Count == 0 ? Look(element) : element.Modes.Select(m => Look(ElementRegistry.Default.Get(m))).MinBy(m => m.Score ?? int.MaxValue))
                .Where(t => t.Score is not null)
                .OrderBy(t => t.Score)
                .Select(t => ElementEntry(t.Element.SearchedAs(term), AddElementGroup, t.Hit) with { Detail = t.Element.Category.ToString() })
                .ToList();

            (ElementDefinition Element, int? Score, TextSearchHit? Hit) Look(ElementDefinition e)
            {
                (int Score, TextSearchHit Hit)? title = _matcher.Match(term, e.DisplayName, allowTypos);
                int? score = new[]
                {
                    title?.Score - (IsWhole(e.DisplayName) ? 200 : 0),
                    e.OtherNames.Min(n => _matcher.Match(term, n, allowTypos)?.Score - (IsWhole(n) ? 100 : 0)) + 50, // "todo" is Task List before TODO Finder
                    _matcher.Match(term, e.Category.ToString(), allowTypos: false)?.Score + 400,
                    (term.Length < 3 ? null : _matcher.Match(term, e.Description, allowTypos: false)?.Score) + 500
                }.Min();
                return (e, score, title?.Hit);
            }

            bool IsWhole(string name) => name.Equals(term.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private QuickOpenEntry ElementEntry(ElementDefinition element, string group, TextSearchHit? hit) =>
        new(QuickOpenKind.AddElement, element.BadgeText, element.DisplayName,
            element.Description, element.Shortcut,
            () => _catalog.AddElement?.Invoke(element))
        {
            Group = group,
            Target = element,
            IconKey = element.IconKey,
            TitleMatch = TextHighlight.Of(element.DisplayName, hit)
        };

    /// <param name="elements">Null in the ">" list. Otherwise the elements have rows of their own, so commands that add one are left out.</param>
    private List<QuickOpenEntry> CommandEntries(string term, int limit, IReadOnlyList<QuickOpenEntry>? elements = null)
    {
        IEnumerable<QuickOpenEntry> legacy = _extraCommands
            .Concat(_legacyEntries.Where(e => e.Kind == QuickOpenKind.Command))
            .Where(e => Matches(term, e));
        if (term.Length == 0)
        {
            return [.. _catalog.Commands.Take(limit).Select(c => CommandEntry(c, null)), .. legacy];
        }

        return
        [
            .. _catalog.Commands
                .Where(c => elements is null || (c.CommandParameter is not ElementDefinition && (c.Shortcut is null || elements.All(e => e.ShortcutHint != c.Shortcut))))
                .Select(c => (Command: c, Title: _matcher.Match(term, c.Label), Other: _matcher.Match(term, $"{c.Group} {c.ToolTip}", allowTypos: false)))
                .Where(t => t.Title is not null || t.Other is not null)
                .OrderBy(t => t.Title?.Score ?? (t.Other!.Value.Score + 500))
                .Take(limit)
                .Select(t => CommandEntry(t.Command, t.Title?.Hit)),
            .. legacy
        ];
    }

    private IEnumerable<QuickOpenEntry> SettingEntries(string term) =>
        _catalog.Settings
            .Select(s => (Setting: s, Title: _matcher.Match(term, s.Label),
                Other: _matcher.Match(term, $"{s.Category} {s.Description} {string.Join(' ', s.Keywords)}", allowTypos: false)))
            .Where(t => t.Title is not null || t.Other is not null)
            .OrderBy(t => t.Title?.Score ?? (t.Other!.Value.Score + 500))
            .Take(MaxSettings)
            .Select(t => new QuickOpenEntry(QuickOpenKind.Setting, "SET", t.Setting.Label, $"Settings › {t.Setting.Category} · {t.Setting.Description}", null,
                () => _catalog.OpenSetting?.Invoke(t.Setting))
            {
                Group = SettingsGroup,
                Target = t.Setting,
                TitleMatch = TextHighlight.Of(t.Setting.Label, t.Title?.Hit),
                Detail = t.Setting.Category
            });

    private IEnumerable<QuickOpenEntry> AskEntry(string term)
    {
        // A phrase of two or more words may be a request to change the pad: offer Ask Maswadda for it.
        if (Ask is null || term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2)
        {
            yield break;
        }

        string request = term;
        yield return new QuickOpenEntry(
            QuickOpenKind.Ask,
            "ASK",
            $"Ask Maswadda: “{request}”",
            "Preview this change to the pad, then run or cancel (nothing changes until you press Run)",
            "Enter",
            () => EnterAskMode(request))
        {
            Group = "Ask Maswadda",
            Target = nameof(EnterAskMode) // one row, whatever its text
        };
    }

    private QuickOpenEntry? AskPadsEntry(string term) =>
        _catalog.AskPads is not { } ask || (term[^1] is not ('?' or '؟') && !term.Contains(' '))
            ? null
            : new QuickOpenEntry(QuickOpenKind.Command, "ASK", $"Ask my pads: “\u2068{term}\u2069”", "An answer from your cards, with the cards it came from", null,
                () => ask(term))
            {
                Group = "Ask my pads",
                Target = nameof(QuickOpenCatalog.AskPads)
            };

    /// <summary>
    /// Puts <paramref name="entries"/> in the list, all in one go: a frame drawn in between would show half of them. Rows are
    /// changed in place and only where they differ, so the screen keeps its rows and drawing the change is quick.
    /// </summary>
    /// <param name="mayGrow">The search goes on, so an empty list does not mean yet that nothing matches.</param>
    private void Show(IReadOnlyList<QuickOpenEntry> entries, bool mayGrow = false)
    {
        // More cards for the same text: the selected row stays selected.
        bool isSameText = _shownQuery == Query;
        QuickOpenEntry? kept = isSameText && SelectedEntry is { } selected ? entries.FirstOrDefault(selected.IsSameAs) : null;
        while (FilteredEntries.Count > entries.Count)
        {
            FilteredEntries.RemoveAt(FilteredEntries.Count - 1);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            QuickOpenEntry entry = i > 0 && entries[i - 1].Group == entries[i].Group ? entries[i] : entries[i] with { Heading = entries[i].Group };
            if (i == FilteredEntries.Count)
            {
                FilteredEntries.Add(entry);
            }
            else if (FilteredEntries[i] is { } old && old != entry with { ExecuteAction = old.ExecuteAction })
            {
                FilteredEntries[i] = entry;
            }
        }

        _shownQuery = Query;
        _isComplete = !mayGrow;
        SelectedEntry = FilteredEntries.FirstOrDefault(e => kept?.IsSameAs(e) ?? true);
        IsEmptyResult = entries.Count == 0 && !mayGrow && SearchTerm.Length > 0;
        OnPropertyChanged(nameof(EmptyStateText));
        RowsChanged?.Invoke(this, !isSameText);
    }

    /// <summary>Starts or stops the wait after which a search is slow enough to say so.</summary>
    private void OnBusyChanged(bool isOver)
    {
        if (isOver)
        {
            _busyCts?.Cancel();
            _busyCts = null;
            _isSlow = false;
        }

        if (_busyCts is null && (IsSearching || IsLoadingCards))
        {
            _busyCts = new CancellationTokenSource();
            _ = SaySoLaterAsync(_busyCts.Token);
        }

        OnPropertyChanged(nameof(StatusText));

        async Task SaySoLaterAsync(CancellationToken ct)
        {
            await Task.Delay(SlowAfter, _clock, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (!ct.IsCancellationRequested)
            {
                _isSlow = true;
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private void ClearRows()
    {
        FilteredEntries.Clear();
        SelectedEntry = null;
        _shownQuery = Query;
        IsEmptyResult = false;
    }

    private QuickOpenEntry PadEntry(QuickOpenPad pad, string group, TextSearchHit? hit) =>
        new(QuickOpenKind.Board, pad.IsPinned ? "PIN" : "PAD", pad.Title,
            pad.IsOpen ? "Open now" : pad.FolderName is { Length: > 0 } folder ? $"In {folder}" : "Open this pad", null,
            () => _catalog.OpenPad?.Invoke(pad))
        {
            Group = group,
            Target = pad,
            TitleMatch = TextHighlight.Of(pad.Title, hit)
        };

    private QuickOpenEntry CardEntry(CardSearchHit hit, string group)
    {
        SearchableCard card = hit.Card;
        string body = card.Body;
        return new QuickOpenEntry(QuickOpenKind.Element, card.TypeLabel, string.IsNullOrWhiteSpace(card.Title) ? "(untitled)" : card.Title,
            string.Empty, null, () => _catalog.OpenCard?.Invoke(card))
        {
            Group = group,
            Target = card,
            TitleMatch = TextHighlight.Of(card.Title, hit.TitleHit),
            Snippet = hit.BodyHit is not null ? TextHighlight.Snippet(body, hit.BodyHit) : TextHighlight.Snippet(body, null, 40),
            Detail = (hit.Place is null ? string.Empty : hit.Place + " · ") + (card.IsOnOpenPad ? "this pad" : card.BoardTitle)
        };
    }

    private static QuickOpenEntry CommandEntry(ActionDescriptor command, TextSearchHit? hit) =>
        new(QuickOpenKind.Command, BadgeFor(command), command.Label, command.ToolTip ?? string.Empty, command.Shortcut,
            () => command.TryExecute())
        {
            Group = CommandsGroup,
            Target = command,
            TitleMatch = TextHighlight.Of(command.Label, hit)
        };

    private static string BadgeFor(ActionDescriptor command) => command.Group switch
    {
        ActionGroups.Ai => "AI",
        "New" => "NEW",
        "Tabs" => "TAB",
        "Card" or ActionGroups.Edit or ActionGroups.Convert or ActionGroups.Format or ActionGroups.Element or ActionGroups.Arrange => "CARD",
        _ => "CMD"
    };

    /// <summary>The first hits of a card search that goes on.</summary>
    private sealed class EarlyHits : IProgress<IReadOnlyList<CardSearchHit>>
    {
        private readonly TaskCompletionSource<IReadOnlyList<CardSearchHit>> _hits = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<CardSearchHit>> Hits => _hits.Task;

        public void Report(IReadOnlyList<CardSearchHit> value) => _hits.TrySetResult(value);
    }

    internal static ITextSearchMatcherPort PlainMatcher { get; } = new OrdinalTextMatcher();

    /// <summary>Case-insensitive substring matching, used when no matcher is wired (tests).</summary>
    private sealed class OrdinalTextMatcher : ITextSearchMatcherPort
    {
        public FoldedText Fold(string text) => new((text ?? string.Empty).ToLowerInvariant(), Enumerable.Range(0, (text ?? string.Empty).Length).ToArray());

        public string? Romanize(string text) => null;

        public PreparedSearchText Prepare(string text) => new(text ?? string.Empty, Fold(text ?? string.Empty), null, null, null);

        public TextSearchHit? Find(string query, PreparedSearchText text, int from = 0, TextSearchOptions? options = null) => Find(query, text.Original, from, options);

        public TextSearchHit? Find(string query, string text, int from = 0, TextSearchOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(query) || string.IsNullOrEmpty(text))
            {
                return null;
            }

            int index = text.IndexOf(query.Trim(), Math.Clamp(from, 0, text.Length), StringComparison.OrdinalIgnoreCase);
            return index < 0 ? null : new TextSearchHit(index, query.Trim().Length, TextSearchMatchKind.Exact);
        }
    }
}
