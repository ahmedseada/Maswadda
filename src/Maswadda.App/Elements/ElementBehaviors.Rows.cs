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
/// between rows, Alt+Up / Alt+Down move the row, Ctrl+Enter ticks a task. Edits are saved at once. What a key does is up to the
/// card (<see cref="IRowKeys"/>); Assumptions, Steps and Phases use it too, and take several pasted lines as rows.</item>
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

    /// <summary>On a list: the item to scroll to when it changes, also one that is not drawn yet.</summary>
    public static readonly DependencyProperty ShownItemProperty = DependencyProperty.RegisterAttached(
        "ShownItem", typeof(object), typeof(ElementBehaviors), new PropertyMetadata(null, OnShownItemChanged));

    public static object? GetShownItem(DependencyObject d) => d.GetValue(ShownItemProperty);

    public static void SetShownItem(DependencyObject d, object? value) => d.SetValue(ShownItemProperty, value);

    private static void OnShownItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ItemsControl host && e.NewValue is { } item)
        {
            ShowLater(DispatcherPriority.Loaded);

            void ShowLater(DispatcherPriority when) => host.Dispatcher.BeginInvoke(when, () =>
            {
                if (!ReferenceEquals(GetShownItem(host), item) || !host.IsLoaded)
                {
                    return;
                }

                if (host is GradualList list && list.IsWaiting(item))
                {
                    ShowLater(DispatcherPriority.Background); // its rows still come, a few at a time
                    return;
                }

                ShowItem(host, item)?.BringIntoView();
            });
        }
    }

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
        DataObject.RemovePastingHandler(box, OnRowPasting);
        if (e.NewValue is true)
        {
            box.PreviewKeyDown += OnRowPreviewKeyDown;
            DataObject.AddPastingHandler(box, OnRowPasting);
        }
    }

    private static async void OnRowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box ||
            box.DataContext is not { } row ||
            ElementChrome.GetOwner(box) is not IRowKeys list)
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

        // Push the text box's pending text into the row before the row model changes.
        List<ItemsControl> hosts = HostsOf(box);
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (list.Edit(action, row, caret) is { } edit)
        {
            e.Handled = true;
            await FinishAsync(hosts, edit);
        }
    }

    private static async void OnRowPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is TextBox { DataContext: { } row } box && ElementChrome.GetOwner(box) is IRowKeys list &&
            e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true) && e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is string text)
        {
            List<ItemsControl> hosts = HostsOf(box);
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (list.Paste(row, box.SelectionStart, box.SelectionLength, text) is { } edit)
            {
                e.CancelCommand();
                await FinishAsync(hosts, edit);
            }
        }
    }

    /// <summary>The cursor moves at once and the save follows: a key typed while the save waits belongs to the new row.</summary>
    private static async Task FinishAsync(List<ItemsControl> hosts, RowEdit edit)
    {
        FocusRow(hosts, edit.Focus, edit.Caret);
        try
        {
            await edit.Saved;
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

    /// <summary>
    /// Focuses the row editor of <paramref name="row"/> once its container exists, caret at <paramref name="caret"/>. A row that is
    /// not drawn because it is out of sight is scrolled to first.
    /// </summary>
    private static void FocusRow(List<ItemsControl> hosts, object? row, int caret)
    {
        if (hosts.Count == 0 || row is null)
        {
            return;
        }

        hosts[0].Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if ((hosts.Select(h => ShowItem(h, row)).FirstOrDefault(c => c is not null)
                 ?? ListsBeside(hosts[^1]).Select(h => ShowItem(h, row)).FirstOrDefault(c => c is not null)) is { } container &&
                FindRowEditor(container) is { } editor)
            {
                editor.Focus();
                editor.CaretIndex = Math.Clamp(caret, 0, editor.Text?.Length ?? 0);
            }
        });
    }

    /// <summary>The container of an item, scrolled to when a virtualizing list has not drawn it; null when it is not in the list.</summary>
    private static FrameworkElement? ShowItem(ItemsControl host, object item)
    {
        (host as StepFlow)?.FillAll();
        (host as GradualList)?.FillUpTo(item);
        int index = 0;
        while (index < host.Items.Count && !ReferenceEquals(host.Items[index], item) && (host.Items[index] as IRowGroup)?.Rows.Contains(item) != true)
        {
            index++;
        }

        if (index == host.Items.Count)
        {
            return null;
        }

        if (host.ItemContainerGenerator.ContainerFromIndex(index) is null && FindChild<VirtualizingPanel>(host) is { } panel)
        {
            panel.BringIndexIntoViewPublic(index);
        }

        host.UpdateLayout();
        var container = host.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        if (container is not null && host.Items[index] is IRowGroup)
        {
            return FindChild<ItemsControl>(container) is { } inner ? ShowItem(inner, item) : null;
        }

        return container;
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

    /// <summary>The card's other lists that follow a shown row, such as the tasks under the phases.</summary>
    private static IEnumerable<ItemsControl> ListsBeside(DependencyObject host)
    {
        DependencyObject? card = host;
        while (card is not null and not ElementChrome)
        {
            card = VisualTreeHelper.GetParent(card);
        }

        return card is null ? [] : Lists(card).Where(l => l != host && l.IsVisible).ToList();

        static IEnumerable<ItemsControl> Lists(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is ItemsControl list && DependencyPropertyHelper.GetValueSource(list, ShownItemProperty).BaseValueSource != BaseValueSource.Default)
                {
                    yield return list;
                    continue;
                }

                foreach (ItemsControl inner in Lists(child))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>The lists the box is in, the nearest first.</summary>
    private static List<ItemsControl> HostsOf(DependencyObject box)
    {
        List<ItemsControl> hosts = [];
        for (DependencyObject? current = VisualTreeHelper.GetParent(box); current is not null and not ElementChrome; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ItemsControl host)
            {
                hosts.Add(host);
            }
        }

        return hosts;
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? FindChild<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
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
