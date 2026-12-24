using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Actions;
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
    Setting = 5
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

    /// <summary>The title split around the match.</summary>
    public TextHighlight? TitleMatch { get; init; }

    /// <summary>A one-line excerpt around the match in the card's content.</summary>
    public TextHighlight? Snippet { get; init; }

    /// <summary>Small text on the right (the pad a card lives on).</summary>
    public string? Detail { get; init; }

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
/// Quick Open (Ctrl+P), the command palette (Ctrl+Shift+P / Ctrl+K, the "&gt;" filter) and Ask Maswadda (the "?" mode):
/// ONE search over pads, card titles and ALL card content on every pad, commands and settings. Matching and the
/// highlighted snippets come from <see cref="ITextSearchMatcherPort"/> (Arabic folding, romanized Arabic, typos); cards go
/// through <see cref="ICardSearchProvider"/> (E1's hybrid search can replace the keyword one). An empty query shows recent
/// pads, pinned pads and recent cards, so it is never empty; zero hits show a helpful message.
/// </summary>
public sealed class QuickOpenViewModel : ObservableObject
{
    /// <summary>Typing this prefix switches Quick Open into Ask Maswadda mode.</summary>
    public const string AskPrefix = "?";

    public const string PadsGroup = "Pads";
    public const string CardsGroup = "Cards";
    public const string CommandsGroup = "Commands";
    public const string SettingsGroup = "Settings";
    public const string RecentPadsGroup = "Recent pads";
    public const string PinnedPadsGroup = "Pinned pads";
    public const string RecentCardsGroup = "Recent cards";

    private const int MaxPads = 6;
    private const int MaxCards = 12;
    private const int MaxCommands = 8;
    private const int MaxSettings = 6;

    private readonly INotificationCenter _notifications;
    private readonly QuickOpenMatcher _matcher;
    private readonly ICardSearchProvider _cardSearch;
    private readonly List<QuickOpenEntry> _legacyEntries = [];
    private readonly List<QuickOpenEntry> _extraCommands = [];
    private QuickOpenCatalog _catalog = new();
    private IReadOnlyList<SearchableCard> _otherCards = [];
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _searchCts;

    private bool _isOpen;
    private bool _isCommandMode;
    private bool _isAskMode;
    private bool _isSearching;
    private bool _isLoadingCards;
    private string _query = string.Empty;
    private QuickOpenEntry? _selectedEntry;

    public QuickOpenViewModel(
        INotificationCenter notifications,
        AskMaswaddaViewModel? ask = null,
        ITextSearchMatcherPort? matcher = null,
        ICardSearchProvider? cardSearch = null)
    {
        _notifications = notifications;
        ITextSearchMatcherPort port = matcher ?? new OrdinalTextMatcher();
        _matcher = new QuickOpenMatcher(port);
        _cardSearch = cardSearch ?? new KeywordCardSearchProvider(port);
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

    /// <summary>The card search running for the current query (tests await it).</summary>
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
                OnPropertyChanged(nameof(IsEmptyResult));
            }
        }
    }

    /// <summary>True while the cards of every pad are being searched.</summary>
    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            if (SetProperty(ref _isSearching, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsEmptyResult));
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
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => IsLoadingCards ? "Reading every pad…" : IsSearching ? "Searching…" : string.Empty;

    /// <summary>Zero hits for a real query: the overlay shows <see cref="EmptyStateText"/> instead of a blank list.</summary>
    public bool IsEmptyResult => !IsAskMode && !IsSearching && FilteredEntries.Count == 0 && SearchTerm.Length > 0;

    public string EmptyStateText => IsCommandMode || Query.TrimStart().StartsWith('>')
        ? $"No command matches “{SearchTerm}”. Try a shorter word (for example “theme”, “export” or “undo”)."
        : $"Nothing matches “{SearchTerm}” in pads, cards, commands or settings.\n"
          + "Try fewer letters or one word; Arabic also matches in Latin letters (taqrir finds تقرير)."
          + (Ask is null ? string.Empty : $"\nTo change this pad, type ? first: ? {SearchTerm}");

    public string ModeBadge => IsAskMode ? "ASK MASWADDA" : IsCommandMode ? "COMMANDS" : "QUICK OPEN";

    public string ModePlaceholder => IsAskMode
        ? "Describe a change, e.g. colour the selected cards red"
        : IsCommandMode
            ? "Run a command (e.g. theme, export, undo, copy)…"
            : Ask is null
                ? "Search pads, cards, commands, settings… (> commands)"
                : "Search pads, cards, commands, settings… (> commands, ? ask)";

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value ?? string.Empty))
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

    /// <summary>The query without its mode prefix.</summary>
    private string SearchTerm
    {
        get
        {
            string raw = Query.Trim();
            return raw.StartsWith('>') ? raw[1..].Trim() : raw;
        }
    }

    /// <summary>Opens on <paramref name="catalog"/>; <paramref name="commandMode"/> starts with the "&gt;" filter.</summary>
    public void Open(QuickOpenCatalog catalog, bool commandMode = false, string initialQuery = "")
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _legacyEntries.Clear();
        _extraCommands.Clear();
        _extraCommands.AddRange(catalog.ExtraCommands.Select(c => c with { Group = CommandsGroup }));
        _otherCards = [];
        IsCommandMode = commandMode;
        _query = commandMode ? ">" : initialQuery;
        OnPropertyChanged(nameof(Query));
        IsOpen = true;
        StartLoadingOtherCards();
        ApplyFilter();
        Opened?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens with a fixed list of entries (commands), for callers without a catalog.</summary>
    public void Open(bool commandMode, IReadOnlyList<QuickOpenEntry> entries)
    {
        Open(new QuickOpenCatalog(), commandMode);
        _legacyEntries.AddRange(entries.Select(c => c.Group.Length == 0 ? c with { Group = CommandsGroup } : c));
        ApplyFilter();
    }

    public void Close()
    {
        _loadCts?.Cancel();
        _searchCts?.Cancel();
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

    private void StartLoadingOtherCards()
    {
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
                    IsLoadingCards = false;
                    ApplyFilter();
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

            _searchCts?.Cancel();
            FilteredEntries.Clear();
            SelectedEntry = null;
            return;
        }

        IsAskMode = false;
        bool commandsOnly = raw.StartsWith('>');
        string term = commandsOnly ? raw[1..].Trim() : raw;

        if (commandsOnly)
        {
            Show(CommandEntries(term, term.Length == 0 ? 120 : 40), []);
            return;
        }

        if (term.Length == 0)
        {
            Show(BrowseEntries(), []);
            return;
        }

        List<QuickOpenEntry> pads = [.. PadEntries(term), .. _legacyEntries.Where(e => e.Kind != QuickOpenKind.Command && Matches(term, e))];
        List<QuickOpenEntry> rest = [.. CommandEntries(term, MaxCommands), .. SettingEntries(term), .. AskEntry(term)];
        if (AskPadsEntry(term) is { } askPads)
        {
            // A typed question mark says it is a question; otherwise the row waits below what was found.
            (term[^1] is '?' or '؟' ? pads : rest).Insert(0, askPads);
        }

        Show(pads, rest);
        SearchCards(term, pads, rest);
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

    private List<QuickOpenEntry> CommandEntries(string term, int limit)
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
            Group = "Ask Maswadda"
        };
    }

    private QuickOpenEntry? AskPadsEntry(string term) =>
        _catalog.AskPads is not { } ask || (term[^1] is not ('?' or '؟') && !term.Contains(' '))
            ? null
            : new QuickOpenEntry(QuickOpenKind.Command, "ASK", $"Ask my pads: “\u2068{term}\u2069”", "An answer from your cards, with the cards it came from", null,
                () => ask(term))
            {
                Group = "Ask my pads"
            };

    private void SearchCards(string term, List<QuickOpenEntry> pads, List<QuickOpenEntry> rest)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        List<SearchableCard> corpus = [.. _catalog.OpenPadCards, .. _otherCards];
        if (corpus.Count == 0)
        {
            IsSearching = false;
            return;
        }

        IsSearching = true;
        PendingSearch = RunAsync();

        async Task RunAsync()
        {
            try
            {
                // Matching runs off the UI thread; awaiting resumes on the caller's (UI) context to show the results.
                int shown = -1;
                bool done = false;
                var early = new Progress<IReadOnlyList<CardSearchHit>>(found =>
                {
                    if (!done && !cts.IsCancellationRequested)
                    {
                        Show([.. pads, .. found.Select(h => CardEntry(h, CardsGroup))], rest);
                        shown = found.Count;
                    }
                });
                IReadOnlyList<CardSearchHit> hits = await Task.Run(() => _cardSearch.SearchAsync(term, corpus, MaxCards, cts.Token, early), cts.Token);
                if (!cts.IsCancellationRequested)
                {
                    done = true;
                    if (shown < 0)
                    {
                        Show([.. pads, .. hits.Select(h => CardEntry(h, CardsGroup))], rest);
                    }
                    else
                    {
                        AddCards(hits.Skip(shown), pads.Count + shown);
                    }

                    IsSearching = false;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                IsSearching = false;
                _notifications.Publish("Quick Open", $"Card search failed: {ex.Message}", ToastSeverity.Warning);
            }
        }
    }

    // Adds cards found later under the ones already listed, without moving the user's selection.
    private void AddCards(IEnumerable<CardSearchHit> hits, int at)
    {
        foreach (CardSearchHit hit in hits)
        {
            FilteredEntries.Insert(at++, CardEntry(hit, CardsGroup));
        }

        SelectedEntry ??= FilteredEntries.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmptyResult));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    private void Show(IReadOnlyList<QuickOpenEntry> first, IReadOnlyList<QuickOpenEntry> rest)
    {
        FilteredEntries.Clear();
        foreach (QuickOpenEntry entry in first.Concat(rest))
        {
            FilteredEntries.Add(entry);
        }

        SelectedEntry = FilteredEntries.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmptyResult));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    private QuickOpenEntry PadEntry(QuickOpenPad pad, string group, TextSearchHit? hit) =>
        new(QuickOpenKind.Board, pad.IsPinned ? "PIN" : "PAD", pad.Title,
            pad.IsOpen ? "Open now" : pad.FolderName is { Length: > 0 } folder ? $"In {folder}" : "Open this pad", null,
            () => _catalog.OpenPad?.Invoke(pad))
        {
            Group = group,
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
