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
using Maswadda.Application.Arena;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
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

/// <summary>A line of the @ list.</summary>
public sealed record ChatCardChoice(CanvasItemViewModel Card, string Title, bool IsCurrent);

/// <summary>
/// The Chat card. It keeps the conversation (<see cref="ChatElementCore"/>) in the card and saves it past the pad's undo: an
/// undo of a move never takes messages away. Its text is private: no AI feature, search of all pads, MCP tool or guest gets it.
/// </summary>
public sealed class ChatElementViewModel : CanvasItemViewModel
{
    /// <summary>The lines the @ list shows at once; the arrow keys move it on.</summary>
    public const int ShownChoices = 6;

    private const int MostCardsAgain = 3;
    private const int LongestFilter = 40;

    private readonly ChatCardAnswers? _answers;
    private readonly ISettingsService? _settings;
    private ChatElementCore? _chat;
    private BoardViewModel? _board;
    private string _draft = string.Empty;
    private bool _isAnswering;
    private bool _modelsListed;
    private IReadOnlyList<ChatCardChip> _cards = [];
    private List<CanvasItemViewModel> _found = [];
    private IReadOnlyList<ChatCardChoice> _choices = [];
    private int _current;
    private int _at = -1;
    private int _caret;
    private int _dismissed = -1;
    private int? _caretAfterPick;
    private ChatAgentRun? _agent;
    private AgentNumbers? _numbers;

    public ChatElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _answers = GetAppService<ChatCardAnswers>();
        _settings = GetAppService<ISettingsService>();
        ModelChoice = new ChatModelChoiceViewModel(GetAppService<IModelRunner>());
        ModelChoice.PropertyChanged += OnModelChosen;
        PropertyChanged += OnSelfChanged;
        SendCommand = new RelayCommand(Send, onError: OnError);
        StopCommand = new RelayCommand(() => _answers?.Stop(Id), onError: OnError);
        RetryCommand = new RelayCommand(Retry, onError: OnError);
        NewChatCommand = new RelayCommand(StartAgain, onError: OnError);
        AddCardCommand = new AsyncRelayCommand<ChatTurnViewModel>(AddCardAsync, onError: OnError);
        GoToCardCommand = new RelayCommand<CanvasItemViewModel>(card => { if (card is not null) { _board?.CenterOnItem(card.Id); } }, onError: OnError);
        ForgetCardCommand = new RelayCommand<ChatCardChip>(chip => { if (chip is not null) { ChangeMentions(c => c.ForgetMention(chip.Card.Id)); } }, onError: OnError);
        AcceptCommand = new RelayCommand(() => Agent?.Answer(true), onError: OnError);
        AcceptAllCommand = new RelayCommand(() => Agent?.Answer(true, all: true), onError: OnError);
        SkipCommand = new RelayCommand(() => Agent?.Answer(false), onError: OnError);
        ToggleAgentCommand = new RelayCommand(() => ChangeMentions(c => c.SetUseAgent(!UseAgent)), () => !IsAnswering, OnError);
        TogglePadCommand = new RelayCommand(() => ChangeMentions(c => c.SetUsePad(!UsePad)), onError: OnError);
        PickCommand = new RelayCommand<ChatCardChoice>(choice => { if (choice is not null) { Pick(choice.Card); } }, onError: OnError);
    }

    public ICommand SendCommand { get; }

    /// <summary>Ends the answer being written; what is there stays, marked as stopped.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Asks the last question again and drops its answer.</summary>
    public ICommand RetryCommand { get; }

    public ICommand NewChatCommand { get; }

    /// <summary>Puts a turn's answer on the pad as a card.</summary>
    public ICommand AddCardCommand { get; }

    public ICommand GoToCardCommand { get; }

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

    public ICommand PickCommand { get; }

    public ObservableCollection<ChatTurnViewModel> Turns { get; } = [];

    public bool IsEmpty => Turns.Count == 0;

    public bool CanRetry => !IsAnswering && !IsEmpty;

    /// <summary>True when the oldest messages were left out to keep the card small.</summary>
    public bool IsCut => Chat.Data.Dropped;

    public ChatModelChoiceViewModel ModelChoice { get; }

    /// <summary>The message being typed.</summary>
    public string Draft
    {
        get => _draft;
        set
        {
            if (SetProperty(ref _draft, value ?? string.Empty))
            {
                _answers?.KeepDraft(Id, _draft);
            }
        }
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

            OnPropertyChanged(nameof(IsAsked));
        }
    }

    /// <summary>The cards the next question is about; without any the pad is searched, when <see cref="UsePad"/> is on.</summary>
    public IReadOnlyList<ChatCardChip> Cards => _cards;

    public bool HasCards => _cards.Count > 0;

    public bool UsePad => Chat.Data.UsePad;

    /// <summary>What the agent does and how well, with the measured scores (docs/MASWADDA-AI-FEATURES.md, R5).</summary>
    public static string AgentNote =>
        "The agent can change the cards of this pad. It shows you every change first, and Ctrl+Z on the pad takes back what you accepted. Everything stays on this computer.\n\n"
        + "Look at each change before you accept it: models make mistakes, and small ones make more. In our test of 40 requests, Qwen3-8B did 32 to 33 right and Qwen3-1.7B 25 to 27.";

    /// <summary>A guest of a shared pad has no agent.</summary>
    public bool CanUseAgent => _board is { IsGuestPad: false };

    /// <summary>Whether a message may ask to change cards of the pad.</summary>
    public bool UseAgent => Chat.Data.UseAgent && CanUseAgent;

    /// <summary>The agent waits for a yes or a no.</summary>
    public bool IsAsked => Agent?.Question is not null;

    public bool ShowsIntroduction => IsEmpty && !UseAgent;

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

    public IReadOnlyList<ChatCardChoice> Choices => _choices;

    /// <summary>True while the @ list is open.</summary>
    public bool IsChoosing => _choices.Count > 0;

    public string? MoreChoices => _found.Count > _choices.Count ? $"{_found.Count} cards. Type to find one, or use the arrow keys." : null;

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
        if (_answers is null)
        {
            return;
        }

        _draft = _answers.DraftOf(Id);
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

            ModelChoice.Keep(Chat.Data.ModelPath);
        }
        else if (TextContent != _chat.Save())
        {
            // An undo or redo of something else brought an older conversation back.
            Save();
        }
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
            _ = ListModelsAsync();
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
        CloseChoices();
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

    private void OnAgentChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(IsAsked));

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
    }

    /// <summary>The answer ended.</summary>
    internal void Finish(ChatTurnData finished)
    {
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
        OnPropertyChanged(nameof(ShowsIntroduction));
        OnPropertyChanged(nameof(ShowsAgentNote));
    }

    private void Save()
    {
        string text = Chat.Save();
        Model.UpdateText(text, (GetAppService<IDateTimeProvider>() ?? ElementAppServicesRegistration.SystemClock).UtcNow);
        TextContent = text;
        _answers?.Save(Id, text);
    }

    // ---------------------------------------------------------------- cards

    private static string TitleOf(CanvasItemViewModel card) => string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Title;

    // Secrets are not even named; a chat is no source.
    private bool IsOffered(CanvasItemViewModel card) => card != this && card.ItemType is not (CanvasItemType.Secret or CanvasItemType.Chat);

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
        OnPropertyChanged(nameof(ShowsIntroduction));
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

    // ---------------------------------------------------------------- the @ list

    /// <summary>Opens, filters or closes the @ list for the text before the caret.</summary>
    public void CaretMoved(int caret)
    {
        _caret = Math.Clamp(caret, 0, Draft.Length);
        int at = _caret == 0 ? -1 : Draft.LastIndexOf('@', _caret - 1);
        string typed = at < 0 ? string.Empty : Draft[(at + 1).._caret];
        bool opens = at >= 0 && (at == 0 || char.IsWhiteSpace(Draft[at - 1])) && typed.Length <= LongestFilter && !typed.Contains('\n', StringComparison.Ordinal);
        if (!opens || at == _dismissed || _board is null)
        {
            _dismissed = opens ? _dismissed : -1;
            CloseChoices();
            return;
        }

        _at = at;
        _current = 0;
        _found =
        [
            .. _board.Items.Where(i => IsOffered(i) && !Chat.Data.Mentions.Contains(i.Id) && TitleOf(i).Contains(typed, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(i => TitleOf(i).StartsWith(typed, StringComparison.CurrentCultureIgnoreCase))
                .ThenBy(TitleOf, StringComparer.CurrentCultureIgnoreCase)
        ];
        ShowChoices();
    }

    public void MoveChoice(int by)
    {
        if (IsChoosing)
        {
            _current = Math.Clamp(_current + by, 0, _found.Count - 1);
            ShowChoices();
        }
    }

    /// <summary>Takes the marked card of the @ list.</summary>
    public void PickCurrent() => Pick(_found[_current]);

    /// <summary>Where the caret goes after the text was changed by a choice, once.</summary>
    internal int? TakeCaret()
    {
        int? caret = _caretAfterPick;
        _caretAfterPick = null;
        return caret;
    }

    /// <summary>Escape: the list stays closed for this @.</summary>
    public void DismissChoices()
    {
        _dismissed = _at;
        CloseChoices();
    }

    private void Pick(CanvasItemViewModel card)
    {
        string name = $"“{TitleOf(card)}” ";
        _caretAfterPick = _at + name.Length;
        string draft = string.Concat(Draft.AsSpan(0, _at), name, Draft.AsSpan(_caret));
        CloseChoices();
        Draft = draft;
        ChangeMentions(c => c.Mention(card.Id));
    }

    private void CloseChoices()
    {
        if (IsChoosing || _found.Count > 0)
        {
            _found = [];
            ShowChoices();
        }
    }

    private void ShowChoices()
    {
        int first = Math.Max(0, _current - ShownChoices + 1);
        _choices = [.. _found.Skip(first).Take(ShownChoices).Select((c, i) => new ChatCardChoice(c, TitleOf(c), first + i == _current))];
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(IsChoosing));
        OnPropertyChanged(nameof(MoreChoices));
    }

    // ---------------------------------------------------------------- the model

    private void OnModelChosen(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath) && ModelChoice.SelectedPath != Chat.Data.ModelPath)
        {
            Chat.SetModel(ModelChoice.SelectedPath);
            Save();
            _ = UnloadOthersAsync(ModelChoice.SelectedPath);
        }
    }

    private async Task UnloadOthersAsync(string? chosen)
    {
        try
        {
            if (GetAppService<IModelLeaseManagerPort>() is { } models)
            {
                await Task.Run(() => models.UnloadOtherTextModelsAsync(chosen));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    // The installed models are looked up when the card is used, not for every chat of a pad that opens.
    private async Task ListModelsAsync()
    {
        if (_modelsListed)
        {
            return;
        }

        _modelsListed = true;
        try
        {
            IAiFeatureReadinessPort? readiness = GetAppService<IAiFeatureReadinessPort>();
            string? name = await Task.Run(() => readiness?.Check(AiFeatureId.ChatCard) is { CanRun: true } ready ? ready.ModelName : null);
            await ModelChoice.RefreshAsync(name);
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void OnError(Exception ex) => Notifications.ReportCrash("Chat", ex);
}
