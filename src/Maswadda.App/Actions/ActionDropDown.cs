using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Maswadda.App.Actions;

/// <summary>
/// Turns a button into a "▾" dropdown for an <see cref="ActionDescriptor"/> with children: a click opens its children
/// (built now, so checks are current) as a menu below the button, rendered by <see cref="ActionMenuBuilder"/>.
/// Used by the card popover and toolbars.
/// </summary>
public static class ActionDropDown
{
    public static readonly DependencyProperty ActionProperty = DependencyProperty.RegisterAttached(
        "Action",
        typeof(ActionDescriptor),
        typeof(ActionDropDown),
        new PropertyMetadata(null, OnActionChanged));

    public static ActionDescriptor? GetAction(DependencyObject element) => (ActionDescriptor?)element.GetValue(ActionProperty);

    public static void SetAction(DependencyObject element, ActionDescriptor? value) => element.SetValue(ActionProperty, value);

    private static void OnActionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button)
        {
            return;
        }

        button.Click -= OnClick;
        if (e.NewValue is ActionDescriptor)
        {
            button.Click += OnClick;
        }
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || GetAction(button) is not { } action)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        ActionMenuBuilder.Populate(menu, action.ResolveChildren());
        menu.IsOpen = true;
    }
}
