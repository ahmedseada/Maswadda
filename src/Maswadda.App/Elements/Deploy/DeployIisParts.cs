using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;

namespace Maswadda.App.Elements;

/// <summary>
/// The list of websites and pools. Click, Ctrl, Shift and Ctrl+A choose lines, Enter opens one, Delete asks to delete the chosen ones.
/// </summary>
public sealed class DeployIisList : ListBox
{
    private DeployIisView? _view;

    static DeployIisList()
    {
        // The window's own shortcuts see a key first: there Delete removes the card and Ctrl+A selects every card. This comes before them.
        EventManager.RegisterClassHandler(typeof(Window), PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (Keyboard.FocusedElement is DependencyObject focused && !VisualTreeQueries.IsTextInput(Keyboard.FocusedElement)
                && VisualTreeQueries.FindAncestor<DeployIisList>(focused) is { } list && list.TakesKey(e.Key, Keyboard.FocusedElement is ListBoxItem, e.IsRepeat))
            {
                e.Handled = true;
            }
        }));
    }

    public DeployIisList()
    {
        SelectionMode = SelectionMode.Extended;
        DataContextChanged += (_, _) => Take(IsLoaded ? DataContext as DeployIisView : null);
        Loaded += (_, _) => Take(DataContext as DeployIisView);
        Unloaded += (_, _) => Take(null);
    }

    /// <summary>What a key does here; false leaves it to the window.</summary>
    /// <param name="isOnLine">The line has the keyboard, not a button in it.</param>
    internal bool TakesKey(Key key, bool isOnLine, bool isRepeat)
    {
        switch (key, Keyboard.Modifiers)
        {
            case (Key.A, ModifierKeys.Control):
                SelectAll();
                return true;
            case (Key.Escape, ModifierKeys.None) when SelectedItems.Count > 0:
                UnselectAll();
                return true;
            case (Key.Delete, ModifierKeys.None):
                if (!isRepeat)
                {
                    _view?.DeleteSelected();
                }

                return true;
            case (Key.Enter, ModifierKeys.None) when isOnLine && Keyboard.FocusedElement is ListBoxItem { DataContext: DeployIisRow row }:
                _view?.Expand(row);
                return true;
            default:
                return false;
        }
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        _view?.Select(SelectedItems.OfType<DeployIisRow>());
    }

    /// <summary>The menu key on a line; the mouse asks the line itself.</summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        base.OnContextMenuOpening(e);
        if (!e.Handled && e.OriginalSource is ListBoxItem { DataContext: DeployIisRow row } line)
        {
            e.Handled = DeployMenuButton.Show(row, line);
        }
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source && VisualTreeQueries.FindAncestor<DeployRowPanel>(source)?.DataContext is DeployIisRow { CanExpand: true } row
            && VisualTreeQueries.FindAncestor<ButtonBase>(source) is null)
        {
            _view?.Expand(row);
            e.Handled = true;
        }
    }

    private void Take(DeployIisView? view)
    {
        if (ReferenceEquals(_view, view))
        {
            return;
        }

        if (_view is not null)
        {
            _view.Revealed -= Reveal;
        }

        _view = view;
        if (view is not null)
        {
            view.Revealed += Reveal;
            view.Select(SelectedItems.OfType<DeployIisRow>());
            if (view.Wanted is { } row)
            {
                view.Wanted = null;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Reveal(row));
            }
        }
    }

    private void Reveal(DeployIisRow row)
    {
        SelectedItem = row;
        ScrollIntoView(row);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            ScrollIntoView(row);
            (ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
        });
    }
}

/// <summary>"…": opens the menu of its line, the one that a right-click opens too.</summary>
public sealed class DeployMenuButton : Button
{
    protected override void OnClick()
    {
        base.OnClick();
        if (DataContext is IDeployMenu row)
        {
            Show(row, this);
        }
    }

    /// <returns>False when there is nothing in it.</returns>
    internal static bool Show(IDeployMenu row, UIElement under) => Show(row.BuildMenu(), under);

    internal static bool Show(IReadOnlyList<ActionDescriptor> actions, UIElement under, PlacementMode placement = PlacementMode.Bottom)
    {
        if (actions.Count == 0)
        {
            return false;
        }

        var menu = new ContextMenu { PlacementTarget = under, Placement = placement };
        ActionMenuBuilder.Populate(menu, actions);
        VisualTreeQueries.FindAncestor<DeployAppList>(under)?.HoldWhile(menu);
        menu.IsOpen = true;
        return true;
    }
}

/// <summary>The tick above a column. With some of them ticked, a click ticks all.</summary>
public sealed class DeployAllBox : CheckBox
{
    public DeployAllBox() => SetResourceReference(StyleProperty, typeof(CheckBox));

    protected override void OnToggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
}

/// <summary>A button for one action; an action with more under it opens them as a menu.</summary>
public sealed class DeployActionButton : Button
{
    protected override void OnClick()
    {
        base.OnClick();
        if (DataContext is ActionDescriptor { HasChildren: true } action)
        {
            DeployMenuButton.Show(action.ResolveChildren(), this);
        }
    }
}
