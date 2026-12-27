using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.AskPads;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.App.PadChat;

/// <summary>
/// The chat beside the pad: one conversation per pad about the cards selected on it. It writes nothing on the pad; an answer
/// becomes a card when the user adds or drags it.
/// </summary>
public sealed class PadChatViewModel : DrawerViewModelBase, IDisposable
{
    private const int CountedAtOnce = 4_000; // characters
    private int _noteCount;
    private readonly IPadChatPort _port;
    private readonly BoardViewModel _board;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly ITokenCounterPort? _tokens;
    private readonly Dictionary<Guid, PadChatConversation> _pads = [];
    private PadChatConversation? _current;

    public PadChatViewModel(
        IPadChatPort port, BoardViewModel board, ISettingsService settings, IUiDeliveryBus bus, INotificationCenter notifications, ITokenCounterPort? tokens = null,
        ChatModelListing? models = null, IModelLeaseManagerPort? leases = null, IClipboardPort? clipboard = null, IChatModelSettingsPort? modelSettings = null)
        : base(ex => notifications.ReportCrash("Chat", ex))
    {
        _port = port;
        _board = board;
        _settings = settings;
        _bus = bus;
        _notifications = notifications;
        _tokens = tokens;
        ModelChoice = new ChatModelChoiceViewModel(models);
        ModelSettings = modelSettings is null ? null
            : new ChatModelSettingsViewModel(modelSettings, settings, () => new ChatModelTarget(ModelChoice.SelectedPath, IsAgent: false), leases, onError: Report);
        ModelChoice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath))
            {
                _ = ModelChoice.UnloadOthersAsync(leases, Report);
            }
        };
        SendCommand = new AsyncRelayCommand(SendAsync, onError: Report, allowReentrancy: true); // another pad's chat may be answering
        StopCommand = new RelayCommand(() => Stop(Current), onError: Report);
        RetryCommand = new AsyncRelayCommand(RetryAsync, onError: Report, allowReentrancy: true);
        NewChatCommand = new RelayCommand(StartAgain, onError: Report);
        ForgetCardsCommand = new RelayCommand(() => SetCards(Current, []), onError: Report);
        ForgetCardCommand = new RelayCommand<PadChatCard>(card => SetCards(Current, [.. Current?.Cards.Where(c => c != card) ?? []]), onError: Report);
        CopyCommand = new RelayCommand<object>(copied => ChatTurnRow.Copy(copied, clipboard, _notifications), onError: Report);
        AddCardCommand = new AsyncRelayCommand<PadChatTurn>(AddCardAsync, onError: Report);
        _board.PropertyChanged += OnBoardPropertyChanged;
        if (_tokens is not null)
        {
            _tokens.EstimatesChanged += OnEstimatesChanged;
        }

        ShowPad();
    }

    public ICommand SendCommand { get; }

    /// <summary>Ends the answer being written; what is there stays in the chat.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Asks the last question again and drops its answer.</summary>
    public ICommand RetryCommand { get; }

    /// <summary>Forgets this pad's conversation.</summary>
    public ICommand NewChatCommand { get; }

    public ICommand ForgetCardsCommand { get; }

    /// <summary>Talks without one of the cards.</summary>
    public ICommand ForgetCardCommand { get; }

    /// <summary>The model that answers here, for as long as the app is open.</summary>
    public ChatModelChoiceViewModel ModelChoice { get; }

    /// <summary>The settings of that model (M11).</summary>
    public ChatModelSettingsViewModel? ModelSettings { get; }

    /// <summary>Copies a turn's answer, or the code given.</summary>
    public ICommand CopyCommand { get; }

    /// <summary>Puts a turn's answer on the pad as a card.</summary>
    public ICommand AddCardCommand { get; }

    /// <summary>The open pad's chat; null when no pad is open.</summary>
    public PadChatConversation? Current
    {
        get => _current;
        private set => SetProperty(ref _current, value);
    }

    public bool CloseOnEscape()
    {
        bool wasOpen = IsOpen;
        Close();
        return wasOpen;
    }

    public void Dispose()
    {
        _board.PropertyChanged -= OnBoardPropertyChanged;
        if (_tokens is not null)
        {
            _tokens.EstimatesChanged -= OnEstimatesChanged;
        }

        foreach (PadChatConversation chat in _pads.Values)
        {
            Stop(chat);
        }
    }

    protected override void OnOpened()
    {
        FollowSelection();
        Current?.RefreshStart();
        _ = ListModelsAsync();
    }

    private async Task ListModelsAsync()
    {
        try
        {
            await ModelChoice.ListAsync(withFits: true);
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private Task SendAsync()
    {
        if (Current is not { IsAnswering: false } chat || string.IsNullOrWhiteSpace(chat.Draft))
        {
            return Task.CompletedTask;
        }

        string question = chat.Draft.Trim();
        chat.Draft = string.Empty;
        return AskAsync(chat, question);
    }

    private Task RetryAsync()
    {
        if (Current is not { IsAnswering: false, Turns: [.., PadChatTurn last] } chat)
        {
            return Task.CompletedTask;
        }

        chat.Turns.Remove(last);
        return AskAsync(chat, last.Question);
    }

    private async Task AskAsync(PadChatConversation chat, string question)
    {
        using var running = new CancellationTokenSource();
        var turn = new PadChatTurn(question, new AnswerPreview(question, _bus, _ => running.Cancel()));
        var request = new PadChatRequest(TextsOf(chat), chat.History(), question, _settings.Current.EnableThinkingReasoningCards, ModelChoice.SelectedPath);
        chat.Turns.Add(turn);
        chat.Running = running;

        AiResult<PadChatReply> result;
        try
        {
            result = await Task.Run(() => _port.ReplyAsync(request, turn.Answer, running.Token));
        }
        catch (Exception ex)
        {
            result = AiResult<PadChatReply>.Fail($"The chat stopped: {ex.Message}");
        }

        chat.Running = null;
        if (running.IsCancellationRequested)
        {
            turn.End(turn.Answer.HasText ? turn.Answer.Text : null, "Stopped.");
        }
        else if (result.Value is { } reply)
        {
            turn.Answer.ReportReasoning(reply.Reasoning ?? string.Empty);
            turn.End(reply.Answer, reply.Notice);
        }
        else
        {
            turn.Answer.Report(string.Empty);
            turn.End(null, result.Message);
        }
    }

    private static void Stop(PadChatConversation? chat)
    {
        if (chat?.Running is { } running)
        {
            chat.Turns.LastOrDefault()?.Answer.Close(); // "New chat" may have emptied the list already
            running.Cancel();
        }
    }

    private void StartAgain()
    {
        Stop(Current);
        Current?.Turns.Clear();
    }

    private async Task AddCardAsync(PadChatTurn? turn)
    {
        if (turn?.Text is { } text)
        {
            await AnswerCards.AddAsync(_board, _notifications, turn.Question, text);
        }
    }

    // ---------------------------------------------------------------- pad and cards

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
        {
            ShowPad();
        }
        else if (e.PropertyName == nameof(BoardViewModel.HasSelection))
        {
            FollowSelection();
        }
    }

    private void ShowPad()
    {
        if (_board.ActiveBoard is not { } pad)
        {
            Current = null;
            return;
        }

        if (!_pads.TryGetValue(pad.Id, out PadChatConversation? chat))
        {
            _pads[pad.Id] = chat = new PadChatConversation(NewMessage, () => pad.Id == _board.ActiveBoard?.Id ? _board.Items.Where(ChatMessageBox.CanName).Select(ChatMessageBox.TitleOf) : []);
        }

        Current = chat;
    }

    // The box of a pad that is not open can still hold text, but only the open pad's cards can be named.
    private ChatMessageBox NewMessage(PadChatConversation chat) => new(
        SendCommand,
        () => chat == Current ? _board.Items : [],
        card => chat.Cards.Any(c => c.Id == card.Id && c.IsChosen),
        card => SetCards(chat, [.. chat.Cards.Where(c => c.Id != card.Id), new PadChatCard(card.Id, ChatMessageBox.TitleOf(card), IsChosen: true)]));

    // Clearing the selection keeps the cards: a click on the empty pad must not change what the chat is about.
    private void FollowSelection()
    {
        if (IsOpen && _board.GetSelectedItems() is { Count: > 0 } selected && selected[0].BoardId == _board.ActiveBoard?.Id)
        {
            List<PadChatCard> chosen = [.. Current?.Cards.Where(c => c.IsChosen) ?? []];
            SetCards(Current, [.. chosen, .. selected.Where(i => !string.IsNullOrWhiteSpace(i.AiContextText) && chosen.All(c => c.Id != i.Id))
                .Select(i => new PadChatCard(i.Id, ChatMessageBox.TitleOf(i)))]);
        }
    }

    private void SetCards(PadChatConversation? chat, IReadOnlyList<PadChatCard> cards)
    {
        if (chat is null)
        {
            return;
        }

        chat.Cards = cards;
        RefreshCardsNote(chat);
    }

    // A long card takes the tokenizer up to seconds: the note stays until the new count is there, and only the newest one shows.
    private void RefreshCardsNote(PadChatConversation chat)
    {
        int count = ++_noteCount;
        IReadOnlyList<string> texts = TextsOf(chat);
        if (_tokens is not { } tokens || texts.Sum(t => (long)t.Length) <= CountedAtOnce)
        {
            chat.CardsNote = NoteOf(_tokens?.EstimateTokens(texts));
            return;
        }

        _ = Task.Run(async () =>
        {
            if (count != Volatile.Read(ref _noteCount))
            {
                return;
            }

            string? note = NoteOf(tokens.EstimateTokens(texts));
            await _bus.RunOnUiAsync(() =>
            {
                if (count == _noteCount)
                {
                    chat.CardsNote = note;
                }
            });
        });
    }

    private string? NoteOf(TokenBudgetEstimate? estimate) =>
        estimate is { } count && RoomOf(count) is var room && count.TokenCount > room
            ? $"They do not all fit: {count.TokenCount} tokens, and the chat has room for {room:0}. The model will see the first part."
            : null;

    // The user may have given the model another context.
    private double RoomOf(TokenBudgetEstimate count) =>
        (ChatModelChoices.Of(_settings.Current, ModelChoice.SelectedPath ?? ModelSlotBindings.TryGetPath(_settings.Current, ModelSlotBindings.Chat)).Load.Context ?? count.ContextLimit) * IPadChatPort.CardsShare;

    private void OnEstimatesChanged() => _ = _bus.RunOnUiAsync(() =>
    {
        if (Current is { } chat)
        {
            RefreshCardsNote(chat);
        }
    });

    // The cards as they are now: edited text counts, deleted cards do not. Secret cards have no text for AI.
    private IReadOnlyList<string> TextsOf(PadChatConversation chat) =>
        [.. chat.Cards.Select(c => _board.Items.FirstOrDefault(i => i.Id == c.Id)?.AiContextText).OfType<string>()];

    private void Report(Exception ex) => _notifications.ReportCrash("Chat", ex);
}
