using System.Collections.Specialized;
using System.ComponentModel;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>A card under an answer; a click goes to it.</summary>
public sealed record ChatSourceRow(int Number, CanvasItemViewModel Card);

/// <summary>A change under an answer of the agent; <paramref name="Outcome"/> says why it was not made.</summary>
public sealed record ChatStepRow(string Text, string? Outcome, string? Back = null)
{
    public bool IsMade => Outcome is null;

    public string Line => IsMade ? Back is null ? $"✓ {Text}" : $"✓ {Text}. {Back}" : $"✕ {Text} ({Outcome})";
}

/// <summary>A question and its answer on a Chat card.</summary>
public sealed class ChatTurnViewModel : ChatTurnRow
{
    private ChatTurnData _data;
    private AnswerPreview? _preview;
    private ChatAgentRun? _agent;
    private ReasoningFold _reasoning = new();

    public ChatTurnViewModel(ChatTurnData data)
        : base(data.Question)
    {
        _data = data;
        ShowReasoning(data.Reasoning);
    }

    public Guid Id => _data.Id;

    public override string ShownText => _preview?.Text ?? _data.Answer ?? string.Empty;

    public override ReasoningFold Reasoning => _reasoning;

    public override bool IsWriting => _preview is not null;

    public override ChatTurnRow Details => this;

    public bool IsByAgent => _data.ByAgent;

    /// <summary>What the agent did so far, and what the user did not want.</summary>
    public IReadOnlyList<ChatStepRow> Steps => [.. (_agent is null ? _data.Steps : (IEnumerable<ChatStepData>)_agent.Steps).Select(s => new ChatStepRow(s.Text, s.Outcome, s.Back))];

    /// <summary>For a request to the agent: whether the pad was changed, whatever the answer says.</summary>
    public string? StepsLabel => !IsByAgent ? null
        : _data.Steps.Count(s => s is { Outcome: null, Back: null }) switch
        {
            0 when _data.Steps.Any(s => s.Outcome is null) => null, // each says for itself how to put it back
            0 => "Nothing was changed on the pad.",
            1 => "1 change was made. Ctrl+Z on the pad takes it back.",
            int made => $"{made} changes were made. Ctrl+Z on the pad takes them back."
        };

    public override string? Status =>
        _preview is not null ? _agent?.Question is not null ? null : _agent?.Stage ?? (_preview.IsWaiting ? "Thinking…" : null)
        : _data is { Answer: null, Notice: null } ? "This answer was not finished. Use “Try again”."
        : _data.Notice;

    /// <summary>The model is loaded or prepared, which can take minutes.</summary>
    public bool IsPreparing => _agent is { Stage: not null, Question: null };

    public override DraggedAnswer? Finished => _preview is null && _data.Answer is { } answer ? new DraggedAnswer(Question, answer) : null;

    /// <summary>The cards the answer names, or all it was given when it names none. Only cards that are on the pad.</summary>
    public IReadOnlyList<ChatSourceRow> Sources { get; private set; } = [];

    public string? SourcesLabel { get; private set; }

    /// <summary>The cards the agent found on other pads.</summary>
    public IReadOnlyList<ChatElsewhereData> Elsewhere => _data.Elsewhere;

    public string? ElsewhereLabel => Elsewhere.Count == 0 ? null : "On other pads:";

    /// <summary>The cards that count as this answer's sources.</summary>
    internal IEnumerable<ChatSourceData> Used => _data.Sources.Any(s => s.Cited) ? _data.Sources.Where(s => s.Cited) : _data.Sources;

    internal IEnumerable<Guid> CitedCards => _data.Sources.Where(s => s.Cited).Select(s => s.ItemId);

    /// <summary>Shows <paramref name="answer"/> while it is written.</summary>
    internal void Follow(ChatAnswer answer)
    {
        _preview = answer.Preview;
        _reasoning = _preview.Reasoning;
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

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(ShownText));
        OnPropertyChanged(nameof(HasShownText));
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged(nameof(Status));
    }
}
