using System.Collections.ObjectModel;
using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.PadChat;

/// <summary>One question of the chat and its answer.</summary>
public sealed class PadChatTurn(string question, AnswerPreview answer) : ObservableObject
{
    private string? _status = "Thinking…";
    private string? _reasoning;
    private string? _text;

    public string Question { get; } = question;

    public FlowDirection QuestionDirection { get; } = ScriptDriftGuard.IsPrimarilyArabic(question) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>The answer as it is shown while it is written, and after.</summary>
    public AnswerPreview Answer { get; } = answer;

    /// <summary>What is going on, what the model could not read, or why there is no answer.</summary>
    public string? Status
    {
        get => _status;
        internal set => SetProperty(ref _status, value);
    }

    /// <summary>What the model thought before it answered (shown folded).</summary>
    public string? Reasoning
    {
        get => _reasoning;
        internal set => SetProperty(ref _reasoning, value);
    }

    /// <summary>The answer that counts: whole, or as far as it was when it was stopped. Null while it is written and when it failed.</summary>
    public string? Text
    {
        get => _text;
        internal set
        {
            if (SetProperty(ref _text, value))
            {
                OnPropertyChanged(nameof(HasText));
            }
        }
    }

    public bool HasText => Text is not null;
}

/// <summary>A card the chat sees.</summary>
public sealed record PadChatCard(Guid Id, string Title);

/// <summary>The chat of one pad. It lives as long as the app.</summary>
public sealed class PadChatConversation : ObservableObject
{
    private IReadOnlyList<PadChatCard> _cards = [];
    private string _draft = string.Empty;
    private string? _cardsNote;
    private CancellationTokenSource? _running;

    public ObservableCollection<PadChatTurn> Turns { get; } = [];

    /// <summary>The cards selected last; they stay when the selection is cleared.</summary>
    public IReadOnlyList<PadChatCard> Cards
    {
        get => _cards;
        internal set
        {
            if (SetProperty(ref _cards, value))
            {
                OnPropertyChanged(nameof(HasCards));
                OnPropertyChanged(nameof(CardsLabel));
            }
        }
    }

    public bool HasCards => Cards.Count > 0;

    public string CardsLabel => Cards.Count switch
    {
        0 => "Select cards on the pad to talk about them.",
        1 => $"Sees 1 card: \u2068{Cards[0].Title}\u2069",
        _ => $"Sees {Cards.Count} cards: {string.Join(", ", Cards.Select(c => $"\u2068{c.Title}\u2069"))}"
    };

    /// <summary>That the cards are too long for the model, or null.</summary>
    public string? CardsNote
    {
        get => _cardsNote;
        internal set => SetProperty(ref _cardsNote, value);
    }

    /// <summary>The message being typed.</summary>
    public string Draft
    {
        get => _draft;
        set => SetProperty(ref _draft, value ?? string.Empty);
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
