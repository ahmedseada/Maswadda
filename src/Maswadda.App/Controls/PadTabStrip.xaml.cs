using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>
/// View glue of the open-pad tab strip: click to switch, × / middle-click to close, right-click menu and "▾" list
/// (content from <see cref="MainViewModel.GetTabMenu"/> / <see cref="MainViewModel.GetOpenTabsMenu"/>), wheel scrolling,
/// and keeping the active tab scrolled into view. Reordering is the shared <see cref="DragReorder"/> behaviour.
/// </summary>
public partial class PadTabStrip : UserControl
{
    private MainViewModel? _viewModel;

    public PadTabStrip()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = e.NewValue as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveOpenPad))
        {
            BringActiveTabIntoView();
        }
    }

    private void BringActiveTabIntoView() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_viewModel?.ActiveOpenPad is { } active &&
                TabsList.ItemContainerGenerator.ContainerFromItem(active) is FrameworkElement container)
            {
                container.BringIntoView();
            }
        });

    private void OnTabMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OpenPadViewModel tab } element &&
            !VisualTreeQueries.IsInsideInteractiveControl(e.OriginalSource as DependencyObject, element))
        {
            Run(_viewModel?.ActivateTabCommand, tab);
        }
    }

    private void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: OpenPadViewModel tab })
        {
            Run(_viewModel?.CloseTabCommand, tab);
            e.Handled = true;
        }
    }

    private void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OpenPadViewModel tab })
        {
            Run(_viewModel?.CloseTabCommand, tab);
            e.Handled = true;
        }
    }

    private void OnTabContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_viewModel is not null && sender is FrameworkElement { DataContext: OpenPadViewModel tab } element)
        {
            ActionMenus.Show(element, _viewModel.GetTabMenu(tab), PlacementMode.MousePoint);
            e.Handled = true;
        }
    }

    private void OnAllTabsClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            ActionMenus.Show(AllTabsButton, _viewModel.GetOpenTabsMenu(), PlacementMode.Bottom);
        }
    }

    private void OnTabScrollerMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(Math.Max(0, TabScroller.HorizontalOffset - e.Delta));
        e.Handled = true;
    }

    private static void Run(ICommand? command, object? parameter)
    {
        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
        }
    }
}
