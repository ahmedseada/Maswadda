using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.Giphy;

/// <summary>What the picker was opened for: the selected cards to suggest from, and the card to react to.</summary>
/// <param name="SourceTexts">Plain text of the selected cards (only ever given to the local model).</param>
/// <param name="SourceCardCount">How many cards the texts came from.</param>
/// <param name="ReactToItemId">The card a "React with a GIF" insert attaches to.</param>
/// <param name="ReactToTitle">That card's title, shown in the picker header.</param>
/// <param name="PreferredKind">Tab to open on.</param>
public sealed record GiphyPickerContext(
    IReadOnlyList<string> SourceTexts,
    int SourceCardCount = 0,
    Guid? ReactToItemId = null,
    string? ReactToTitle = null,
    GiphyMediaKind? PreferredKind = null)
{
    public static GiphyPickerContext Empty { get; } = new([]);

    public bool HasSourceCards => SourceCardCount > 0 && SourceTexts.Any(t => !string.IsNullOrWhiteSpace(t));
}

/// <summary>Raised when the user picks an item to insert.</summary>
public sealed class GiphyInsertRequestedEventArgs(GiphyItem item, string? searchPhrase, GiphyPickerContext context) : EventArgs
{
    public GiphyItem Item { get; } = item;
    public string? SearchPhrase { get; } = searchPhrase;
    public GiphyPickerContext Context { get; } = context;
}

/// <summary>
/// The GIF / Sticker / Video sticker picker: search with debounce, trending when empty, kind tabs, paging, lazy
/// previews, AI phrase suggestions, content rating and language, and the "add your key" state.
/// </summary>
public sealed class GiphyPickerViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(400);

    private readonly IGiphyClient _client;
    private readonly IGiphyApiKeyStore _keys;
    private readonly GiphySuggestionService _suggestions;
    private readonly ISettingsService _settings;
    private readonly IShellLauncherPort? _shell;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _previewGate = new(6, 6);

    private GiphyPickerContext _context = GiphyPickerContext.Empty;
    private GiphyMediaKind _selectedKind = GiphyMediaKind.Gif;
    private string _query = string.Empty;
    private string _describeText = string.Empty;
    private GiphyTileViewModel? _selectedTile;
    private bool _isLoading;
    private bool _isLoadingMore;
    private bool _hasMore;
    private bool _hasLoaded;
    private string? _errorMessage;
    private GiphyStatus _lastStatus = GiphyStatus.Ok;
    private string? _notice;
    private bool _isKeyEditorOpen;
    private string _apiKeyInput = string.Empty;
    private bool _isSavingKey;
    private string? _suggestedMood;
    private string? _suggestionNotice;
    private bool _isSuggesting;
    private bool _isInserting;
    private string _rating;
    private string _language;
    private int _nextOffset;
    private GiphyQuery? _lastQuery;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _debounceCts;
    private int _disposed;

    public GiphyPickerViewModel(
        IGiphyClient client,
        IGiphyApiKeyStore keys,
        GiphySuggestionService suggestions,
        ISettingsService settings,
        IShellLauncherPort? shell = null,
        ILogger<GiphyPickerViewModel>? logger = null)
    {
        _client = client;
        _keys = keys;
        _suggestions = suggestions;
        _settings = settings;
        _shell = shell;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _rating = GiphyContentOptions.NormalizeRating(settings.Current.GiphyContentRating);
        _language = GiphyContentOptions.NormalizeLanguage(settings.Current.GiphyLanguage);

        SearchNowCommand = new AsyncRelayCommand(() => RefreshAsync(), onError: OnError);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync, () => HasMore && !IsLoading && !IsLoadingMore, OnError);
        SuggestCommand = new AsyncRelayCommand(SuggestAsync, () => !IsSuggesting, OnError);
        UsePhraseCommand = new RelayCommand<string>(UsePhrase, onError: OnError);
        InsertCommand = new RelayCommand(p => RequestInsert(p as GiphyTileViewModel ?? SelectedTile), p => !IsInserting && (p is GiphyTileViewModel || SelectedTile is not null), OnError);
        SaveKeyCommand = new AsyncRelayCommand(SaveKeyAsync, () => !_isSavingKey && !string.IsNullOrWhiteSpace(ApiKeyInput), OnError);
        ChangeKeyCommand = new RelayCommand(() => IsKeyEditorOpen = true, onError: OnError);
        CancelKeyEditCommand = new RelayCommand(() => { IsKeyEditorOpen = false; ApiKeyInput = string.Empty; }, onError: OnError);
        RemoveKeyCommand = new AsyncRelayCommand(RemoveKeyAsync, () => _keys.HasKey, OnError);
        OpenDevelopersCommand = new RelayCommand(() => _shell?.OpenInDefaultApp(GiphyMessages.DevelopersUrl), onError: OnError);
        SelectKindCommand = new RelayCommand<string>(k => { if (Enum.TryParse(k, out GiphyMediaKind kind)) { SelectedKind = kind; } }, onError: OnError);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty), onError: OnError);
        OpenIntegrationsSettingsCommand = new RelayCommand(() =>
        {
            OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }, onError: OnError);
    }

    /// <summary>
    /// The GIPHY key, rating and language live in ONE place, Settings › Integrations: the picker shows them read-only and
    /// this asks the launcher to open that page (the picker closes).
    /// </summary>
    public event EventHandler? OpenSettingsRequested;

    /// <summary>"Integrations settings…" and "Set up GIPHY in Settings".</summary>
    public ICommand OpenIntegrationsSettingsCommand { get; }

    /// <summary>The content options in use, read-only ("Rating PG · English"); change them in Settings › Integrations.</summary>
    public string ContentOptionsHint =>
        $"Rating {_rating.ToUpperInvariant()} · {(string.Equals(_language, "ar", StringComparison.OrdinalIgnoreCase) ? "Arabic" : "English")}";

    public event EventHandler<GiphyInsertRequestedEventArgs>? InsertRequested;

    public event EventHandler? CloseRequested;

    public ObservableCollection<GiphyTileViewModel> Results { get; } = [];

    public ObservableCollection<string> SuggestedPhrases { get; } = [];

    public IReadOnlyList<string> Ratings => GiphyContentOptions.Ratings;

    public IReadOnlyList<string> Languages => GiphyContentOptions.Languages;

    public ICommand SearchNowCommand { get; }
    public ICommand LoadMoreCommand { get; }
    public ICommand SuggestCommand { get; }
    public ICommand UsePhraseCommand { get; }
    public ICommand InsertCommand { get; }
    public ICommand SaveKeyCommand { get; }
    public ICommand ChangeKeyCommand { get; }
    public ICommand CancelKeyEditCommand { get; }
    public ICommand RemoveKeyCommand { get; }
    public ICommand OpenDevelopersCommand { get; }
    public ICommand SelectKindCommand { get; }
    public ICommand CloseCommand { get; }

    public GiphyPickerContext Context
    {
        get => _context;
        private set
        {
            if (SetProperty(ref _context, value))
            {
                OnPropertyChanged(nameof(DescribePlaceholder));
                OnPropertyChanged(nameof(WindowTitle));
                OnPropertyChanged(nameof(ReactionBanner));
                OnPropertyChanged(nameof(IsReaction));
            }
        }
    }

    public bool IsReaction => Context.ReactToItemId is not null;

    public string? ReactionBanner => IsReaction ? $"Reacting to “{Context.ReactToTitle}”: the item is placed next to it and linked." : null;

    public string WindowTitle => IsReaction ? "React with a GIF" : "GIF / Sticker / Video sticker";

    public GiphyMediaKind SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (SetProperty(ref _selectedKind, value))
            {
                OnPropertyChanged(nameof(IsGifKind));
                OnPropertyChanged(nameof(IsStickerKind));
                OnPropertyChanged(nameof(IsVideoStickerKind));
                OnPropertyChanged(nameof(HeaderText));
                OnPropertyChanged(nameof(SearchPlaceholder));
                _ = RefreshAsync();
            }
        }
    }

    public bool IsGifKind
    {
        get => SelectedKind == GiphyMediaKind.Gif;
        set { if (value) { SelectedKind = GiphyMediaKind.Gif; } }
    }

    public bool IsStickerKind
    {
        get => SelectedKind == GiphyMediaKind.Sticker;
        set { if (value) { SelectedKind = GiphyMediaKind.Sticker; } }
    }

    public bool IsVideoStickerKind
    {
        get => SelectedKind == GiphyMediaKind.VideoSticker;
        set { if (value) { SelectedKind = GiphyMediaKind.VideoSticker; } }
    }

    /// <summary>The phrase sent to GIPHY (debounced). Empty shows trending.</summary>
    public string Query
    {
        get => _query;
        set
        {
            string next = value ?? string.Empty;
            if (next.Length > GiphyQuery.MaxSearchLength)
            {
                next = next[..GiphyQuery.MaxSearchLength];
            }

            if (SetProperty(ref _query, next))
            {
                OnPropertyChanged(nameof(HeaderText));
                ScheduleSearch();
            }
        }
    }

    public string SearchPlaceholder => $"Search GIPHY {GiphyMediaKinds.DisplayName(SelectedKind)}s…";

    /// <summary>Free text for the AI suggestion; it stays on this PC (only the resulting phrase is searched).</summary>
    public string DescribeText
    {
        get => _describeText;
        set => SetProperty(ref _describeText, value ?? string.Empty);
    }

    public string DescribePlaceholder => Context.HasSourceCards
        ? $"Using {Context.SourceCardCount} selected card(s), or describe the moment…"
        : "Describe the moment (e.g. “finally fixed the bug”)…";

    public GiphyTileViewModel? SelectedTile
    {
        get => _selectedTile;
        set
        {
            if (SetProperty(ref _selectedTile, value))
            {
                NotifyCommands(InsertCommand);
            }
        }
    }

    public string HeaderText
    {
        get
        {
            string kind = GiphyMediaKinds.DisplayName(SelectedKind) + "s";
            return string.IsNullOrWhiteSpace(Query) ? $"Trending {kind}" : $"{kind} for “{Query.Trim()}”";
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmptyResults));
                NotifyCommands(LoadMoreCommand);
            }
        }
    }

    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set
        {
            if (SetProperty(ref _isLoadingMore, value))
            {
                NotifyCommands(LoadMoreCommand);
            }
        }
    }

    public bool HasMore
    {
        get => _hasMore;
        private set
        {
            if (SetProperty(ref _hasMore, value))
            {
                NotifyCommands(LoadMoreCommand);
            }
        }
    }

    public bool IsEmptyResults => _hasLoaded && !IsLoading && !HasError && Results.Count == 0 && !IsKeyMissing;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(IsEmptyResults));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public GiphyStatus LastStatus
    {
        get => _lastStatus;
        private set => SetProperty(ref _lastStatus, value);
    }

    /// <summary>Informational line (e.g. Clips not approved, showing silent MP4s).</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(Notice);

    /// <summary>True when no usable key is stored: the picker shows how to get one instead of results.</summary>
    public bool IsKeyMissing => !_keys.HasKey;

    /// <summary>Key entry is visible when the key is missing, rejected, or the user chose "Change key".</summary>
    public bool ShowKeyPanel => IsKeyMissing || IsKeyEditorOpen;

    public bool ShowResults => !ShowKeyPanel;

    public bool IsKeyEditorOpen
    {
        get => _isKeyEditorOpen;
        set
        {
            if (SetProperty(ref _isKeyEditorOpen, value))
            {
                NotifyKeyState();
            }
        }
    }

    public string KeyPanelMessage => LastStatus == GiphyStatus.InvalidKey ? GiphyMessages.InvalidKey : GiphyMessages.MissingKey;

    public string ApiKeyInput
    {
        get => _apiKeyInput;
        set
        {
            if (SetProperty(ref _apiKeyInput, value ?? string.Empty))
            {
                NotifyCommands(SaveKeyCommand);
            }
        }
    }

    public string? SuggestedMood
    {
        get => _suggestedMood;
        private set
        {
            if (SetProperty(ref _suggestedMood, value))
            {
                OnPropertyChanged(nameof(MoodLabel));
            }
        }
    }

    public string? MoodLabel => string.IsNullOrWhiteSpace(SuggestedMood) ? null : $"Mood: {SuggestedMood}";

    public string? SuggestionNotice
    {
        get => _suggestionNotice;
        private set => SetProperty(ref _suggestionNotice, value);
    }

    public bool HasSuggestions => SuggestedPhrases.Count > 0;

    public bool IsSuggesting
    {
        get => _isSuggesting;
        private set
        {
            if (SetProperty(ref _isSuggesting, value))
            {
                NotifyCommands(SuggestCommand);
            }
        }
    }

    /// <summary>Tooltip of the Suggest button: says whether a model will run or the no-model fallback is used.</summary>
    public string SuggestToolTip => _suggestions.IsModelEnabled
        ? "Suggest 2–3 search phrases and a mood with the local text model (runs on this PC). " + GiphyMessages.PrivacyNote
        : "Suggest search phrases from keywords (no model needed; turn AI on in Settings for model suggestions). " + GiphyMessages.PrivacyNote;

    public string PrivacyNote => GiphyMessages.PrivacyNote;

    public bool IsInserting
    {
        get => _isInserting;
        set
        {
            if (SetProperty(ref _isInserting, value))
            {
                NotifyCommands(InsertCommand);
            }
        }
    }

    public string Rating
    {
        get => _rating;
        set
        {
            string normalized = GiphyContentOptions.NormalizeRating(value);
            if (SetProperty(ref _rating, normalized))
            {
                _ = PersistContentOptionsAsync();
                _ = RefreshAsync();
            }
        }
    }

    public string Language
    {
        get => _language;
        set
        {
            string normalized = GiphyContentOptions.NormalizeLanguage(value);
            if (SetProperty(ref _language, normalized))
            {
                _ = PersistContentOptionsAsync();
                if (!string.IsNullOrWhiteSpace(Query))
                {
                    _ = RefreshAsync();
                }
            }
        }
    }

    /// <summary>Resets the picker for a new opening: pre-searches with AI phrases when cards are selected.</summary>
    public async Task OpenAsync(GiphyPickerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        // Settings › Integrations may have changed the rating or language since the last open.
        _rating = GiphyContentOptions.NormalizeRating(_settings.Current.GiphyContentRating);
        _language = GiphyContentOptions.NormalizeLanguage(_settings.Current.GiphyLanguage);
        OnPropertyChanged(nameof(Rating));
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(ContentOptionsHint));
        DescribeText = string.Empty;
        SuggestedPhrases.Clear();
        SuggestedMood = null;
        SuggestionNotice = null;
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(SuggestToolTip));
        IsKeyEditorOpen = false;
        ApiKeyInput = string.Empty;
        LastStatus = GiphyStatus.Ok;
        IsInserting = false;

        // Settings › Integrations may have changed the rating or language since the last opening.
        string rating = GiphyContentOptions.NormalizeRating(_settings.Current.GiphyContentRating);
        string language = GiphyContentOptions.NormalizeLanguage(_settings.Current.GiphyLanguage);
        if (rating != _rating)
        {
            _rating = rating;
            OnPropertyChanged(nameof(Rating));
        }

        if (language != _language)
        {
            _language = language;
            OnPropertyChanged(nameof(Language));
        }

        if (context.PreferredKind is { } kind && kind != _selectedKind)
        {
            _selectedKind = kind;
            OnPropertyChanged(nameof(SelectedKind));
            OnPropertyChanged(nameof(IsGifKind));
            OnPropertyChanged(nameof(IsStickerKind));
            OnPropertyChanged(nameof(IsVideoStickerKind));
            OnPropertyChanged(nameof(SearchPlaceholder));
        }

        _query = string.Empty;
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(HeaderText));
        NotifyKeyState();

        if (context.HasSourceCards)
        {
            await SuggestAsync();
        }
        else
        {
            await RefreshAsync();
        }
    }

    /// <summary>Runs the current query from the first page.</summary>
    public async Task RefreshAsync()
    {
        CancelDebounce();
        CancellationTokenSource cts = ResetSearchToken();
        Results.Clear();
        SelectedTile = null;
        HasMore = false;
        Notice = null;
        ErrorMessage = null;
        _nextOffset = 0;

        if (IsKeyMissing)
        {
            _hasLoaded = false;
            LastStatus = GiphyStatus.MissingKey;
            NotifyKeyState();
            return;
        }

        var query = new GiphyQuery(SelectedKind, Query, 0, GiphyQuery.DefaultLimit, Rating, Language);
        IsLoading = true;
        try
        {
            GiphyResult<GiphyPage> result = await _client.GetPageAsync(query, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            ApplyPage(query, result, append: false);
        }
        catch (OperationCanceledException)
        {
            // A newer search replaced this one.
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>Loads the next page (infinite scroll).</summary>
    public async Task LoadMoreAsync()
    {
        if (_lastQuery is null || !HasMore || IsLoading || IsLoadingMore)
        {
            return;
        }

        CancellationToken token = _searchCts?.Token ?? CancellationToken.None;
        GiphyQuery query = _lastQuery with { Offset = _nextOffset };
        IsLoadingMore = true;
        try
        {
            GiphyResult<GiphyPage> result = await _client.GetPageAsync(query, token);
            if (!token.IsCancellationRequested)
            {
                ApplyPage(query, result, append: true);
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by a new search.
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    /// <summary>Downloads previews for the tiles currently visible in the grid.</summary>
    public async Task EnsurePreviewsAsync(IEnumerable<GiphyTileViewModel> visibleTiles)
    {
        CancellationToken token = _searchCts?.Token ?? CancellationToken.None;
        List<Task> loads = visibleTiles.Where(t => !t.HasPreview && !t.IsLoading && !t.HasFailed)
            .Select(t => t.EnsurePreviewAsync(_client, _previewGate, token))
            .ToList();
        try
        {
            await Task.WhenAll(loads);
        }
        catch (OperationCanceledException)
        {
            // Search changed while previews were loading.
        }
    }

    /// <summary>Called by the host after an insert attempt so the picker can show the failure or close.</summary>
    public void ReportInsertFailure(string message)
    {
        IsInserting = false;
        ErrorMessage = message;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        CancelDebounce();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _previewGate.Dispose();
    }

    private void ApplyPage(GiphyQuery query, GiphyResult<GiphyPage> result, bool append)
    {
        _hasLoaded = true;
        LastStatus = result.Status;
        if (!result.IsSuccess)
        {
            if (result.Status is GiphyStatus.MissingKey or GiphyStatus.InvalidKey)
            {
                IsKeyEditorOpen = true;
                ErrorMessage = null;
            }
            else
            {
                ErrorMessage = result.Message ?? GiphyMessages.For(result.Status);
            }

            HasMore = false;
            NotifyKeyState();
            OnPropertyChanged(nameof(IsEmptyResults));
            return;
        }

        GiphyPage page = result.Value!;
        var seen = append ? new HashSet<string>(Results.Select(r => r.Item.Id), StringComparer.Ordinal) : [];
        foreach (GiphyItem item in page.Items)
        {
            if (seen.Add(item.Id))
            {
                Results.Add(new GiphyTileViewModel(item));
            }
        }

        if (!append)
        {
            SelectedTile = Results.FirstOrDefault();
        }

        _lastQuery = query;
        _nextOffset = page.NextOffset;
        HasMore = page.HasMore(query);
        Notice = page.Notice ?? Notice;
        ErrorMessage = null;
        NotifyKeyState();
        OnPropertyChanged(nameof(IsEmptyResults));
    }

    private async Task SuggestAsync()
    {
        var texts = new List<string>();
        if (!string.IsNullOrWhiteSpace(DescribeText))
        {
            texts.Add(DescribeText);
        }
        else
        {
            texts.AddRange(Context.SourceTexts);
        }

        if (texts.Count == 0 && !string.IsNullOrWhiteSpace(Query))
        {
            texts.Add(Query);
        }

        IsSuggesting = true;
        try
        {
            GiphySuggestion suggestion = await _suggestions.SuggestAsync(texts);
            SuggestedPhrases.Clear();
            foreach (string phrase in suggestion.Phrases)
            {
                SuggestedPhrases.Add(phrase);
            }

            SuggestedMood = suggestion.Mood;
            SuggestionNotice = suggestion.Notice;
            OnPropertyChanged(nameof(HasSuggestions));

            if (SuggestedPhrases.Count > 0 && texts.Count > 0)
            {
                UsePhrase(SuggestedPhrases[0]);
            }
            else
            {
                await RefreshAsync();
            }
        }
        finally
        {
            IsSuggesting = false;
        }
    }

    private void UsePhrase(string? phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
        {
            return;
        }

        _query = phrase.Trim();
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(HeaderText));
        _ = RefreshAsync();
    }

    private void RequestInsert(GiphyTileViewModel? tile)
    {
        if (tile is null || IsInserting)
        {
            return;
        }

        IsInserting = true;
        ErrorMessage = null;
        string? phrase = string.IsNullOrWhiteSpace(Query) ? null : Query.Trim();
        InsertRequested?.Invoke(this, new GiphyInsertRequestedEventArgs(tile.Item, phrase, Context));
    }

    private async Task SaveKeyAsync()
    {
        string key = ApiKeyInput.Trim();
        if (key.Length == 0)
        {
            return;
        }

        _isSavingKey = true;
        NotifyCommands(SaveKeyCommand);
        try
        {
            await _keys.SaveKeyAsync(key);
            ApiKeyInput = string.Empty;
            LastStatus = GiphyStatus.Ok;
            IsKeyEditorOpen = false;
            NotifyKeyState();
            await RefreshAsync();
        }
        finally
        {
            _isSavingKey = false;
            NotifyCommands(SaveKeyCommand, RemoveKeyCommand);
        }
    }

    private async Task RemoveKeyAsync()
    {
        await _keys.SaveKeyAsync(null);
        Results.Clear();
        LastStatus = GiphyStatus.MissingKey;
        NotifyKeyState();
        NotifyCommands(RemoveKeyCommand);
    }

    private async Task PersistContentOptionsAsync()
    {
        try
        {
            AppSettings current = _settings.Current;
            if (current.GiphyContentRating != Rating || current.GiphyLanguage != Language)
            {
                await _settings.SaveAsync(current with { GiphyContentRating = Rating, GiphyLanguage = Language });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save GIPHY rating/language preferences.");
        }
    }

    private void ScheduleSearch()
    {
        CancelDebounce();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebouncedRefreshAsync(cts.Token);
    }

    private async Task DebouncedRefreshAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SearchDebounce, token);
            if (!token.IsCancellationRequested)
            {
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // The user kept typing.
        }
    }

    private void CancelDebounce()
    {
        CancellationTokenSource? previous = Interlocked.Exchange(ref _debounceCts, null);
        previous?.Cancel();
        previous?.Dispose();
    }

    private CancellationTokenSource ResetSearchToken()
    {
        var next = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _searchCts, next);
        previous?.Cancel();
        previous?.Dispose();
        return next;
    }

    private void NotifyKeyState()
    {
        OnPropertyChanged(nameof(IsKeyMissing));
        OnPropertyChanged(nameof(ShowKeyPanel));
        OnPropertyChanged(nameof(ShowResults));
        OnPropertyChanged(nameof(KeyPanelMessage));
        OnPropertyChanged(nameof(IsEmptyResults));
    }

    private void OnError(Exception ex)
    {
        _logger.LogError(ex, "GIPHY picker action failed.");
        IsInserting = false;
        ErrorMessage = $"Something went wrong: {ex.Message}";
    }
}
