using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>A card under an answer; a click goes to it.</summary>
public sealed record ChatSourceRow(int Number, CanvasItemViewModel Card);

/// <summary>A change under an answer of the agent; <paramref name="Outcome"/> says why it was not made.</summary>
public sealed record ChatStepRow(string Text, string? Outcome)
{
    public bool IsMade => Outcome is null;

    public string Line => IsMade ? $"✓ {Text}" : $"✕ {Text} ({Outcome})";
}

/// <summary>A question and its answer on a Chat card.</summary>
public sealed class ChatTurnViewModel : ObservableObject
{
    private ChatTurnData _data;
    private AnswerPreview? _preview;
    private ChatAgentRun? _agent;

    public ChatTurnViewModel(ChatTurnData data)
    {
        _data = data;
        QuestionDirection = DirectionOf(data.Question);
        ShowReasoning(data.Reasoning);
    }

    public Guid Id => _data.Id;

    public string Question => _data.Question;

    public FlowDirection QuestionDirection { get; }

    /// <summary>The answer, or what is written of it so far.</summary>
    public string Text => _preview?.Text ?? _data.Answer ?? string.Empty;

    public bool HasText => Text.Length > 0;

    public FlowDirection Direction => DirectionOf(Text);

    /// <summary>What the model reasoned, live and after.</summary>
    public ReasoningFold Reasoning { get; private set; } = new();

    public bool IsByAgent => _data.ByAgent;

    /// <summary>What the agent did so far, and what the user did not want.</summary>
    public IReadOnlyList<ChatStepRow> Steps => [.. (_agent is null ? _data.Steps : (IEnumerable<ChatStepData>)_agent.Steps).Select(s => new ChatStepRow(s.Text, s.Outcome))];

    /// <summary>For a request to the agent: whether the pad was changed, whatever the answer says.</summary>
    public string? StepsLabel => !IsByAgent ? null
        : _data.Steps.Count(s => s.Outcome is null) switch
        {
            0 => "Nothing was changed on the pad.",
            1 => "1 change was made. Ctrl+Z on the pad takes it back.",
            int made => $"{made} changes were made. Ctrl+Z on the pad takes them back."
        };

    /// <summary>What is going on, what was not read, or why there is no answer.</summary>
    public string? Status =>
        _preview is not null ? _agent?.Question is not null ? null : _agent?.Stage ?? (_preview.IsWaiting ? "Thinking…" : null)
        : _data is { Answer: null, Notice: null } ? "This answer was not finished. Use “Try again”."
        : _data.Notice;

    /// <summary>The model is loaded or prepared, which can take minutes.</summary>
    public bool IsPreparing => _agent is { Stage: not null, Question: null };

    /// <summary>The answer as it goes to the pad; null until there is one.</summary>
    public DraggedAnswer? Finished => _preview is null && _data.Answer is { } answer ? new DraggedAnswer(Question, answer) : null;

    public bool IsFinished => Finished is not null;

    /// <summary>The cards the answer names, or all it was given when it names none. Only cards that are on the pad.</summary>
    public IReadOnlyList<ChatSourceRow> Sources { get; private set; } = [];

    public string? SourcesLabel { get; private set; }

    /// <summary>The cards that count as this answer's sources.</summary>
    internal IEnumerable<ChatSourceData> Used => _data.Sources.Any(s => s.Cited) ? _data.Sources.Where(s => s.Cited) : _data.Sources;

    internal IEnumerable<Guid> CitedCards => _data.Sources.Where(s => s.Cited).Select(s => s.ItemId);

    /// <summary>Shows <paramref name="answer"/> while it is written.</summary>
    internal void Follow(ChatAnswer answer)
    {
        _preview = answer.Preview;
        Reasoning = _preview.Reasoning;
        _preview.PropertyChanged += OnPreviewChanged;
        _agent = answer.Agent;
        if (_agent is not null)
        {
            _agent.PropertyChanged += OnAgentChanged;
            _agent.Steps.CollectionChanged += OnAgentStep;
        }

        OnPropertyChanged(string.Empty);
    }

    internal void Show(ChatTurnData data)
    {
        if (_preview is not null)
        {
            _preview.PropertyChanged -= OnPreviewChanged;
            _preview = null;
        }

        if (_agent is not null)
        {
            _agent.PropertyChanged -= OnAgentChanged;
            _agent.Steps.CollectionChanged -= OnAgentStep;
            _agent = null;
        }

        _data = data;
        ShowReasoning(data.Reasoning);
        OnPropertyChanged(string.Empty);
    }

    private void ShowReasoning(string? text)
    {
        Reasoning.Show(text ?? string.Empty);
        Reasoning.End();
    }

    internal void FindSources(Func<Guid, CanvasItemViewModel?> cardOf)
    {
        List<ChatSourceData> used = [.. Used];
        Sources = [.. used.Select(s => (s.Number, Card: cardOf(s.ItemId))).Where(s => s.Card is not null).Select(s => new ChatSourceRow(s.Number, s.Card!))];
        int gone = used.Count - Sources.Count;
        string left = gone == 0 ? string.Empty : gone == 1 ? "1 card is not on this pad any more" : $"{gone} cards are not on this pad any more";
        SourcesLabel = used.Count == 0 ? null
            : Sources.Count == 0 ? $"{left}."
            : $"{(IsByAgent ? _data.Sources.Any(s => s.Cited) ? "Changed cards" : "Cards it was given" : _data.Sources.Any(s => s.Cited) ? "Sources" : "Read, but not named in the answer")}{(left.Length == 0 ? string.Empty : $" ({left})")}:";
        OnPropertyChanged(nameof(Sources));
        OnPropertyChanged(nameof(SourcesLabel));
    }

    private void OnAgentChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsPreparing));
    }

    private void OnAgentStep(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(Steps));

    private static FlowDirection DirectionOf(string text) =>
        ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(HasText));
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged(nameof(Status));
    }
}
