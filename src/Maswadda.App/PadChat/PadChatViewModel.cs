using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.PadChat;

/// <summary>
/// The chat beside the pad: one conversation per pad about the cards selected on it. It writes nothing on the pad; an answer
/// becomes a card when the user adds or drags it.
/// </summary>
public sealed class PadChatViewModel : DrawerViewModelBase, IDisposable
{
    private readonly IPadChatPort _port;
    private readonly BoardViewModel _board;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly ITokenCounterPort? _tokens;
    private readonly Dictionary<Guid, PadChatConversation> _pads = [];
    private PadChatConversation? _current;

    public PadChatViewModel(
        IPadChatPort port, BoardViewModel board, ISettingsService settings, IUiDeliveryBus bus, INotificationCenter notifications, ITokenCounterPort? tokens = null)
        : base(ex => notifications.ReportCrash("Chat", ex))
    {
        _port = port;
        _board = board;
        _settings = settings;
        _bus = bus;
        _notifications = notifications;
        _tokens = tokens;
        SendCommand = new AsyncRelayCommand(SendAsync, onError: Report, allowReentrancy: true); // another pad's chat may be answering
        StopCommand = new RelayCommand(() => Stop(Current), onError: Report);
        RetryCommand = new AsyncRelayCommand(RetryAsync, onError: Report, allowReentrancy: true);
        NewChatCommand = new RelayCommand(StartAgain, onError: Report);
        ForgetCardsCommand = new RelayCommand(() => SetCards(Current, []), onError: Report);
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

    protected override void OnOpened() => FollowSelection();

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
        turn.Answer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnswerPreview.HasText) && chat.Running == running && turn.Answer.HasText)
            {
                turn.Status = null;
            }
        };
        var request = new PadChatRequest(TextsOf(chat), chat.History(), question, _settings.Current.EnableThinkingReasoningCards);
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
            turn.Text = turn.Answer.HasText ? turn.Answer.Text : null;
            turn.Status = "Stopped.";
        }
        else if (result.Value is { } reply)
        {
            turn.Answer.Report(reply.Answer);
            (turn.Text, turn.Reasoning, turn.Status) = (reply.Answer, reply.Reasoning, reply.Notice);
        }
        else
        {
            turn.Answer.Report(string.Empty);
            turn.Status = result.Message;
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
            _pads[pad.Id] = chat = new PadChatConversation();
        }

        Current = chat;
    }

    // Clearing the selection keeps the cards: a click on the empty pad must not change what the chat is about.
    private void FollowSelection()
    {
        if (IsOpen && _board.GetSelectedItems() is { Count: > 0 } selected && selected[0].BoardId == _board.ActiveBoard?.Id)
        {
            SetCards(Current, [.. selected.Where(i => !string.IsNullOrWhiteSpace(i.AiContextText))
                .Select(i => new PadChatCard(i.Id, string.IsNullOrWhiteSpace(i.Title) ? "Untitled" : i.Title))]);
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

    private void RefreshCardsNote(PadChatConversation chat) =>
        chat.CardsNote = _tokens?.EstimateTokens(TextsOf(chat)) is { } count && count.TokenCount > count.ContextLimit * IPadChatPort.CardsShare
            ? $"They do not all fit: {count.TokenCount} tokens, and the chat has room for {count.ContextLimit * IPadChatPort.CardsShare:0}. The model will see the first part."
            : null;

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
