using System.Windows;
using Maswadda.Application.Services;

namespace Maswadda.App.ViewModels;

/// <summary>
/// What a model reasons before it answers: open while there is nothing else to read, folded when the answer starts. Once the
/// user opens or folds it, it stays that way.
/// </summary>
public sealed class ReasoningFold : ObservableObject
{
    private string _text = string.Empty;
    private bool _isThinking = true;
    private bool _hasEnded;
    private bool? _byUser;

    public string Text
    {
        get => _text;
        private set
        {
            if (SetProperty(ref _text, value))
            {
                OnPropertyChanged(nameof(HasText));
                OnPropertyChanged(nameof(Direction));
            }
        }
    }

    public bool HasText => Text.Length > 0;

    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string Label => _isThinking ? "Thinking…" : "Reasoning";

    public bool IsOpen
    {
        get => _byUser ?? _isThinking;
        set
        {
            _byUser = value;
            OnPropertyChanged();
        }
    }

    internal void Show(string text) => Text = text;

    /// <summary>Nothing more is written.</summary>
    internal void End()
    {
        _hasEnded = true;
        AnswerStarted(true);
    }

    /// <summary>The answer started; false when it starts again.</summary>
    internal void AnswerStarted(bool hasText)
    {
        bool isThinking = !hasText && !_hasEnded;
        if (_isThinking != isThinking)
        {
            _isThinking = isThinking;
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(IsOpen));
        }
    }
}
