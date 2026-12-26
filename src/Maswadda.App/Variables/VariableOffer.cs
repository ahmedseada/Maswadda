using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Variables;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Variables;

/// <summary>The last line of the list: starts a new variable named <paramref name="Name"/>, which may be empty.</summary>
public sealed record NewVariableRow(string Name, string Text);

/// <summary>A quick word: choosing it puts its text in place of the typed word.</summary>
/// <param name="TakesTab">Tab takes this line although it isn't chosen.</param>
public sealed record QuickWordRow(PadVariable Variable, bool TakesTab)
{
    public string Name => Variable.Name;
    public string Value { get; } = VariableRow.StartOf(Variable);
    public FlowDirection ValueDirection => VariableRow.DirectionOf(Value);
}

/// <summary>
/// The list of known names that opens when "{{" is typed in a card's text box (<see cref="VariableView.OffersProperty"/>),
/// and of quick words when the start of one is typed there. One list for the whole app: only the box with the keyboard can use it. The keyboard stays in the box.
/// </summary>
public static class VariableOffer
{
    // The app has one UI thread; tests have many, and controls belong to theirs.
    [ThreadStatic]
    private static Popup? _popup;
    [ThreadStatic]
    private static VariableOfferList? _list;
    [ThreadStatic]
    private static TextBox? _box;
    [ThreadStatic]
    private static string? _word; // what the list of quick words was opened for; null for the names after "{{"
    [ThreadStatic]
    private static TextBox? _making;
    [ThreadStatic]
    private static bool _inserting;

    /// <summary>Where the word starts for which the user closed the list with Escape.</summary>
    private static readonly DependencyProperty QuietAtProperty =
        DependencyProperty.RegisterAttached("QuietAt", typeof(int), typeof(VariableOffer), new PropertyMetadata(-1));

    /// <summary>Before any handler of a single box, so Enter takes a name and does not add a row.</summary>
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey));

    public static bool IsOpen => _popup?.IsOpen == true;

    /// <summary>True while the Variables window makes a variable for this box: the box only seems to be left.</summary>
    public static bool IsMakingFor(TextBox box) => ReferenceEquals(_making, box);

    /// <summary>The start of a name between "{{" and the caret, or null when the caret is not in one.</summary>
    public static string? Typed(string text, int caret)
    {
        int from = Math.Max(0, caret - VariableSyntax.MaxName - 2);
        int open = caret < 2 ? -1 : text.LastIndexOf("{{", caret - 1, caret - from, StringComparison.Ordinal);
        if (open < 0)
        {
            return null;
        }

        string typed = text[(open + 2)..caret];
        return typed.Length == 0 || VariableSyntax.IsName(typed) ? typed : null;
    }

    /// <summary>The word that ends at the caret, or null when the caret is in a word, after none, or in a "{{ name".</summary>
    public static string? Word(string text, int caret)
    {
        if (caret < text.Length && IsInWord(text[caret]))
        {
            return null;
        }

        int start = caret;
        while (start > 0 && caret - start <= VariableSyntax.MaxName && (IsInWord(text[start - 1]) || text[start - 1] is '.' or '-'))
        {
            start--;
        }

        while (start < caret && text[start] is '.' or '-')
        {
            start++;
        }

        return start == caret || text.AsSpan(0, start).TrimEnd(" \t").EndsWith("{{", StringComparison.Ordinal) ? null : text[start..caret];
    }

    private static bool IsInWord(char c) => char.IsLetterOrDigit(c) || c == '_' ||
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    public static IReadOnlyList<PadVariable> NamesFor(PadVariables variables, Guid boardId, string typed) =>
        [.. variables.For(boardId).DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Where(v => v.Name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Take(30)];

    /// <summary>The lines for <paramref name="typed"/>: a <see cref="VariableRow"/> for each name, then a <see cref="NewVariableRow"/>.</summary>
    public static IReadOnlyList<object> RowsFor(PadVariables variables, Guid boardId, string typed, bool canMake)
    {
        List<object> rows = [.. NamesFor(variables, boardId, typed).Select(v => new VariableRow(v, 0, IsHidden: false))];
        if (canMake)
        {
            // A name that exists would only lead to the question whether to replace it.
            string name = variables.Find(typed, boardId) is null ? typed : string.Empty;
            rows.Add(new NewVariableRow(name, rows.Count > 0 || typed.Length == 0 ? "New variable…" : $"New variable “{typed}”…"));
        }

        return rows;
    }

    public static void OnTextChanged(TextBox box, UndoAction change)
    {
        if (_inserting)
        {
            return;
        }

        if (!box.IsKeyboardFocused || ElementChrome.GetOwner(box) is not { } owner || owner.AllVariables is not { } variables)
        {
            Close();
            return;
        }

        if (!PadVariables.MayUse(box.Text) || Typed(box.Text, box.CaretIndex) is not { } typed)
        {
            OfferQuickWords(box, owner, variables, change);
            return;
        }

        // In these "{{" often is the language's own (Jinja, Vue, a formula, a shape), so nothing is chosen before the user does.
        Open(box, null, RowsFor(variables, owner.BoardId, typed, BoardOf(owner)?.NewVariable is not null), variables.For(owner.BoardId).Count == 0, !IsCode(owner));
    }

    private static bool IsCode(CanvasItemViewModel owner) => owner.ItemType is CanvasItemType.Code or CanvasItemType.Latex or CanvasItemType.Mermaid;

    private static void OfferQuickWords(TextBox box, CanvasItemViewModel owner, PadVariables variables, UndoAction change)
    {
        string? word = Word(box.Text, box.CaretIndex);
        int start = word is null ? -1 : box.CaretIndex - word.Length;
        bool isQuiet = start >= 0 && (int)box.GetValue(QuietAtProperty) == start;
        if (!isQuiet)
        {
            box.ClearValue(QuietAtProperty);
        }

        // Undo gives the typed word back; offering its text again would only be in the way.
        if (word is null || isQuiet || box.IsReadOnly || change is UndoAction.Undo or UndoAction.Redo ||
            variables.QuickWords(word, owner.BoardId) is not { Count: > 0 } found)
        {
            Close();
            return;
        }

        // Where Tab writes a tab, the half of a word says nothing: only a complete one is offered, and Tab stays a tab.
        bool isCode = IsCode(owner) || box.AcceptsTab;
        if (isCode && found[0].Name.Length != word.Length)
        {
            Close();
            return;
        }

        Open(box, word, [.. found.Select((v, i) => new QuickWordRow(v, TakesTab: i == 0 && !isCode))], hasNoVariables: false, chooses: false);
    }

    private static BoardViewModel? BoardOf(CanvasItemViewModel owner) => owner.Host?.CreateActionContext().Board;

    private static void Open(TextBox box, string? word, IReadOnlyList<object> rows, bool hasNoVariables, bool chooses)
    {
        // A closed popup keeps its old size when the direction of its list changes, so each direction gets a new one.
        if (_popup is null || _list is null || _list.FlowDirection != box.FlowDirection)
        {
            Close();
            _list = new VariableOfferList { FlowDirection = box.FlowDirection };
            _list.Picked += Take;
            _popup = new Popup { Child = _list, AllowsTransparency = true, Placement = PlacementMode.Bottom, Focusable = false };
        }

        if (!ReferenceEquals(_box, box))
        {
            Close();
            _box = box;
            box.LostKeyboardFocus += OnBoxLeft;
        }

        _word = word;
        Rect caret = box.GetRectFromCharacterIndex(box.CaretIndex);
        _popup.PlacementTarget = box;
        _popup.PlacementRectangle = caret.IsEmpty ? new Rect(0, 0, 0, box.ActualHeight) : caret;
        _list.Show(rows, hasNoVariables, chooses);
        _popup.IsOpen = true;
    }

    private static void OnBoxLeft(object sender, KeyboardFocusChangedEventArgs e) => Close();

    /// <summary>
    /// Escape: closes the list, for a quick word until another word is typed; false when it was not open. For windows that
    /// see Escape before the box does.
    /// </summary>
    public static bool Dismiss()
    {
        if (IsOpen && _box is not null && _word is not null)
        {
            _box.SetValue(QuietAtProperty, _box.CaretIndex - _word.Length);
        }

        return Close();
    }

    private static bool Close()
    {
        bool wasOpen = IsOpen;
        if (_popup is not null)
        {
            _popup.IsOpen = false;
        }

        if (_box is not null)
        {
            _box.LostKeyboardFocus -= OnBoxLeft;
            _box = null;
        }

        _word = null;
        return wasOpen;
    }

    private static void OnKey(object sender, KeyEventArgs e)
    {
        if (!IsOpen || !ReferenceEquals(sender, _box) || _list is null)
        {
            return;
        }

        bool isPlain = e.KeyboardDevice.Modifiers == ModifierKeys.None;
        if (_word is not null)
        {
            if (!IsAtWord(_box, _word))
            {
                Close();
                return;
            }

            if (e.Key is Key.Down or Key.Up)
            {
                if (isPlain && (_list.Selected is not null || (e.Key == Key.Down && MayEnterList(_box, _list))))
                {
                    _list.Move(e.Key == Key.Down ? 1 : -1, canLeave: true);
                    e.Handled = true;
                }
                else
                {
                    Close();
                }

                return;
            }

            if (e.Key == Key.Tab && isPlain && (_list.Selected ?? _list.First) is QuickWordRow quick && (quick.TakesTab || _list.Selected is not null))
            {
                e.Handled = true;
                Take(quick);
                return;
            }
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                _list.Move(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Enter or Key.Tab when _list.Selected is { } row && isPlain:
                e.Handled = true;
                Take(row);
                break;
            case Key.Escape:
                Dismiss();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter or Key.Tab:
                Close();
                break;
        }
    }

    /// <summary>
    /// Down belongs to the text: it goes to the list only after a complete word, or where it would do nothing, on the last
    /// line of a box with several. In a box with one line it often goes to the next row.
    /// </summary>
    private static bool MayEnterList(TextBox box, VariableOfferList list) => list.First is QuickWordRow first &&
        (first.Name.Length == _word?.Length || (box.AcceptsReturn && box.GetLineIndexFromCharacterIndex(box.CaretIndex) == box.LineCount - 1));

    private static bool IsAtWord(TextBox box, string word) => box.SelectionLength == 0 && Word(box.Text, box.CaretIndex) == word;

    private static void Take(object row)
    {
        TextBox? box = _box;
        string? word = _word;
        Close();
        if (box is null)
        {
            return;
        }

        if (row is QuickWordRow quick)
        {
            if (word is not null && IsAtWord(box, word))
            {
                InsertText(box, word.Length, quick.Variable.Stored);
            }
        }
        else if (row is VariableRow known)
        {
            Insert(box, known.Name);
        }
        else if (row is NewVariableRow made)
        {
            _ = MakeAsync(box, made.Name);
        }
    }

    /// <summary>Opens the Variables window for a new one. The name goes where "{{" was typed, unless the user went on elsewhere.</summary>
    private static async Task MakeAsync(TextBox box, string name)
    {
        if (ElementChrome.GetOwner(box) is not { } owner || BoardOf(owner) is not { NewVariable: { } make } board)
        {
            return;
        }

        (string text, int caret) = (box.Text, box.CaretIndex);
        _making = box;
        try
        {
            if (await make(string.Empty, name) is { } saved && box.IsFocused && box.Text == text)
            {
                box.CaretIndex = caret;
                Insert(box, saved);
            }
        }
        catch (Exception ex)
        {
            board.NotificationCenter.ReportCrash("New Variable", ex);
        }
        finally
        {
            _making = null;
        }
    }

    /// <summary>Completes the name at the caret, with its closing braces, as one step of the box's own undo.</summary>
    public static void Insert(TextBox box, string name)
    {
        if (Typed(box.Text, box.CaretIndex) is not { } typed)
        {
            return;
        }

        int closing = box.Text.AsSpan(box.CaretIndex).StartsWith("}}", StringComparison.Ordinal) ? 2 : 0;
        Replace(box, box.CaretIndex - typed.Length, typed.Length + closing, name + "}}");
    }

    /// <summary>Like a paste: one line in a box with one line, and no more than the box can hold.</summary>
    private static void InsertText(TextBox box, int typed, string text)
    {
        text = text.ReplaceLineEndings(box.AcceptsReturn ? Environment.NewLine : " ");
        int room = box.MaxLength == 0 ? text.Length : Math.Max(0, box.MaxLength - box.Text.Length + typed);
        Replace(box, box.CaretIndex - typed, typed, text.Length > room ? text[..room] : text);
    }

    private static void Replace(TextBox box, int start, int length, string text)
    {
        _inserting = true;
        try
        {
            box.Select(start, length);
            box.SelectedText = text;
            box.Select(start + text.Length, 0);
        }
        finally
        {
            _inserting = false;
        }
    }
}
