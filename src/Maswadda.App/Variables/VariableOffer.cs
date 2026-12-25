using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.Application.Variables;

namespace Maswadda.App.Variables;

/// <summary>
/// The list of known names that opens when "{{" is typed in a card's text box (<see cref="VariableView.InEditorProperty"/>).
/// One list for the whole app: only the box with the keyboard can use it. The keyboard stays in the box.
/// </summary>
public static class VariableOffer
{
    private static Popup? _popup;
    private static ListBox? _list;
    private static TextBox? _box;
    private static bool _inserting;

    /// <summary>Before any handler of a single box, so Enter takes a name and does not add a row.</summary>
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey));

    public static bool IsOpen => _popup?.IsOpen == true;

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

    public static void OnTextChanged(TextBox box)
    {
        if (_inserting)
        {
            return;
        }

        if (!box.IsKeyboardFocused || !PadVariables.MayUse(box.Text) || Typed(box.Text, box.CaretIndex) is not { } typed ||
            ElementChrome.GetOwner(box) is not { } owner || owner.AllVariables is not { } variables ||
            NamesFor(variables, owner.BoardId, typed) is not { Count: > 0 } names)
        {
            Close();
            return;
        }

        Open(box, names);
    }

    private static void Open(TextBox box, IReadOnlyList<PadVariable> names)
    {
        if (_popup is null)
        {
            _list = new ListBox { BorderThickness = new Thickness(0), Focusable = false, MaxHeight = 190, MinWidth = 150, MaxWidth = 340, DisplayMemberPath = nameof(PadVariable.Name) };
            _list.SetResourceReference(Control.BackgroundProperty, "SurfaceElevatedBrush");
            _list.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            _list.PreviewMouseLeftButtonDown += OnListClick;
            var border = new Border { Child = _list, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(2) };
            border.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
            _popup = new Popup { Child = border, AllowsTransparency = true, Placement = PlacementMode.Bottom, Focusable = false };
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
        _list!.ItemsSource = names;
        _list.SelectedIndex = 0;
        _popup.IsOpen = true;
    }

    private static void OnBoxLeft(object sender, KeyboardFocusChangedEventArgs e) => Close();

    public static void Close()
    {
        if (_popup is not null)
        {
            _popup.IsOpen = false;
        }

        if (_box is not null)
        {
            _box.LostKeyboardFocus -= OnBoxLeft;
            _box = null;
        }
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
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, _list.Items.Count - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter or Key.Tab:
                Take(_list.SelectedItem as PadVariable);
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Home or Key.End:
                Close();
                break;
        }
    }

    private static void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: PadVariable picked })
        {
            Take(picked);
            e.Handled = true;
        }
    }

    private static void Take(PadVariable? picked)
    {
        TextBox? box = _box;
        Close();
        if (box is not null && picked is not null)
        {
            Insert(box, picked.Name);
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
