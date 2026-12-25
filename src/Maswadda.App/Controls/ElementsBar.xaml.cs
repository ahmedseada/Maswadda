using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Maswadda.App.Controls;

/// <summary>
/// The toolbar that adds elements: one scrolling row of every element (Free), or one button per category that opens its
/// list (Grouped). An open list has the keyboard focus and closes as soon as it loses it.
/// </summary>
public partial class ElementsBar : UserControl
{
    private Popup? _openGroup;

    public ElementsBar() => InitializeComponent();

    /// <summary>Closes the open group and gives the focus back to its button; false when none is open.</summary>
    public bool CloseOpenGroup()
    {
        if (_openGroup is not { IsOpen: true } group)
        {
            return false;
        }

        group.PlacementTarget.Focus();
        group.SetCurrentValue(Popup.IsOpenProperty, false);
        return true;
    }

    private void OnGroupOpened(object? sender, EventArgs e)
    {
        if (_openGroup is { IsOpen: true } other && other != sender)
        {
            other.SetCurrentValue(Popup.IsOpenProperty, false);
        }

        var group = (Popup)sender!;
        _openGroup = group;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => group.Child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }

    private void OnGroupFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue && ((FrameworkElement)sender).Parent is Popup group)
        {
            group.SetCurrentValue(Popup.IsOpenProperty, false);
        }
    }

    // Click comes before the button's command: the list is closed when the card is created.
    private void OnGroupElementClick(object sender, RoutedEventArgs e) => CloseOpenGroup();

    private void OnScrollLeftClick(object sender, RoutedEventArgs e) =>
        Scroller.ScrollToHorizontalOffset(Math.Max(0, Scroller.HorizontalOffset - 180));

    private void OnScrollRightClick(object sender, RoutedEventArgs e) =>
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + 180);

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Scroller.ScrollToHorizontalOffset(Math.Max(0, Scroller.HorizontalOffset - (e.Delta * 0.6)));
        e.Handled = true;
    }
}
