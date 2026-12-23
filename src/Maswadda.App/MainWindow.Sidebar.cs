using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;

namespace Maswadda.App;

/// <summary>
/// Pads sidebar view glue: click to open, right-click and "⋯" menus (content comes from the view model),
/// sidebar keys (F2, Del, Enter, Alt+↑/↓, ↑/↓), Escape cancels any inline rename (pads, folders, card titles),
/// and pad history (Alt+←/→ and the mouse Back/Forward buttons). Drag and drop and inline rename themselves are the
/// shared <see cref="DragReorder"/> and <see cref="InlineRename"/> behaviours.
/// </summary>
public partial class MainWindow
{
    private FrameworkElement? _pressedPadRow;

    private void InitializePadSidebar()
    {
        PreviewMouseDown += OnWindowPreviewMouseDownForHistory;
        DragReorder.DragStarted += OnSidebarDragStarted;
        DragReorder.DragEnded += OnSidebarDragEnded;
        Closed += (_, _) =>
        {
            DragReorder.DragStarted -= OnSidebarDragStarted;
            DragReorder.DragEnded -= OnSidebarDragEnded;
        };
    }

    /// <summary>While a pad is dragged, the (possibly empty) Pinned pads section shows so it can be dropped on.</summary>
    private void OnSidebarDragStarted(object? sender, EventArgs e) =>
        _viewModel.IsSidebarDragActive = sender is FrameworkElement { DataContext: PadRowViewModel };

    private void OnSidebarDragEnded(object? sender, EventArgs e) => _viewModel.IsSidebarDragActive = false;

    /// <summary>Choosing a pad in a rail folder flyout opens it (via the command) and closes the flyout.</summary>
    private void OnRailFlyoutItemClick(object sender, RoutedEventArgs e)
    {
        if (VisualTreeQueries.FindAncestor<Popup>(sender as DependencyObject) is { } flyout)
        {
            flyout.IsOpen = false;
        }
    }

    private void OnWindowPreviewMouseDownForHistory(object sender, MouseButtonEventArgs e)
    {
        ICommand? command = e.ChangedButton switch
        {
            MouseButton.XButton1 => _viewModel.NavigateBackBoardCommand,
            MouseButton.XButton2 => _viewModel.NavigateForwardBoardCommand,
            _ => null
        };

        if (command is not null)
        {
            RunCommand(command, null);
            e.Handled = true;
        }
    }

    /// <summary>Called first from the window's PreviewKeyDown. Returns true when the key was handled here.</summary>
    private bool TryHandlePadKeys(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // The window sees keys before the rename box does, so Escape is routed to the shared rename behaviour here.
        if (key == Key.Escape && InlineRename.TryCompleteFocused(commit: false))
        {
            e.Handled = true;
            return true;
        }

        if (Keyboard.FocusedElement is TextBoxBase)
        {
            return false;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
        {
            RunCommand(key == Key.Left ? _viewModel.NavigateBackBoardCommand : _viewModel.NavigateForwardBoardCommand, null);
            e.Handled = true;
            return true;
        }

        if (!PadSidebar.IsKeyboardFocusWithin || Keyboard.FocusedElement is not FrameworkElement focused)
        {
            return false;
        }

        object? context = focused.DataContext;
        if (context is PadRowViewModel or BoardFolderViewModel && modifiers == ModifierKeys.None && key is Key.Up or Key.Down)
        {
            focused.MoveFocus(new TraversalRequest(key == Key.Up ? FocusNavigationDirection.Up : FocusNavigationDirection.Down));
            e.Handled = true;
            return true;
        }

        ICommand? command = (context, key, modifiers) switch
        {
            (PadRowViewModel, Key.F2, ModifierKeys.None) => _viewModel.StartRenameBoardCommand,
            (PadRowViewModel, Key.Delete, ModifierKeys.None) => _viewModel.DeleteBoardCommand,
            (PadRowViewModel, Key.Enter, ModifierKeys.None) => _viewModel.OpenBoardCommand,
            (PadRowViewModel, Key.Up, ModifierKeys.Alt) => _viewModel.MoveBoardUpCommand,
            (PadRowViewModel, Key.Down, ModifierKeys.Alt) => _viewModel.MoveBoardDownCommand,
            (BoardFolderViewModel, Key.F2, ModifierKeys.None) => _viewModel.StartRenameFolderCommand,
            (BoardFolderViewModel, Key.Delete, ModifierKeys.None) => _viewModel.DeleteFolderCommand,
            (BoardFolderViewModel, Key.Enter or Key.Space, ModifierKeys.None) => _viewModel.ToggleFolderCollapsedCommand,
            (BoardFolderViewModel, Key.Up, ModifierKeys.Alt) => _viewModel.MoveFolderUpCommand,
            (BoardFolderViewModel, Key.Down, ModifierKeys.Alt) => _viewModel.MoveFolderDownCommand,
            _ => null
        };

        if (command is null)
        {
            return false;
        }

        RunCommand(command, context);
        e.Handled = true;
        return true;
    }

    /// <summary>Pad rows and folder headers take keyboard focus on click, so F2 / Del / Alt+↑↓ act on them.</summary>
    private void OnSidebarItemMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement item || VisualTreeQueries.IsInsideInteractiveControl(e.OriginalSource as DependencyObject, item))
        {
            return;
        }

        item.Focus();
        _pressedPadRow = item.DataContext is PadRowViewModel ? item : null;
    }

    /// <summary>A click (press and release on the same row, without dragging) opens the pad.</summary>
    private void OnPadRowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool pressedHere = ReferenceEquals(_pressedPadRow, sender);
        _pressedPadRow = null;
        if (!pressedHere || DragReorder.IsDragging || sender is not FrameworkElement { DataContext: PadRowViewModel row } item ||
            row.IsRenaming || VisualTreeQueries.IsInsideInteractiveControl(e.OriginalSource as DependencyObject, item))
        {
            return;
        }

        RunCommand(_viewModel.OpenBoardCommand, row);
    }

    private void OnSidebarContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement item && ShowSidebarMenu(item, PlacementMode.MousePoint))
        {
            e.Handled = true;
        }
    }

    private void OnSidebarMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button && ShowSidebarMenu(button, PlacementMode.Bottom))
        {
            e.Handled = true;
        }
    }

    private bool ShowSidebarMenu(FrameworkElement source, PlacementMode placement)
    {
        IReadOnlyList<SidebarAction>? actions = source.DataContext switch
        {
            PadRowViewModel row => _viewModel.GetPadMenu(row),
            BoardFolderViewModel folder => _viewModel.GetFolderMenu(folder),
            SidebarGroupViewModel group => _viewModel.GetGroupMenu(group),
            _ => null
        };

        if (actions is null)
        {
            return false;
        }

        var menu = new ContextMenu { PlacementTarget = source, Placement = placement };
        foreach (Control item in BuildMenuItems(actions))
        {
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
        return true;
    }

    private static IEnumerable<Control> BuildMenuItems(IReadOnlyList<SidebarAction> actions) =>
        actions.Select(action => action.IsSeparator ? new Separator() : (Control)BuildMenuItem(action));

    private static MenuItem BuildMenuItem(SidebarAction action)
    {
        var item = new MenuItem
        {
            Header = action.Label,
            InputGestureText = action.Gesture ?? string.Empty,
            IsEnabled = action.IsEnabled,
            IsChecked = action.IsChecked
        };

        if (action.Children is { Count: > 0 } children)
        {
            foreach (Control child in BuildMenuItems(children))
            {
                item.Items.Add(child);
            }
        }
        else
        {
            item.Command = action.Command;
            item.CommandParameter = action.Parameter;
        }

        return item;
    }

    private static void RunCommand(ICommand command, object? parameter)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }
}
