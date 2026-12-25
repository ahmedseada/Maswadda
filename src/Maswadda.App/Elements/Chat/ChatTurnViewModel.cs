using System.ComponentModel;
using System.Windows;
using Maswadda.App.AskPads;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>A card under an answer; a click goes to it.</summary>
public sealed record ChatSourceRow(int Number, CanvasItemViewModel Card);

/// <summary>A question and its answer on a Chat card.</summary>
public sealed class ChatTurnViewModel : ObservableObject
{
    private ChatTurnData _data;
    private AnswerPreview? _preview;

    public ChatTurnViewModel(ChatTurnData data)
    {
        _data = data;
        QuestionDirection = DirectionOf(data.Question);
    }

    public Guid Id => _data.Id;

    public string Question => _data.Question;

    public FlowDirection QuestionDirection { get; }

    /// <summary>The answer, or what is written of it so far.</summary>
    public string Text => _preview?.Text ?? _data.Answer ?? string.Empty;

    public bool HasText => Text.Length > 0;

    public FlowDirection Direction => DirectionOf(Text);

    public string? Reasoning => _data.Reasoning;

    /// <summary>What is going on, what was not read, or why there is no answer.</summary>
    public string? Status =>
        _preview is not null ? _preview.HasText ? null : "Thinking…"
        : _data is { Answer: null, Notice: null } ? "This answer was not finished. Use “Try again”."
        : _data.Notice;

    /// <summary>The answer as it goes to the pad; null until there is one.</summary>
    public DraggedAnswer? Finished => _preview is null && _data.Answer is { } answer ? new DraggedAnswer(Question, answer) : null;

    public bool IsFinished => Finished is not null;

    /// <summary>The cards the answer names, or all it was given when it names none. Only cards that are on the pad.</summary>
    public IReadOnlyList<ChatSourceRow> Sources { get; private set; } = [];

    public string? SourcesLabel { get; private set; }

    /// <summary>The cards that count as this answer's sources.</summary>
    internal IEnumerable<ChatSourceData> Used => _data.Sources.Any(s => s.Cited) ? _data.Sources.Where(s => s.Cited) : _data.Sources;

    internal IEnumerable<Guid> CitedCards => _data.Sources.Where(s => s.Cited).Select(s => s.ItemId);

    /// <summary>Shows <paramref name="preview"/> while it is written.</summary>
    internal void Follow(AnswerPreview preview)
    {
        _preview = preview;
        preview.PropertyChanged += OnPreviewChanged;
        OnPropertyChanged(string.Empty);
    }

    internal void Show(ChatTurnData data)
    {
        if (_preview is not null)
        {
            _preview.PropertyChanged -= OnPreviewChanged;
            _preview = null;
        }

        _data = data;
        OnPropertyChanged(string.Empty);
    }

    internal void FindSources(Func<Guid, CanvasItemViewModel?> cardOf)
    {
        List<ChatSourceData> used = [.. Used];
        Sources = [.. used.Select(s => (s.Number, Card: cardOf(s.ItemId))).Where(s => s.Card is not null).Select(s => new ChatSourceRow(s.Number, s.Card!))];
        int gone = used.Count - Sources.Count;
        string left = gone == 0 ? string.Empty : gone == 1 ? "1 card is not on this pad any more" : $"{gone} cards are not on this pad any more";
        SourcesLabel = used.Count == 0 ? null
            : Sources.Count == 0 ? $"{left}."
            : $"{(_data.Sources.Any(s => s.Cited) ? "Sources" : "Read, but not named in the answer")}{(left.Length == 0 ? string.Empty : $" ({left})")}:";
        OnPropertyChanged(nameof(Sources));
        OnPropertyChanged(nameof(SourcesLabel));
    }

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
