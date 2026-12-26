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

/// <summary>
/// The list of known names that opens when "{{" is typed in a card's text box (<see cref="VariableView.OffersProperty"/>).
/// One list for the whole app: only the box with the keyboard can use it. The keyboard stays in the box.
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
    private static TextBox? _making;
    [ThreadStatic]
    private static bool _inserting;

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

    public static void OnTextChanged(TextBox box)
    {
        if (_inserting)
        {
            return;
        }

        if (!box.IsKeyboardFocused || !PadVariables.MayUse(box.Text) || Typed(box.Text, box.CaretIndex) is not { } typed ||
            ElementChrome.GetOwner(box) is not { } owner || owner.AllVariables is not { } variables)
        {
            Close();
            return;
        }

        // In these "{{" often is the language's own (Jinja, Vue, a formula, a shape), so nothing is chosen before the user does.
        bool chooses = owner.ItemType is not (CanvasItemType.Code or CanvasItemType.Latex or CanvasItemType.Mermaid);
        Open(box, RowsFor(variables, owner.BoardId, typed, BoardOf(owner)?.NewVariable is not null), variables.For(owner.BoardId).Count == 0, chooses);
    }

    private static BoardViewModel? BoardOf(CanvasItemViewModel owner) => owner.Host?.CreateActionContext().Board;

    private static void Open(TextBox box, IReadOnlyList<object> rows, bool hasNoVariables, bool chooses)
    {
        if (_popup is null || _list is null)
        {
            _list = new VariableOfferList();
            _list.Picked += Take;
            _popup = new Popup { Child = _list, AllowsTransparency = true, Placement = PlacementMode.Bottom, Focusable = false };
        }

        if (!ReferenceEquals(_box, box))
        {
            Close();
            _box = box;
            box.LostKeyboardFocus += OnBoxLeft;
        }

        Rect caret = box.GetRectFromCharacterIndex(box.CaretIndex);
        _popup.PlacementTarget = box;
        _popup.PlacementRectangle = caret.IsEmpty ? new Rect(0, 0, 0, box.ActualHeight) : caret;
        _list.FlowDirection = box.FlowDirection;
        _list.Show(rows, hasNoVariables, chooses);
        _popup.IsOpen = true;
    }

    private static void OnBoxLeft(object sender, KeyboardFocusChangedEventArgs e) => Close();

    /// <summary>Closes the list; false when it was not open. For windows that see Escape before the box does.</summary>
    public static bool Close()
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

        return wasOpen;
    }

    private static void OnKey(object sender, KeyEventArgs e)
    {
        if (!IsOpen || !ReferenceEquals(sender, _box) || _list is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.Up:
                _list.Move(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            case Key.Enter or Key.Tab when _list.Selected is { } row && e.KeyboardDevice.Modifiers == ModifierKeys.None:
                e.Handled = true;
                Take(row);
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Home or Key.End or Key.Enter or Key.Tab:
                Close();
                break;
        }
    }

    private static void Take(object row)
    {
        TextBox? box = _box;
        Close();
        if (box is null)
        {
            return;
        }

        if (row is VariableRow known)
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

        int caret = box.CaretIndex;
        int start = caret - typed.Length;
        int closing = box.Text.AsSpan(caret).StartsWith("}}", StringComparison.Ordinal) ? 2 : 0;
        _inserting = true;
        try
        {
            box.Select(start, typed.Length + closing);
            box.SelectedText = name + "}}";
            box.Select(start + name.Length + 2, 0);
        }
        finally
        {
            _inserting = false;
        }
    }
}
