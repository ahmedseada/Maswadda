using System.Collections.ObjectModel;
using Maswadda.App.AskPads;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.PadChat;

/// <summary>One question of the chat and its answer.</summary>
public sealed class PadChatTurn : ChatTurnRow
{
    private string? _status = "Thinking…";
    private string? _text;
    private bool _isWriting = true;

    public PadChatTurn(string question, AnswerPreview answer)
        : base(question)
    {
        Answer = answer;
        answer.PropertyChanged += (_, _) => ShowAnswer();
    }

    /// <summary>The answer while it is written.</summary>
    public AnswerPreview Answer { get; }

    public override string ShownText => Text ?? Answer.Text;

    public override ReasoningFold Reasoning => Answer.Reasoning;

    public override string? Status => _isWriting && !Answer.IsWaiting ? null : _status;

    public override bool IsWriting => _isWriting;

    public override DraggedAnswer? Finished => Text is null ? null : new DraggedAnswer(Question, Text);

    /// <summary>The answer that counts: whole, or as far as it was when it was stopped. Null while it is written and when it failed.</summary>
    public string? Text => _text;

    public bool HasText => Text is not null;

    /// <summary>The answer ended; <paramref name="status"/> says what the model could not read, or why there is no answer.</summary>
    public void End(string? text, string? status)
    {
        (_text, _status, _isWriting) = (text, status, false);
        Reasoning.End();
        OnPropertyChanged(string.Empty);
    }

    private void ShowAnswer()
    {
        OnPropertyChanged(nameof(ShownText));
        OnPropertyChanged(nameof(HasShownText));
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged(nameof(Status));
    }
}

/// <summary>A card the chat sees: chosen with @, or selected on the pad.</summary>
public sealed record PadChatCard(Guid Id, string Title, bool IsChosen = false);

/// <summary>The chat of one pad. It lives as long as the app.</summary>
public sealed class PadChatConversation : ObservableObject
{
    private readonly Func<PadChatConversation, ChatMessageBox> _newMessage;
    private readonly Func<IEnumerable<string>> _titles;
    private IReadOnlyList<PadChatCard> _cards = [];
    private string? _cardsNote;
    private CancellationTokenSource? _running;
    private ChatMessageBox? _message;

    /// <param name="newMessage">Makes the message box when it is first asked for.</param>
    /// <param name="titles">The titles of the pad's cards.</param>
    public PadChatConversation(Func<PadChatConversation, ChatMessageBox> newMessage, Func<IEnumerable<string>> titles)
    {
        _newMessage = newMessage;
        _titles = titles;
        Turns.CollectionChanged += (_, _) =>
        {
            ChatTurnRow.MarkLast(Turns);
            OnPropertyChanged(nameof(Start));
        };
    }

    public ObservableCollection<PadChatTurn> Turns { get; } = [];

    /// <summary>The cards chosen with @ and the ones selected last; these stay when the selection is cleared.</summary>
    public IReadOnlyList<PadChatCard> Cards
    {
        get => _cards;
        internal set
        {
            if (SetProperty(ref _cards, value))
            {
                OnPropertyChanged(nameof(HasCards));
                OnPropertyChanged(nameof(HasManyCards));
                OnPropertyChanged(nameof(Placeholder));
            }
        }
    }

    public bool HasCards => Cards.Count > 0;

    /// <summary>Enough cards to forget them all at once.</summary>
    public bool HasManyCards => Cards.Count > 2;

    public string Placeholder => HasCards ? "Ask about these cards" : "Ask about this pad. @ chooses a card";

    /// <summary>The first line and the examples of an empty chat.</summary>
    public ChatStart? Start => Turns.Count > 0 ? null : ChatStart.For(ChatSubject.SelectedCards, _titles(), Message);

    /// <summary>The pad's titles may have come since; they decide the language.</summary>
    internal void RefreshStart() => OnPropertyChanged(nameof(Start));

    /// <summary>That the cards are too long for the model, or null.</summary>
    public string? CardsNote
    {
        get => _cardsNote;
        internal set => SetProperty(ref _cardsNote, value);
    }

    /// <summary>The message box, with its list of cards.</summary>
    public ChatMessageBox Message => _message ??= _newMessage(this);

    /// <summary>The message being typed.</summary>
    public string Draft
    {
        get => Message.Text;
        set => Message.Text = value;
    }

    public bool IsAnswering => Running is not null;

    internal CancellationTokenSource? Running
    {
        get => _running;
        set
        {
            _running = value;
            OnPropertyChanged(nameof(IsAnswering));
        }
    }

    /// <summary>The turns with an answer, as the model gets them.</summary>
    internal IReadOnlyList<ConversationTurnInput> History() =>
        [.. Turns.Where(t => t.HasText).SelectMany(t => new[] { new ConversationTurnInput("user", t.Question), new ConversationTurnInput("assistant", t.Text!) })];
}
