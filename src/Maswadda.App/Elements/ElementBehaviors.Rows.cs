using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;

namespace Maswadda.App.Elements;

/// <summary>
/// Row editing and menu-button behaviours (agent C2), part of the one shared element behaviour set:
/// <list type="bullet">
/// <item><c>RowEditing</c>: the keyboard of every row editor of Bullets, Task List and Tree View: Enter adds a row
/// (splitting at the caret), Backspace on an empty row removes it, Tab / Shift+Tab indent / outdent, Up / Down move
/// between rows, Alt+Up / Alt+Down move the row, Ctrl+Enter ticks a task. Edits are saved at once.</item>
/// <item><c>ActionsMenuOnClick</c>: a button that opens a menu of <see cref="ActionDescriptor"/>s (the bullet
/// "Marker ▾" choices), rendered by <see cref="ActionMenuBuilder"/> like every other menu.</item>
/// </list>
/// </summary>
public static partial class ElementBehaviors
{
    public static readonly DependencyProperty RowEditingProperty = DependencyProperty.RegisterAttached(
        "RowEditing", typeof(bool), typeof(ElementBehaviors), new PropertyMetadata(false, OnRowEditingChanged));

    public static readonly DependencyProperty ActionsMenuOnClickProperty = DependencyProperty.RegisterAttached(
        "ActionsMenuOnClick", typeof(IEnumerable), typeof(ElementBehaviors), new PropertyMetadata(null, OnActionsMenuOnClickChanged));

    public static bool GetRowEditing(DependencyObject d) => (bool)d.GetValue(RowEditingProperty);

    public static void SetRowEditing(DependencyObject d, bool value) => d.SetValue(RowEditingProperty, value);

    public static IEnumerable? GetActionsMenuOnClick(DependencyObject d) => (IEnumerable?)d.GetValue(ActionsMenuOnClickProperty);

    public static void SetActionsMenuOnClick(DependencyObject d, IEnumerable? value) => d.SetValue(ActionsMenuOnClickProperty, value);

    /// <summary>What a row key does; <see cref="RowKeyAction.None"/> leaves the key to the text box.</summary>
    public enum RowKeyAction
    {
        None,
        InsertRow,
        RemoveEmptyRow,
        Indent,
        Outdent,
        FocusAbove,
        FocusBelow,
        MoveUp,
        MoveDown,
        ToggleChecked
    }

    /// <summary>
    /// Maps a key in a row editor to its action (UI-free, unit-tested). <paramref name="caretAtStart"/> /
    /// <paramref name="onFirstLine"/> / <paramref name="onLastLine"/> describe the caret in the row's text.
    /// </summary>
    public static RowKeyAction ResolveRowKey(
        Key key,
        ModifierKeys modifiers,
        bool textIsEmpty,
        bool caretAtStart,
        bool hasSelection,
        bool onFirstLine,
        bool onLastLine)
    {
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        return key switch
        {
            Key.Enter when ctrl && !alt => RowKeyAction.ToggleChecked,
            Key.Enter when !shift && !alt => RowKeyAction.InsertRow,
            Key.Back when textIsEmpty && !hasSelection && modifiers == ModifierKeys.None => RowKeyAction.RemoveEmptyRow,
            Key.Back when caretAtStart && !hasSelection && modifiers == ModifierKeys.None => RowKeyAction.Outdent,
            Key.Tab when shift && !ctrl && !alt => RowKeyAction.Outdent,
            Key.Tab when !ctrl && !alt => RowKeyAction.Indent,
            Key.Up when alt && !ctrl => RowKeyAction.MoveUp,
            Key.Down when alt && !ctrl => RowKeyAction.MoveDown,
            Key.Up when modifiers == ModifierKeys.None && onFirstLine => RowKeyAction.FocusAbove,
            Key.Down when modifiers == ModifierKeys.None && onLastLine => RowKeyAction.FocusBelow,
            _ => RowKeyAction.None
        };
    }

    private static void OnRowEditingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.PreviewKeyDown -= OnRowPreviewKeyDown;
        if (e.NewValue is true)
        {
            box.PreviewKeyDown += OnRowPreviewKeyDown;
        }
    }

    private static async void OnRowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box ||
            box.DataContext is not ListRowViewModel row ||
            ElementChrome.GetOwner(box) is not StructuredListElementViewModel list)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        string text = box.Text ?? string.Empty;
        int caret = box.CaretIndex;
        int lineCount = Math.Max(1, box.LineCount);
        int caretLine = SafeLineIndex(box, caret);
        RowKeyAction action = ResolveRowKey(
            key,
            Keyboard.Modifiers,
            text.Length == 0,
            caret == 0,
            box.SelectionLength > 0,
            caretLine <= 0,
            caretLine < 0 || caretLine >= lineCount - 1);

        if (action == RowKeyAction.None)
        {
            return;
        }

        e.Handled = true;
        ItemsControl? host = ItemsControl.ItemsControlFromItemContainer(FindContainer(box)) ?? FindAncestor<ItemsControl>(box);

        // Push the text box's pending text into the row before the row model changes.
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        // The cursor moves at once and the save follows: a key typed while the save waits belongs to the new row.
        Task saved = Task.CompletedTask;
        try
        {
            switch (action)
            {
                case RowKeyAction.InsertRow:
                    ListRowViewModel created = list.InsertRowAfter(row, caret);
                    saved = list.CommitEditsAsync();
                    FocusRow(host, created, 0);
                    break;
                case RowKeyAction.RemoveEmptyRow:
                    ListRowViewModel? next = list.RemoveRowKeepingChildren(row);
                    saved = list.CommitEditsAsync();
                    FocusRow(host, next, int.MaxValue);
                    break;
                case RowKeyAction.Indent:
                    saved = list.EditAndSaveAsync(() => list.IndentRow(row));
                    FocusRow(host, row, caret);
                    break;
                case RowKeyAction.Outdent:
                    saved = list.EditAndSaveAsync(() => list.OutdentRow(row));
                    FocusRow(host, row, caret);
                    break;
                case RowKeyAction.MoveUp:
                    saved = list.EditAndSaveAsync(() => list.MoveRowUp(row));
                    FocusRow(host, row, caret);
                    break;
                case RowKeyAction.MoveDown:
                    saved = list.EditAndSaveAsync(() => list.MoveRowDown(row));
                    FocusRow(host, row, caret);
                    break;
                case RowKeyAction.FocusAbove:
                    FocusRow(host, list.RowAbove(row), caret);
                    break;
                case RowKeyAction.FocusBelow:
                    FocusRow(host, list.RowBelow(row), caret);
                    break;
                case RowKeyAction.ToggleChecked when list is TaskListElementViewModel tasks:
                    saved = tasks.EditAndSaveAsync(() => tasks.ToggleChecked(row));
                    break;
            }

            await saved;
        }
        catch (Exception)
        {
            // The host reports persistence faults through the notification center.
        }
    }

    private static int SafeLineIndex(TextBox box, int caret)
    {
        try
        {
            return box.GetLineIndexFromCharacterIndex(caret);
        }
        catch (ArgumentOutOfRangeException)
        {
            return -1;
        }
    }

    /// <summary>Focuses the row editor of <paramref name="row"/> once its container exists, caret at <paramref name="caret"/>.</summary>
    private static void FocusRow(ItemsControl? host, ListRowViewModel? row, int caret)
    {
        if (host is null || row is null)
        {
            return;
        }

        host.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (host.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container &&
                FindRowEditor(container) is { } editor)
            {
                editor.Focus();
                editor.CaretIndex = Math.Clamp(caret, 0, editor.Text?.Length ?? 0);
            }
        });
    }

    private static TextBox? FindRowEditor(DependencyObject root)
    {
        if (root is TextBox box && GetRowEditing(box))
        {
            return box;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindRowEditor(VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static DependencyObject FindContainer(DependencyObject d)
    {
        DependencyObject current = d;
        while (VisualTreeHelper.GetParent(current) is { } parent)
        {
            if (parent is ItemsPresenter or Panel { IsItemsHost: true })
            {
                return current;
            }

            current = parent;
        }

        return d;
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        DependencyObject? current = VisualTreeHelper.GetParent(d);
        while (current is not null and not T)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        return current as T;
    }

    private static void OnActionsMenuOnClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button)
        {
            return;
        }

        button.Click -= OnActionsMenuButtonClick;
        if (e.NewValue is not null)
        {
            button.Click += OnActionsMenuButtonClick;
        }
    }

    private static void OnActionsMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button || GetActionsMenuOnClick(button) is not { } items)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        ActionMenuBuilder.Populate(menu, items.OfType<ActionDescriptor>().ToList());
        menu.IsOpen = true;
        e.Handled = true;
    }
}
