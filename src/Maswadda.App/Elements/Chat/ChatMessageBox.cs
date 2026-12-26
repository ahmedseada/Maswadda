using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>A line of the @ list.</summary>
public sealed record ChatCardChoice(CanvasItemViewModel Card, string Title, bool IsCurrent);

/// <summary>
/// The message box of a chat, on a card or in the panel: the text being typed, and the @ list that chooses a card of the pad.
/// The view is <see cref="ChatInputBox"/>.
/// </summary>
/// <param name="send">Sends the message.</param>
/// <param name="offered">The cards of the pad that may be named.</param>
/// <param name="isChosen">Whether a card is chosen already.</param>
/// <param name="choose">Adds a card to the chosen ones.</param>
public sealed class ChatMessageBox(
    ICommand send, Func<IEnumerable<CanvasItemViewModel>> offered, Predicate<CanvasItemViewModel> isChosen, Action<CanvasItemViewModel> choose) : ObservableObject
{
    /// <summary>The lines the @ list shows at once; the arrow keys move it on.</summary>
    public const int ShownChoices = 6;

    private const int LongestFilter = 40;

    private string _text = string.Empty;
    private List<CanvasItemViewModel> _found = [];
    private IReadOnlyList<ChatCardChoice> _choices = [];
    private string? _nothing;
    private int _current;
    private int _at = -1;
    private int _caret;
    private int _dismissed = -1;
    private int? _caretAfterPick;
    private ICommand? _pick;

    /// <summary>Secrets are not even named; a chat is no source.</summary>
    public static bool CanName(CanvasItemViewModel card) => card.ItemType is not (CanvasItemType.Secret or CanvasItemType.Chat);

    public static string TitleOf(CanvasItemViewModel card) => string.IsNullOrWhiteSpace(card.Title) ? "Untitled" : card.Title;

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsBlank));
                OnPropertyChanged(nameof(Direction));
                if (_text.Length == 0)
                {
                    Close();
                }
            }
        }
    }

    /// <summary>The way the message is written.</summary>
    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public bool IsBlank => string.IsNullOrWhiteSpace(Text);

    /// <summary>A text was put in for the user to change or send.</summary>
    public event Action? Filled;

    public void Fill(string text)
    {
        _caretAfterPick = text.Length;
        Text = text;
        Filled?.Invoke();
    }

    public ICommand SendCommand => send;

    public ICommand PickCommand => _pick ??= new RelayCommand<ChatCardChoice>(choice => { if (choice is not null) { Pick(choice.Card); } });

    public IReadOnlyList<ChatCardChoice> Choices => _choices;

    /// <summary>True while the @ list has cards to choose.</summary>
    public bool IsChoosing => _choices.Count > 0;

    /// <summary>Why the @ list has no card, or null.</summary>
    public string? Nothing => _nothing;

    /// <summary>True while the @ list or its line is on the screen.</summary>
    public bool IsListOpen => IsChoosing || Nothing is not null;

    public string? MoreChoices => _found.Count > _choices.Count ? $"{_found.Count} cards. Type to find one, or use the arrow keys." : null;

    /// <summary>Opens, filters or closes the @ list for the text before the caret.</summary>
    public void CaretMoved(int caret)
    {
        _caret = Math.Clamp(caret, 0, Text.Length);
        int at = _caret == 0 ? -1 : Text.LastIndexOf('@', _caret - 1);
        string typed = at < 0 ? string.Empty : Text[(at + 1).._caret];
        bool opens = at >= 0 && (at == 0 || char.IsWhiteSpace(Text[at - 1])) && typed.Length <= LongestFilter && !typed.Contains('\n', StringComparison.Ordinal);
        if (!opens || at == _dismissed)
        {
            _dismissed = opens ? _dismissed : -1;
            Close();
            return;
        }

        _at = at;
        _current = 0;
        List<CanvasItemViewModel> cards = [.. offered().Where(CanName)];
        _found =
        [
            .. cards.Where(c => !isChosen(c) && TitleOf(c).Contains(typed, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(c => TitleOf(c).StartsWith(typed, StringComparison.CurrentCultureIgnoreCase))
                .ThenBy(TitleOf, StringComparer.CurrentCultureIgnoreCase)
        ];
        _nothing = _found.Count > 0 ? null
            : cards.Count == 0 ? "This pad has no other cards yet."
            : cards.All(c => isChosen(c)) ? "Every card of this pad is chosen already."
            : $"No card is called “{typed.Trim()}”.";
        Show();
    }

    public void MoveChoice(int by)
    {
        if (IsChoosing)
        {
            _current = Math.Clamp(_current + by, 0, _found.Count - 1);
            Show();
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
    public void Dismiss()
    {
        _dismissed = _at;
        Close();
    }

    private void Pick(CanvasItemViewModel card)
    {
        string name = $"“{TitleOf(card)}” ";
        _caretAfterPick = _at + name.Length;
        string text = string.Concat(Text.AsSpan(0, _at), name, Text.AsSpan(_caret));
        Close();
        Text = text;
        choose(card);
    }

    private void Close()
    {
        if (IsListOpen)
        {
            _found = [];
            _nothing = null;
            Show();
        }
    }

    private void Show()
    {
        int first = Math.Max(0, _current - ShownChoices + 1);
        _choices = [.. _found.Skip(first).Take(ShownChoices).Select((c, i) => new ChatCardChoice(c, TitleOf(c), first + i == _current))];
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(IsChoosing));
        OnPropertyChanged(nameof(Nothing));
        OnPropertyChanged(nameof(IsListOpen));
        OnPropertyChanged(nameof(MoreChoices));
    }
}
