using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Application.Teams;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>One chat of Microsoft Teams in a card.</summary>
public sealed class TeamsChatElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TeamsChat;
    public override string DisplayName => "Teams Chat";
    public override string? SettingsKey => nameof(AppSettings.AzureDevOpsClientId);
    public override IReadOnlyList<string> OtherNames => ["teams", "microsoft teams", "message", "messages", "colleagues", "تيمز", "محادثة تيمز", "رسائل"];
    public override string Description => "One of your Microsoft Teams chats: read it and answer. For work and school accounts. New messages come when you open or refresh the card";
    public override string BadgeColor => "#4F52B2";
    public override string IconKey => "IconElementTeamsChat";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 32;
    public override Size DefaultSize => new(360, 460);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Teams/TeamsChatElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TeamsChatElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new TeamsChatElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new TeamsChatElementViewModel(this, model, services);
}

/// <summary>What the body of the card shows.</summary>
public enum TeamsCardView
{
    /// <summary>Reads the sign-in of this PC.</summary>
    Loading,
    NotSetUp,
    SignedOut,

    /// <summary>The user signs in in the browser.</summary>
    Code,
    Choosing,
    Chat
}

/// <summary>
/// The chat of the card. Microsoft forbids asking for changes again and again, so the messages are read only when the user opens
/// the pad, comes back to the window, writes, or refreshes: there is no timer, and there must be none (<see cref="ITeamsPort"/>).
/// Messages are in memory only; the card stores which chat it is.
/// </summary>
public sealed class TeamsChatElementViewModel : CoreElementViewModel<TeamsChatElementCore>
{
    /// <summary>Messages on the card at most; Teams shows the older ones.</summary>
    public const int MostRows = 500;

    private const int KeptWhenHidden = 60;
    private const int MostChatsShown = 100;

    /// <summary>Messages that are laid out before the window may answer a key again.</summary>
    private const int AtOnce = 4;

    /// <summary>Coming back to the window again and again does not ask each time.</summary>
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BetweenClicks = TimeSpan.FromSeconds(2);

    /// <summary>The clock of this PC and Microsoft's may differ by this much.</summary>
    private static readonly TimeSpan ClockError = TimeSpan.FromMinutes(2);

    private readonly ITeamsPort? _port;
    private readonly ISettingsService? _settings;
    private readonly List<TeamsChat> _chats = [];
    private TeamsOutbox? _outbox;
    private DateTimeOffset _askedAt;
    private string? _chatId;
    private string? _older;
    private string? _moreChats;
    private string? _note;
    private string _search = string.Empty;
    private string _account = string.Empty;
    private bool _hasChats;
    private bool _isReady;
    private bool _isShown;
    private bool _isChoosing;
    private bool _isReading;
    private bool _isReadingOlder;
    private bool _isReadingChats;
    private int _chatVersion;

    public TeamsChatElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _port = GetAppService<ITeamsPort>();
        _settings = GetAppService<ISettingsService>();
        SignInCommand = new AsyncRelayCommand(() => _port is { } port && IsOwn ? Task.Run(port.SignIn.SignInAsync) : Task.CompletedTask, onError: ex => OnError("Sign in", ex), allowReentrancy: true);
        CancelCommand = new RelayCommand(() => _port?.SignIn.Cancel(), onError: ex => OnError("Cancel", ex));
        CopyCodeCommand = new RelayCommand(() => CopyText(Code, "The code"), onError: ex => OnError("Copy", ex));
        OpenCodePageCommand = new RelayCommand(() => OpenAddress(CodePage), onError: ex => OnError("Open Microsoft", ex));
        SignOutCommand = new AsyncRelayCommand(SignOutAsync, onError: ex => OnError("Sign out", ex));
        SetUpCommand = new RelayCommand(() => GetAppService<SettingsViewModel>()?.OpenAt(nameof(AppSettings.AzureDevOpsClientId)), onError: ex => OnError("Settings", ex));
        ChooseChatCommand = new RelayCommand(StartChoosing, () => CanChoose, ex => OnError("Choose a chat", ex));
        CancelChoosingCommand = new RelayCommand(StopChoosing, onError: ex => OnError("Cancel", ex));
        PickCommand = new AsyncRelayCommand<TeamsChat>(PickAsync, onError: ex => OnError("Choose a chat", ex));
        PickFirstCommand = new AsyncRelayCommand(() => PickAsync(Chats.Count > 0 ? Chats[0] : null), onError: ex => OnError("Choose a chat", ex));
        MoreChatsCommand = new AsyncRelayCommand(ReadChatsAsync, onError: ex => OnError("Look further", ex));
        RefreshCommand = new AsyncRelayCommand(() => ReadAsync(BetweenClicks), onError: ex => OnError("Refresh", ex));
        OlderCommand = new RelayCommand(ReadOlder, onError: ex => OnError("Older messages", ex));
        SendCommand = new RelayCommand(Send, onError: ex => OnError("Send", ex));
        SendAgainCommand = new RelayCommand<TeamsMessageRow>(SendAgain, onError: ex => OnError("Send again", ex));
        RemoveCommand = new RelayCommand<TeamsMessageRow>(Remove, onError: ex => OnError("Remove", ex));
        OpenTeamsCommand = new RelayCommand(() => OpenAddress(TeamsAddress.Of(_chatId!)), () => _chatId is not null, ex => OnError("Open in Teams", ex));
        if (_port is not null)
        {
            _port.SignIn.Changed += OnSignInChanged;
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged += OnSettingsChanged;
        }
    }

    public ICommand SignInCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand CopyCodeCommand { get; }

    public ICommand OpenCodePageCommand { get; }

    public ICommand SignOutCommand { get; }

    public ICommand SetUpCommand { get; }

    /// <summary>Shows the list of the user's chats.</summary>
    public ICommand ChooseChatCommand { get; }

    public ICommand CancelChoosingCommand { get; }

    public ICommand PickCommand { get; }

    public ICommand PickFirstCommand { get; }

    public ICommand MoreChatsCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand OlderCommand { get; }

    public ICommand SendCommand { get; }

    public ICommand SendAgainCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand OpenTeamsCommand { get; }

    /// <summary>Opens an address in the browser; tests replace it.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    /// <summary>The messages, the newest last, and after them those on their way.</summary>
    public ObservableCollection<TeamsMessageRow> Rows { get; } = [];

    /// <summary>The chats that fit the search, the newest first.</summary>
    public IReadOnlyList<TeamsChat> Chats { get; private set; } = [];

    /// <summary>The last reading; a test waits for it.</summary>
    public Task Reading { get; private set; } = Task.CompletedTask;

    /// <summary>The last sending; a test waits for it.</summary>
    public Task Sending { get; private set; } = Task.CompletedTask;

    /// <summary>After a message was lost, the time until the card looks for it in the chat.</summary>
    public TimeSpan LookForLostAfter { get; set; } = TimeSpan.FromSeconds(2);

    public TeamsCardView View => !_isReady || SignInState is not { } state ? TeamsCardView.Loading : state.Status switch
    {
        RepositorySignInStatus.NotSetUp => TeamsCardView.NotSetUp,
        RepositorySignInStatus.Starting or RepositorySignInStatus.Waiting => TeamsCardView.Code,
        RepositorySignInStatus.SignedIn => _isChoosing || _chatId is null ? TeamsCardView.Choosing : TeamsCardView.Chat,
        _ => TeamsCardView.SignedOut
    };

    public bool ShowsLoading => View == TeamsCardView.Loading && IsOwn && _port is not null;

    public bool ShowsNotSetUp => View == TeamsCardView.NotSetUp;

    public bool ShowsSignIn => View == TeamsCardView.SignedOut;

    public bool ShowsCode => View == TeamsCardView.Code;

    public bool ShowsChoosing => View == TeamsCardView.Choosing;

    public bool ShowsChat => View == TeamsCardView.Chat;

    /// <summary>Why the last sign-in did not work, or that it ended.</summary>
    public string SignInNote => SignInState is { Message.Length: > 0 } state ? state.Message
        : SignInState?.Status == RepositorySignInStatus.SignInAgain ? "Your sign-in has ended. Sign in again." : string.Empty;

    public bool HasSignInNote => SignInNote.Length > 0;

    public string Code => SignInState?.Code ?? string.Empty;

    public bool HasCode => Code.Length > 0;

    public string CodeText => HasCode ? "Type this code on Microsoft's page." : "Asking Microsoft for a code…";

    public string CodePage => _port?.SignIn.CodeAddress ?? string.Empty;

    public string ChatName => ElementCore.Data.Name ?? "Chat";

    public string ChatToolTip => $"{ChatName}{(string.IsNullOrWhiteSpace(_account) ? string.Empty : $"\nYou are {_account.Trim()}")}\nClick to choose another chat. New messages come when you open or refresh the card.";

    public string Draft
    {
        get => _outbox?.Draft ?? string.Empty;
        set
        {
            if (_outbox is { } outbox && outbox.Draft != value)
            {
                outbox.Draft = value;
                Notify(nameof(Draft), nameof(DraftDirection));
            }
        }
    }

    public FlowDirection DraftDirection => Maswadda.Application.Services.ScriptDriftGuard.IsPrimarilyArabic(Draft) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>What the chat could not do last, in words for the user.</summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
            }
        }
    }

    public bool HasNote => _note is not null;

    public bool IsReading => _isReading;

    /// <summary>The first messages of the chat are on their way.</summary>
    public bool IsLoadingMessages => _isReading && Rows.Count == 0;

    public bool IsEmptyChat => _askedAt != default && !_isReading && !HasNote && Rows.Count == 0;

    public bool IsReadingOlder => _isReadingOlder;

    public bool ShowsOlder => _older is not null && !_isReadingOlder && ChatRows < MostRows;

    /// <summary>Set before older messages come above, so that the messages on the screen stay where they are.</summary>
    public bool IsAddingOlder { get; set; }

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                ShowChats();
            }
        }
    }

    public bool IsLoadingChats => _isReadingChats && _chats.Count == 0;

    public bool CanLookFurther => _moreChats is not null && !_isReadingChats;

    public string ChatsText => _isReadingChats || HasNote || !_hasChats || Chats.Count > 0 ? string.Empty
        : _chats.Count == 0 ? "You have no chats yet."
        : _moreChats is null ? "No chat has this name."
        : $"Not among your newest {_chats.Count} chats.";

    public bool HasChatsText => ChatsText.Length > 0;

    public bool CanStopChoosing => _chatId is not null;

    /// <summary>What people write to each other is private: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanChoose => IsOwn && !IsHeld;

    private RepositorySignInState? SignInState => IsOwn ? _port?.SignIn.State : null;

    private DateTimeOffset Now => GetAppService<IDateTimeProvider>()?.UtcNow ?? DateTimeOffset.UtcNow;

    private int ChatRows => Rows.Count - (_outbox?.Rows.Count ?? 0);

    /// <summary>The user sees the card (again), or left it. Seeing it reads the newest messages, not more than once in a while.</summary>
    public void Look(bool isShown)
    {
        _isShown = isShown;
        if (!isShown)
        {
            if (Rows.Count > KeptWhenHidden)
            {
                ForgetMessages(); // the newest ones are read again when the user comes back
            }

            return;
        }

        if (IsOwn && _port is { } port)
        {
            Reading = LookAsync(port);
        }
    }

    /// <summary>Reads the messages before the oldest one on the card.</summary>
    public void ReadOlder()
    {
        if (ShowsOlder && _chatId is { } chat && _port is { } port)
        {
            Reading = ReadOlderAsync(port, chat, _older!);
        }
    }

    /// <summary>A click on a link, a picture or a file of a message.</summary>
    public void Open(TeamsPart part, TeamsMessageRow? row)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.OpensTeams && _chatId is { } chat)
        {
            OpenAddress(TeamsAddress.Of(chat, row?.Message.Id));
        }
        else if (TeamsText.SafeAddress(part.Address) is { } address)
        {
            OpenAddress(address);
        }
    }

    protected override void OnCoreReloaded()
    {
        if (ElementCore.Data.ChatId != _chatId)
        {
            _chatId = ElementCore.Data.ChatId;
            _isChoosing = false;
            UseChat();
            if (_isShown)
            {
                Look(isShown: true);
            }
        }

        NotifyView();
    }

    protected override void OnDisposing()
    {
        if (_port is not null)
        {
            _port.SignIn.Changed -= OnSignInChanged; // a sign-in that waits goes on: it belongs to the app, not to this card
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged -= OnSettingsChanged;
        }

        _chatVersion++;
        UseOutbox(null); // what is on its way goes on, and is on the card when it opens again
        base.OnDisposing();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (SignInState?.Status is not (RepositorySignInStatus.SignedIn or RepositorySignInStatus.SignInAgain))
        {
            return;
        }

        if (_chatId is not null)
        {
            Add("teams.choose", "Choose Another Chat…", ChooseChatCommand, 0);
            Add("teams.refresh", "Refresh", RefreshCommand, 1);
            Add("teams.open", "Open in Teams", OpenTeamsCommand, 2);
        }

        Add("teams.switch", "Switch Microsoft Account…", SignInCommand, 3);
        Add("teams.signOut", "Sign Out of Microsoft Teams…", SignOutCommand, 4);

        void Add(string id, string label, ICommand command, int order) =>
            actions.Add(new ActionDescriptor(id, label, command) { Group = ActionGroups.Element, Order = order, Placement = ActionPlacement.ContextMenu });
    }

    // ---------------------------------------------------------------- the sign-in

    private async Task LookAsync(ITeamsPort port)
    {
        try
        {
            if (!_isReady)
            {
                await Task.Run(port.SignIn.LoadAsync); // decrypting asks Windows
                if (IsDisposed)
                {
                    return;
                }

                _isReady = true;
                UseAccount();
            }

            await ReadAsync(BetweenLooks);
        }
        catch (Exception ex)
        {
            OnError("Teams Chat", ex);
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        if (_isReady)
        {
            OnSignInChanged();
        }
    }

    private void OnSignInChanged() => _ = DeliveryBus.RunOnUiAsync(async () =>
    {
        if (IsDisposed || !_isReady || _port is not { } port)
        {
            return;
        }

        try
        {
            await Task.Run(port.SignIn.LoadAsync); // another application ID in Settings is another sign-in
            if (!IsDisposed && UseAccount() && _isShown)
            {
                await ReadAsync(TimeSpan.Zero);
            }
        }
        catch (Exception ex)
        {
            OnError("Teams Chat", ex);
        }
    });

    /// <returns>True when the user signed in, or another account did.</returns>
    private bool UseAccount()
    {
        string account = SignInState is { Status: RepositorySignInStatus.SignedIn } state ? $"{state.Account} " : string.Empty; // never empty while signed in
        bool isNew = account.Length > 0 && account != _account;
        if (account != _account && SignInState?.Status is not (RepositorySignInStatus.Starting or RepositorySignInStatus.Waiting))
        {
            _account = account;
            _chats.Clear();
            _hasChats = false;
            _moreChats = null;
            ShowChats();
            UseChat();
        }

        NotifyView();
        return isNew;
    }

    private async Task SignOutAsync()
    {
        if (_port?.SignIn is not { } signIn || Tools?.Dialogs is not { } dialogs
            || !await dialogs.ConfirmAsync(
                "Sign out of Microsoft Teams?",
                $"The saved sign-in{(signIn.State.Account.Length > 0 ? $" of {signIn.State.Account}" : string.Empty)} is removed from this PC, for all Teams Chat cards. Your chats stay in Teams.\n\nMicrosoft still lists Maswadda as allowed until you revoke it there. Its page opens next.",
                "Sign out"))
        {
            return;
        }

        string page = signIn.RevokeAddress;
        if (!await Task.Run(signIn.SignOutAsync))
        {
            OpenAddress(page);
        }
    }

    // ---------------------------------------------------------------- choosing a chat

    private void StartChoosing()
    {
        _isChoosing = true;
        Note = null;
        Search = string.Empty;
        _hasChats = false; // the list is as new as the click
        _chats.Clear();
        _moreChats = null;
        ShowChats();
        NotifyView();
        Reading = ReadChatsAsync();
    }

    private void StopChoosing()
    {
        if (CanStopChoosing)
        {
            _isChoosing = false;
            Note = null;
            NotifyView();
        }
    }

    private async Task ReadChatsAsync()
    {
        if (_isReadingChats || _port is not { } port || SignInState?.Status != RepositorySignInStatus.SignedIn || (_hasChats && _moreChats is null))
        {
            return;
        }

        string account = _account;
        string? next = _moreChats;
        _isReadingChats = true;
        Note = null;
        NotifyChats();
        try
        {
            RepositoryResult<TeamsPage<TeamsChat>> result = await Task.Run(() => port.GetChatsAsync(next));
            if (IsDisposed || account != _account || next != _moreChats)
            {
                return;
            }

            if (result.Value is not { } page)
            {
                Note = result.Message;
                return;
            }

            _hasChats = true;
            _moreChats = page.Next;
            _chats.AddRange(page.Items.Where(c => _chats.TrueForAll(k => k.Id != c.Id)));
            ShowChats();
        }
        finally
        {
            _isReadingChats = false;
            NotifyChats();
        }
    }

    private void ShowChats()
    {
        string[] words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CompareInfo compare = CultureInfo.CurrentCulture.CompareInfo;
        Chats = [.. _chats.Where(c => Array.TrueForAll(words, w => Has(c.Name, w) || Has(c.People, w))).Take(MostChatsShown)];
        OnPropertyChanged(nameof(Chats));
        NotifyChats();

        bool Has(string text, string word) => compare.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
    }

    private async Task PickAsync(TeamsChat? chat)
    {
        if (chat is null || !CanChoose)
        {
            return;
        }

        _isChoosing = false;
        Note = null;
        await ApplyAsync(core => core.Set(chat.Id, chat.Name)); // another chat is read by OnCoreReloaded
        NotifyView();
    }

    // ---------------------------------------------------------------- reading

    private void UseChat()
    {
        UseOutbox(null); // also what is on its way in the other chat leaves the card
        ForgetMessages();
        Note = null;
        UseOutbox(_chatId is { } chat && _account.Length > 0 ? GetAppService<TeamsOutboxes>()?.Of(Id, chat, _account) : null);
        foreach (TeamsMessageRow row in _outbox?.Rows ?? [])
        {
            Rows.Add(row);
        }

        Notify(nameof(Draft), nameof(DraftDirection));
        NotifyMessages();
    }

    private void UseOutbox(TeamsOutbox? outbox)
    {
        if (_outbox is not null)
        {
            _outbox.Arrived -= OnArrived;
            _outbox.Lost -= OnLost;
        }

        _outbox = outbox;
        if (outbox is not null)
        {
            outbox.Arrived += OnArrived;
            outbox.Lost += OnLost;
        }
    }

    private void ForgetMessages()
    {
        _chatVersion++; // an answer that is on its way is not for this list
        _isReading = false;
        _isReadingOlder = false;
        _askedAt = default;
        _older = null;
        for (int i = ChatRows - 1; i >= 0; i--)
        {
            Rows.RemoveAt(i);
        }

        NotifyMessages();
    }

    private async Task ReadAsync(TimeSpan atLeast)
    {
        if (ShowsChoosing && !_hasChats)
        {
            await ReadChatsAsync();
        }

        if (!ShowsChat || _isReading || _port is not { } port || _chatId is not { } chat || (_askedAt != default && Now - _askedAt < atLeast))
        {
            return;
        }

        int version = _chatVersion;
        _askedAt = Now;
        _isReading = true;
        NotifyMessages();
        try
        {
            RepositoryResult<TeamsPage<TeamsMessage>> result = await Task.Run(() => port.GetMessagesAsync(chat));
            if (IsDisposed || version != _chatVersion)
            {
                return;
            }

            Note = result.Problem == RepositoryProblem.None ? null : result.Message;
            if (result.Value is { } page)
            {
                await ShowAsync(page, version);
            }
        }
        finally
        {
            if (version == _chatVersion)
            {
                _isReading = false;
                NotifyMessages();
            }
        }
    }

    private async Task ReadOlderAsync(ITeamsPort port, string chat, string next)
    {
        int version = _chatVersion;
        _isReadingOlder = true;
        NotifyMessages();
        try
        {
            RepositoryResult<TeamsPage<TeamsMessage>> result = await Task.Run(() => port.GetMessagesAsync(chat, next));
            if (IsDisposed || version != _chatVersion || _older != next)
            {
                return;
            }

            Note = result.Problem == RepositoryProblem.None ? null : result.Message;
            if (result.Value is { } page)
            {
                _older = page.Next;
                foreach (TeamsMessage[] some in page.Items.Chunk(AtOnce))
                {
                    IsAddingOlder = true;
                    foreach (TeamsMessage message in some)
                    {
                        Put(message);
                    }

                    ShowWho();
                    await LetWindowAnswerAsync();
                    if (IsDisposed || version != _chatVersion)
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            OnError("Older messages", ex);
        }
        finally
        {
            if (version == _chatVersion)
            {
                _isReadingOlder = false;
                NotifyMessages();
            }
        }
    }

    /// <summary>Puts the newest messages on the card.</summary>
    private async Task ShowAsync(TeamsPage<TeamsMessage> page, int version)
    {
        foreach (TeamsMessageRow unnamed in Rows.Take(ChatRows).Where(r => r.Message.Id.Length == 0).ToArray())
        {
            Rows.Remove(unnamed); // it comes now, with its ID
        }

        Dictionary<string, TeamsMessage> all = page.Items.GroupBy(m => m.Id).ToDictionary(g => g.Key, g => g.First());
        bool goesOn = Rows.Take(ChatRows).Any(r => all.ContainsKey(r.Message.Id));
        if (!goesOn && (page.Items.Count > 0 || ChatRows == 0))
        {
            // There may be messages between the ones on the card and these. The list starts again, so that no gap looks like none.
            DateTimeOffset newest = page.Items.Count > 0 ? page.Items.Max(m => m.At) : default;
            for (int i = ChatRows - 1; i >= 0; i--)
            {
                if (Rows[i].Message.At <= newest)
                {
                    Rows.RemoveAt(i);
                }
            }

            _older = page.Next;
        }

        foreach (TeamsMessage[] some in page.Items.Reverse().Chunk(AtOnce))
        {
            foreach (TeamsMessage message in some)
            {
                if (Rows.All(r => r.Message.Id != message.Id) && FindLost(message) is { } lost)
                {
                    _outbox!.Take(lost, message); // it did arrive
                }
                else
                {
                    Put(message);
                }
            }

            ShowWho();
            await LetWindowAnswerAsync();
            if (IsDisposed || version != _chatVersion)
            {
                return; // another chat is on the card now
            }
        }

        while (ChatRows > MostRows)
        {
            Rows.RemoveAt(0);
            _older = null; // it would leave a gap; Teams has the rest
        }

        ShowWho();
    }

    private static async Task LetWindowAnswerAsync()
    {
        if (SynchronizationContext.Current is DispatcherSynchronizationContext)
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    private TeamsMessageRow? FindLost(TeamsMessage message) => !message.IsMine ? null : _outbox?.Rows.FirstOrDefault(r =>
        r.State == TeamsSendState.Unsure && message.At >= r.Message.At - ClockError && Plain(r.Message.Text) == Plain(message.Text));

    private static string Plain(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Puts a message in its place, or renews the one that is there.</summary>
    private void Put(TeamsMessage message)
    {
        int count = ChatRows;
        int at = count;
        for (int i = count - 1; i >= 0; i--)
        {
            if (Rows[i].Message.Id == message.Id)
            {
                Rows[i].Message = message;
                return;
            }

            if (Rows[i].Message.At > message.At)
            {
                at = i;
            }
        }

        Rows.Insert(at, new TeamsMessageRow(message));
    }

    /// <summary>The name stands over the first of several messages by the same person.</summary>
    private void ShowWho()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].ShowsWho = i == 0 || Rows[i - 1].IsEvent || Rows[i - 1].From != Rows[i].From || Rows[i].Message.At - Rows[i - 1].Message.At > TimeSpan.FromMinutes(10);
        }
    }

    // ---------------------------------------------------------------- sending

    private void Send()
    {
        if (!ShowsChat || _port is not { } port || _outbox is not { } outbox || string.IsNullOrWhiteSpace(outbox.Draft))
        {
            return;
        }

        string text = outbox.Draft.Trim().ReplaceLineEndings("\n");
        if (text.Length > TeamsAddress.LongestMessage)
        {
            Note = $"This is too long for one message. It has {text.Length:N0} characters; up to {TeamsAddress.LongestMessage:N0} go.";
            return;
        }

        Note = null;
        TeamsMessageRow row = outbox.Add(text, port.SignIn.State.Account, Now);
        Rows.Add(row);
        Draft = string.Empty;
        NotifyMessages();
        Sending = outbox.SendAsync(port, row);
    }

    private void SendAgain(TeamsMessageRow? row)
    {
        if (row is { CanSendAgain: true } && ShowsChat && _port is { } port && _outbox is { } outbox)
        {
            Sending = outbox.SendAsync(port, row);
        }
    }

    private void Remove(TeamsMessageRow? row)
    {
        if (row is { CanSendAgain: true } && _outbox is { } outbox)
        {
            outbox.Remove(row);
            Rows.Remove(row);
            NotifyMessages();
        }
    }

    private void OnArrived(TeamsMessageRow row, TeamsMessage message)
    {
        Rows.Remove(row);
        if (message.Id.Length > 0)
        {
            Put(message);
        }
        else
        {
            Rows.Insert(ChatRows, row); // sent, but without its ID: the next reading brings it with one
            _askedAt = default;
        }

        ShowWho();
        NotifyMessages();
    }

    private void OnLost(TeamsMessageRow row) => Reading = LookForLostAsync();

    /// <summary>One look at the chat, so that the user knows whether the message arrived.</summary>
    private async Task LookForLostAsync()
    {
        try
        {
            await Task.Delay(LookForLostAfter);
            await ReadAsync(TimeSpan.Zero);
        }
        catch (Exception ex)
        {
            OnError("Teams Chat", ex);
        }
    }

    private void NotifyMessages() => Notify(nameof(IsReading), nameof(IsLoadingMessages), nameof(IsEmptyChat), nameof(IsReadingOlder), nameof(ShowsOlder));

    private void NotifyChats() => Notify(nameof(IsLoadingChats), nameof(CanLookFurther), nameof(ChatsText), nameof(HasChatsText));

    private void NotifyView()
    {
        Notify(nameof(View), nameof(ShowsLoading), nameof(ShowsNotSetUp), nameof(ShowsSignIn), nameof(ShowsCode), nameof(ShowsChoosing), nameof(ShowsChat), nameof(SignInNote), nameof(HasSignInNote),
            nameof(Code), nameof(HasCode), nameof(CodeText), nameof(CodePage), nameof(ChatName), nameof(ChatToolTip), nameof(CanStopChoosing));
        RaiseCanExecute(ChooseChatCommand, OpenTeamsCommand);
    }

    private void OnError(string what, Exception ex) => Notifications.ReportCrash(what, ex);
}
