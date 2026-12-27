using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Chat: a conversation with the user's model about cards of the pad.</summary>
public sealed class ChatElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Chat;
    public override string DisplayName => "Chat";
    public override IReadOnlyList<string> OtherNames => ["ai", "ask", "question", "assistant", "محادثة", "دردشة", "سؤال"];
    public override string Description => "Asks the AI model on this computer about the cards of this pad; @ chooses a card";
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconElementChat";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 36;
    public override Size DefaultSize => new(420, 520);

    // Each message has its own direction.
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Chat/ChatElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ChatElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ChatElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ChatElementViewModel(this, model, services);
}

/// <summary>A card the next question is about: chosen with @, or joined to the Chat card by a line.</summary>
public sealed record ChatCardChip(CanvasItemViewModel Card, bool IsChosen, bool HasText)
{
    public string Help => (IsChosen ? "Asked about this card" : "Asked about this card, because a line joins it to the chat") + (HasText ? string.Empty : ". There is nothing to read in it");
}

/// <summary>A clear of a Chat card: its text before and after, and what was being typed.</summary>
internal sealed record ChatClear(string Before, string After, string Draft);

/// <summary>
/// The Chat card. It keeps the conversation (<see cref="ChatElementCore"/>) in the card and saves it past the pad's undo: an
/// undo of a move never takes messages away. Its text is private: no AI feature, search of all pads, MCP tool or guest gets it.
/// </summary>
public sealed class ChatElementViewModel : CanvasItemViewModel
{
    private const int MostCardsAgain = 3;

    private readonly ChatCardAnswers? _answers;
    private readonly ISettingsService? _settings;
    private ChatElementCore? _chat;
    private BoardViewModel? _board;
    private readonly ChatModelChoiceViewModel _chatModel;
    private readonly ChatModelChoiceViewModel _agentModel;
    private readonly ChatModelSettingsViewModel? _modelSettings;
    private bool _isAnswering;
    private IReadOnlyList<ChatCardChip> _cards = [];
    private ChatAgentRun? _agent;
    private AgentNumbers? _numbers;
    private readonly List<ChatClear> _ownClears = [];

    public ChatElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _answers = GetAppService<ChatCardAnswers>();
        _settings = GetAppService<ISettingsService>();
        var models = GetAppService<ChatModelListing>();
        _chatModel = new ChatModelChoiceViewModel(models);
        _agentModel = new ChatModelChoiceViewModel(models, remark: FunctionModelTrials.Of, remarkSource: FunctionModelTrials.Conditions, feature: AiFeatureId.PadAgent, nameSettings: NameAgentDefault);
        (_agentModel.Options[0].Label, _agentModel.Options[0].Detail) = ("Same as chat", "The model of the pad agent in Settings → AI & Models, or the model of this chat when none is chosen there.");
        if (_settings is not null && GetAppService<IChatModelSettingsPort>() is { } port)
        {
            _modelSettings = new ChatModelSettingsViewModel(port, _settings, () => new ChatModelTarget(UseAgent ? AgentPath : Chat.Data.ModelPath, UseAgent), GetAppService<IModelLeaseManagerPort>(), onError: OnError);
        }

        _chatModel.PropertyChanged += OnModelChosen;
        _agentModel.PropertyChanged += OnModelChosen;
        PropertyChanged += OnSelfChanged;
        SendCommand = new RelayCommand(Send, onError: OnError);
        StopCommand = new RelayCommand(() => _answers?.Stop(Id), onError: OnError);
        RetryCommand = new RelayCommand(Retry, onError: OnError);
        NewChatCommand = new RelayCommand(StartAgain, onError: OnError);
        AddCardCommand = new AsyncRelayCommand<ChatTurnViewModel>(AddCardAsync, onError: OnError);
        GoToCardCommand = new RelayCommand<CanvasItemViewModel>(card => { if (card is not null) { _board?.CenterOnItem(card.Id); } }, onError: OnError);
        OpenElsewhereCommand = new AsyncRelayCommand<ChatElsewhereData>(found => found is null || Shell is null ? Task.CompletedTask : Shell.ShowAsync(found.PadId, found.ItemId), onError: OnError);
        ForgetCardCommand = new RelayCommand<ChatCardChip>(chip => { if (chip is not null) { ChangeMentions(c => c.ForgetMention(chip.Card.Id)); } }, onError: OnError);
        AcceptCommand = new RelayCommand(() => Agent?.Answer(true), onError: OnError);
        AcceptAllCommand = new RelayCommand(() => Agent?.Answer(true, all: true), onError: OnError);
        SkipCommand = new RelayCommand(() => Agent?.Answer(false), onError: OnError);
        ToggleAgentCommand = new RelayCommand(ToggleAgent, () => !IsAnswering, OnError);
        TogglePadCommand = new RelayCommand(() => ChangeMentions(c => c.SetUsePad(!UsePad)), onError: OnError);
        Message = new ChatMessageBox(SendCommand, () => _board?.Items.Where(IsOffered) ?? [], c => Chat.Data.Mentions.Contains(c.Id), c => ChangeMentions(m => m.Mention(c.Id)));
        Message.PropertyChanged += OnMessageChanged;
        CopyCommand = new RelayCommand<object>(copied => ChatTurnRow.Copy(copied, GetAppService<IClipboardPort>(), Notifications), onError: OnError);
        Turns.CollectionChanged += (_, _) => ChatTurnRow.MarkLast(Turns);
    }

    /// <summary>Copies a turn's answer, or the code given.</summary>
    public ICommand CopyCommand { get; }

    public ICommand SendCommand { get; }

    /// <summary>Ends the answer being written; what is there stays, marked as stopped.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Asks the last question again and drops its answer.</summary>
    public ICommand RetryCommand { get; }

    public ICommand NewChatCommand { get; }

    /// <summary>Puts a turn's answer on the pad as a card.</summary>
    public ICommand AddCardCommand { get; }

    public ICommand GoToCardCommand { get; }

    /// <summary>Opens the pad of a card the agent found there, and goes to the card.</summary>
    public ICommand OpenElsewhereCommand { get; }

    public ICommand ForgetCardCommand { get; }

    /// <summary>Searches the pad for the cards, or asks the model alone.</summary>
    public ICommand TogglePadCommand { get; }

    /// <summary>Lets messages change the pad, each change after a yes; or only talk about it.</summary>
    public ICommand ToggleAgentCommand { get; }

    /// <summary>Yes to the change the agent asks about.</summary>
    public ICommand AcceptCommand { get; }

    /// <summary>Yes to it and to the next ones of this request, but not to a delete.</summary>
    public ICommand AcceptAllCommand { get; }

    /// <summary>No to the change; the agent hears it.</summary>
    public ICommand SkipCommand { get; }

    public ObservableCollection<ChatTurnViewModel> Turns { get; } = [];

    public bool IsEmpty => Turns.Count == 0;

    public bool CanRetry => !IsAnswering && !IsEmpty;

    /// <summary>True when the oldest messages were left out to keep the card small.</summary>
    public bool IsCut => Chat.Data.Dropped;

    /// <summary>The model of what the next message is for: the agent has its own.</summary>
    public ChatModelChoiceViewModel ModelChoice => UseAgent ? _agentModel : _chatModel;

    /// <summary>The settings of the model that answers here (M11); null for a guest of a shared pad.</summary>
    public ChatModelSettingsViewModel? ModelSettings => CanUseAgent ? _modelSettings : null;

    /// <summary>The message box, with its list of cards.</summary>
    public ChatMessageBox Message { get; }

    /// <summary>The message being typed.</summary>
    public string Draft
    {
        get => Message.Text;
        set => Message.Text = value;
    }

    public bool IsAnswering
    {
        get => _isAnswering;
        private set
        {
            if (SetProperty(ref _isAnswering, value))
            {
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(ShowsAgentNote));
                OnPropertyChanged(nameof(ShowsStop));
                (ToggleAgentCommand as INotifyCanExecute)?.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>The agent at work for this card, else null.</summary>
    public ChatAgentRun? Agent
    {
        get => _agent;
        private set
        {
            if (_agent is not null)
            {
                _agent.PropertyChanged -= OnAgentChanged;
            }

            if (SetProperty(ref _agent, value) && value is not null)
            {
                value.PropertyChanged += OnAgentChanged;
            }

            OnAsked();
        }
    }

    /// <summary>The cards the next question is about; without any the pad is searched, when <see cref="UsePad"/> is on.</summary>
    public IReadOnlyList<ChatCardChip> Cards => _cards;

    public bool HasCards => _cards.Count > 0;

    public bool UsePad => Chat.Data.UsePad;

    /// <summary>What the agent does and how well, with the measured scores (docs/MASWADDA-AI-FEATURES.md, R5).</summary>
    public static string AgentNote =>
        "The agent can change the cards of this pad, write texts, translate, summarize and explain a card, search all your pads, open, create and rename pads, set timers, reminders and events, and more. "
        + "It shows you every change first, and Ctrl+Z on the pad takes back what you accepted there. Everything stays on this computer.\n\n"
        + "Look at each change before you accept it: models make mistakes, and small ones make more. In our test of 40 requests, Qwen3-8B did 32 to 34 right, Maswadda Functions 1.7B 29 and Qwen3-1.7B 25 to 27.";

    private IAgentShell? Shell => _board?.CreationServices as IAgentShell;

    /// <summary>A guest of a shared pad has no agent.</summary>
    public bool CanUseAgent => _board is { IsGuestPad: false };

    /// <summary>Whether a message may ask to change cards of the pad.</summary>
    public bool UseAgent => Chat.Data.UseAgent && CanUseAgent;

    /// <summary>The agent waits for a yes or a no.</summary>
    public bool IsAsked => Agent?.Question is not null;

    /// <summary>The round button stops the answer; while the agent waits it sends the yes or no.</summary>
    public bool ShowsStop => IsAnswering && !IsAsked;

    public string Placeholder =>
        IsAsked ? "yes or no (نعم / لا)"
        : UseAgent ? "Ask for a change. @ chooses a card"
        : HasCards ? "Ask about these cards"
        : UsePad ? "Ask about this pad. @ chooses a card"
        : "Ask the model. @ chooses a card";

    /// <summary>The first line and the examples of an empty chat.</summary>
    public ChatStart? Start => !IsEmpty ? null
        : ChatStart.For(
            UseAgent ? ChatSubject.ChangesToThePad : HasCards ? ChatSubject.SelectedCards : UsePad ? ChatSubject.WholePad : ChatSubject.TheModelAlone,
            _board?.Items.Where(IsOffered).Select(TitleOf) ?? [], Message);

    /// <summary>"This pad" is a choice only when no card is chosen and the agent, which works on the pad, is off.</summary>
    public bool ShowsPadChoice => !HasCards && !UseAgent;

    /// <summary>How well the agent works is said until the user has seen it work.</summary>
    public bool ShowsAgentNote => UseAgent && !IsAnswering && !Turns.Any(t => t.IsByAgent);

    /// <summary>The chosen cards that have no text, and what helps; null when all have.</summary>
    public string? CardsNote
    {
        get
        {
            if (UseAgent)
            {
                return null; // it can move, colour and rename them all the same
            }

            List<CanvasItemViewModel> empty = [.. _cards.Where(c => !c.HasText).Select(c => c.Card)];
            return empty.Count == 0 ? null
                : $"There is nothing to read in {string.Join(", ", empty.Select(c => $"“{TitleOf(c)}”"))}."
                    + (empty.Any(c => c.ItemType == CanvasItemType.Pdf) ? " Use “Read Text” on the PDF first." : string.Empty);
        }
    }

    /// <summary>Null: an answer of a model is no source for another.</summary>
    public override string? AiContextText => null;

    protected override IElementCore? Core => Chat;

    private ChatElementCore Chat => _chat ??= ChatElementCore.Load(TextContent);

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (_board is not null || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        _board = board;
        board.Items.CollectionChanged += OnBoardItemsChanged;
        board.Connections.CollectionChanged += OnBoardLinesChanged;
        RefreshCards();
        _ = ListModelsAsync(withFits: false);
        if (_answers is null)
        {
            return;
        }

        Message.Text = _answers.DraftOf(Id);
        if (_answers.Attach(this) is { } answer && Turns.LastOrDefault(t => t.Id == answer.TurnId) is { } turn)
        {
            if (answer.Finished is { } finished)
            {
                _answers.Forget(Id);
                Finish(finished);
            }
            else
            {
                turn.Follow(answer);
                IsAnswering = true;
            }
        }
    }

    protected override void LoadElementData()
    {
        if (_chat is null)
        {
            foreach (ChatTurnData turn in Chat.Data.Turns)
            {
                Turns.Add(new ChatTurnViewModel(turn));
            }

            _chatModel.Keep(Chat.Data.ModelPath);
            _agentModel.Keep(Chat.Data.AgentModelPath);
        }
        else if (Clears.Find(c => (c.Before == TextContent && c.After == _chat.Save()) || (c.After == TextContent && c.Before == _chat.Save())) is { } clear)
        {
            // The undo or redo of a Clear, with nothing said since.
            StopWork();
            _chat = null;
            Turns.Clear();
            foreach (ChatTurnData turn in Chat.Data.Turns)
            {
                Turns.Add(new ChatTurnViewModel(turn));
            }

            Draft = TextContent == clear.Before && Draft.Length == 0 ? clear.Draft : Draft;
            ShowTurns();
            RefreshCards();
        }
        else if (TextContent != _chat.Save())
        {
            // An undo or redo of something else brought an older conversation back.
            Save();
        }
    }

    private List<ChatClear> Clears => _answers?.ClearsOf(Id) ?? _ownClears;

    protected override string ContentName => Turns.Count == 0 ? "the cards you chose and what you typed" : Counted(Turns.Count, "question with its answer", "questions with their answers");

    protected override string? ClearNote => "The model and the switches stay.";

    protected override bool HasOwnContent => Turns.Count > 0 || Chat.Data.Mentions.Count > 0 || !string.IsNullOrWhiteSpace(Draft);

    protected override void StopWork()
    {
        base.StopWork();
        _answers?.Forget(Id);
        IsAnswering = false;
        Agent = null;
        Message.Dismiss();
    }

    /// <summary>The conversation keeps out of the pad's undo, so a clear remembers what it took away.</summary>
    protected override void ResetContent(DateTimeOffset now)
    {
        string before = Model.TextContent ?? string.Empty;
        Chat.Clear();
        Model.UpdateText(Chat.Save(), now);
        Clears.Add(new ChatClear(before, Model.TextContent!, Draft));
        Draft = string.Empty;
        ShowTurns();
        RefreshCards();
    }

    protected override void OnDisposing()
    {
        if (_board is not null)
        {
            _board.Items.CollectionChanged -= OnBoardItemsChanged;
            _board.Connections.CollectionChanged -= OnBoardLinesChanged;
        }

        _answers?.Detach(this);
        base.OnDisposing();
    }

    private void OnSelfChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsSelected) && IsSelected)
        {
            RefreshCards();
            _ = ListModelsAsync(withFits: true);
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("chat.new", "New Chat", NewChatCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu, toolTip: "Forget this card's conversation and start again");
        actions.Remove("ai.autoClassify");
        actions.Remove("ai.branch");
        actions.Remove("ai.batchEnrich");
    }

    // ---------------------------------------------------------------- asking

    private void Send()
    {
        if (Agent is { Question: not null } agent && ChatAgentRun.Typed(Draft) is { } answer)
        {
            Draft = string.Empty;
            agent.Answer(answer);
            return;
        }

        if (IsAnswering || string.IsNullOrWhiteSpace(Draft))
        {
            return;
        }

        RefreshCards();
        if (!UseAgent && HasCards && !_cards.Any(c => c.HasText))
        {
            return; // CardsNote says why
        }

        string question = Draft.Trim();
        Draft = string.Empty;
        Ask(question);
    }

    private void Retry()
    {
        if (CanRetry)
        {
            string question = Turns[^1].Question;
            RefreshCards();
            Chat.RemoveLastTurn();
            Turns.RemoveAt(Turns.Count - 1);
            Ask(question);
        }
    }

    private void Ask(string question)
    {
        if (_answers is null || _board is null)
        {
            return;
        }

        if (UseAgent)
        {
            AskAgent(question);
            return;
        }

        bool searches = UsePad && !HasCards;
        IReadOnlyList<ConversationTurnInput> history = Chat.History();
        ChatCardText[] again = searches && Turns.LastOrDefault(t => t.IsFinished) is { } last
            ? [.. last.CitedCards.Distinct().Select(CardOnPad).OfType<CanvasItemViewModel>().Select(TextOf).OfType<ChatCardText>().Take(MostCardsAgain)]
            : [];
        var request = new ChatCardRequest(
            BoardId,
            [.. _cards.Select(c => TextOf(c.Card)).OfType<ChatCardText>()],
            again,
            searches ? _board.Items.Where(IsSearchable).Select(i => i.Id).ToHashSet() : null,
            history,
            question,
            _settings?.Current.EnableThinkingReasoningCards ?? false,
            Chat.Data.ModelPath);

        Follow(question, asked => _answers.Start(Id, asked, request));
    }

    private void OnAgentChanged(object? sender, PropertyChangedEventArgs e) => OnAsked();

    private void OnAsked()
    {
        OnPropertyChanged(nameof(IsAsked));
        OnPropertyChanged(nameof(ShowsStop));
        OnPropertyChanged(nameof(Placeholder));
    }

    private void AskAgent(string question)
    {
        IEnumerable<Guid> changed = Turns.LastOrDefault(t => t.IsFinished) is { IsByAgent: true } last ? last.CitedCards : [];
        var request = new PadAgentRequest(
            BoardId,
            [.. _cards.Select(c => c.Card.Id)],
            [.. changed.Take(MostCardsAgain)],
            Chat.History(),
            question,
            _settings?.Current.EnableThinkingReasoningCards ?? false,
            AgentPath,
            Chat.Data.ModelPath);
        ChatAgentRun agent = _answers!.NewAgent(_board!, Id, _numbers ??= new AgentNumbers());
        Agent = agent;
        Follow(question, asked => _answers.Start(Id, asked, request, agent));
    }

    private void Follow(string question, Func<ChatTurnData, ChatAnswer> start)
    {
        ChatTurnData asked = Chat.Ask(question);
        var turn = new ChatTurnViewModel(asked);
        Turns.Add(turn);
        ShowTurns();
        Save();
        IsAnswering = true;
        turn.Follow(start(asked));
        _answers!.ShowInOthers(this);
    }

    /// <summary>The conversation went on in another window.</summary>
    internal void TakeSaved(string text, ChatAnswer? answer)
    {
        if (Chat.Save() != text)
        {
            Model.UpdateText(text, (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow);
            _chat = null;
            TextContent = text;
            Turns.Clear();
            foreach (ChatTurnData turn in Chat.Data.Turns)
            {
                Turns.Add(new ChatTurnViewModel(turn));
            }

            ShowTurns();
            RefreshCards();
        }

        Resume(answer);
    }

    /// <summary>Shows <paramref name="answer"/> while it is written; null when none is.</summary>
    internal void Resume(ChatAnswer? answer)
    {
        bool isWriting = answer is { Finished: null };
        Agent = isWriting ? answer!.Agent : null;
        IsAnswering = isWriting;
        if (isWriting)
        {
            Turns.LastOrDefault(t => t.Id == answer!.TurnId)?.Follow(answer!);
        }
    }

    /// <summary>The answer ended.</summary>
    internal void Finish(ChatTurnData finished)
    {
        Guid? leaveTo = finished.Stopped ? null : Agent?.LeaveTo;
        IsAnswering = false;
        Agent = null;
        if (!Chat.Finish(finished))
        {
            return;
        }

        if (Turns.FirstOrDefault(t => t.Id == finished.Id) is { } turn)
        {
            turn.Show(finished);
            turn.FindSources(CardOnPad);
        }

        ShowTurns();
        Save();
        if (leaveTo is { } pad)
        {
            _ = Shell?.ShowAsync(pad); // last: it closes this card
        }
    }

    private void StartAgain()
    {
        _answers?.Forget(Id);
        IsAnswering = false;
        Agent = null;
        Chat.StartAgain();
        ShowTurns();
        Save();
    }

    private async Task AddCardAsync(ChatTurnViewModel? turn)
    {
        if (_board is not null && turn?.Finished is { } answer)
        {
            await AnswerCards.AddAsync(_board, Notifications, answer.Title, answer.Text);
        }
    }

    // Drops the turns the core dropped.
    private void ShowTurns()
    {
        HashSet<Guid> kept = [.. Chat.Data.Turns.Select(t => t.Id)];
        foreach (ChatTurnViewModel gone in Turns.Where(t => !kept.Contains(t.Id)).ToList())
        {
            Turns.Remove(gone);
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsCut));
        OnPropertyChanged(nameof(Start));
        OnPropertyChanged(nameof(ShowsAgentNote));
    }

    private void Save()
    {
        string text = Chat.Save();
        Model.UpdateText(text, (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow);
        TextContent = text;
        _answers?.Save(this, text);
    }

    // ---------------------------------------------------------------- cards

    private static string TitleOf(CanvasItemViewModel card) => ChatMessageBox.TitleOf(card);

    private bool IsOffered(CanvasItemViewModel card) => card != this && ChatMessageBox.CanName(card);

    // The index has each card's plain text: a card that gives AI less than that must not be found through it.
    private bool IsSearchable(CanvasItemViewModel card) =>
        IsOffered(card) && GivesAllToAi(card);

    /// <summary>False when AI features may read less of a card than its text.</summary>
    internal static bool GivesAllToAi(CanvasItemViewModel card) =>
        card.AiContextText is { } text && text.Contains(card.ToPlainText().Trim(), StringComparison.Ordinal);

    /// <summary>What the model may read of a card now; null when there is nothing but its title.</summary>
    private static ChatCardText? TextOf(CanvasItemViewModel card)
    {
        string pages = PdfCardText.SearchText(card.Model);
        return card.AiContextText is not { } text || (pages.Length == 0 && string.IsNullOrWhiteSpace(card.ToPlainText()))
            ? null
            : new ChatCardText(card.Id, TitleOf(card), pages.Length == 0 ? text : $"{text}\n{pages}");
    }

    private CanvasItemViewModel? CardOnPad(Guid id) => _board?.Items.FirstOrDefault(i => i.Id == id && IsOffered(i));

    private void ChangeMentions(Action<ChatElementCore> change)
    {
        change(Chat);
        Save();
        RefreshCards();
    }

    /// <summary>The chosen and joined cards as they are now, and the sources of every answer.</summary>
    private void RefreshCards()
    {
        if (_board is null)
        {
            return;
        }

        List<CanvasItemViewModel> chosen = [.. Chat.Data.Mentions.Select(CardOnPad).OfType<CanvasItemViewModel>()];
        IEnumerable<CanvasItemViewModel> joined = _board.Connections
            .Where(c => c.Source == this || c.Target == this)
            .Select(c => c.Source == this ? c.Target : c.Source)
            .Where(c => IsOffered(c) && !chosen.Contains(c))
            .Distinct();
        _cards = [.. chosen.Select(c => new ChatCardChip(c, true, TextOf(c) is not null)), .. joined.Select(c => new ChatCardChip(c, false, TextOf(c) is not null))];
        foreach (ChatTurnViewModel turn in Turns)
        {
            turn.FindSources(CardOnPad);
        }

        OnPropertyChanged(nameof(Cards));
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(CardsNote));
        OnPropertyChanged(nameof(UsePad));
        OnPropertyChanged(nameof(CanUseAgent));
        OnPropertyChanged(nameof(UseAgent));
        OnPropertyChanged(nameof(ModelChoice));
        OnPropertyChanged(nameof(ModelSettings));
        OnPropertyChanged(nameof(Start));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(ShowsPadChoice));
        OnPropertyChanged(nameof(ShowsAgentNote));
    }

    private void OnBoardItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        bool Named(System.Collections.IList? cards) => cards?.OfType<CanvasItemViewModel>().Any(c =>
            Chat.Data.Mentions.Contains(c.Id) || Chat.Data.Turns.Any(t => t.Sources.Any(s => s.ItemId == c.Id))) == true;
        if (e.Action == NotifyCollectionChangedAction.Reset || Named(e.NewItems) || Named(e.OldItems))
        {
            RefreshCards();
        }
    }

    private void OnBoardLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        bool Mine(System.Collections.IList? lines) => lines?.OfType<ConnectionViewModel>().Any(c => c.Source == this || c.Target == this) == true;
        if (e.Action == NotifyCollectionChangedAction.Reset || Mine(e.NewItems) || Mine(e.OldItems))
        {
            RefreshCards();
        }
    }

    // ---------------------------------------------------------------- the model

    private void OnModelChosen(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatModelChoiceViewModel.SelectedPath) || sender is not ChatModelChoiceViewModel choice
            || choice.SelectedPath == (choice == _agentModel ? Chat.Data.AgentModelPath : Chat.Data.ModelPath))
        {
            return;
        }

        if (choice == _agentModel)
        {
            Chat.SetAgentModel(choice.SelectedPath);
        }
        else
        {
            Chat.SetModel(choice.SelectedPath);
        }

        Save();
        if (choice.SelectedPath is not null || choice == _chatModel)
        {
            _ = choice.UnloadOthersAsync(GetAppService<IModelLeaseManagerPort>(), OnError);
        }
    }

    // The switch may choose another model, so it frees the one before, as a choice in the list does.
    private void ToggleAgent()
    {
        ChangeMentions(c => c.SetUseAgent(!UseAgent));
        _ = ListModelsAsync(withFits: false);
        if (HasAgentDefault || AgentPath != Chat.Data.ModelPath)
        {
            _ = ModelChoice.UnloadOthersAsync(GetAppService<IModelLeaseManagerPort>(), OnError);
        }
    }

    /// <summary>The model a request to the agent names; null for the one from Settings.</summary>
    private string? AgentPath => Chat.Data.AgentModelPath ?? (HasAgentDefault ? null : Chat.Data.ModelPath);

    // Settings gives the pad agent a model of its own.
    private bool HasAgentDefault => _settings is not null && ModelSlotBindings.TryGetPath(_settings.Current, ModelSlotBindings.PadAgent) is not null;

    private string NameAgentDefault(string? settingsModel)
    {
        string? name = HasAgentDefault || Chat.Data.ModelPath is null ? settingsModel : _chatModel.Selected.Name ?? ModelNames.Of(Chat.Data.ModelPath);
        return name is null ? "Same as chat (none can run)" : HasAgentDefault ? $"From Settings: {name}" : $"Same as chat: {name}";
    }

    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatMessageBox.Text))
        {
            _answers?.KeepDraft(Id, Draft);
            OnPropertyChanged(nameof(Draft));
        }
    }

    // The names when the pad opens; how they fit this machine when the card is used.
    private async Task ListModelsAsync(bool withFits)
    {
        try
        {
            await ModelChoice.ListAsync(withFits);
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void OnError(Exception ex) => Notifications.ReportCrash("Chat", ex);
}
