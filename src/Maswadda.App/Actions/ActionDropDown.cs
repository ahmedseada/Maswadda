using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Maswadda.App.Controls;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Actions;

/// <summary>
/// Turns a button into a "▾" dropdown for an <see cref="ActionDescriptor"/> with children: a click opens its children
/// (built now, so checks are current) as a menu below the button, rendered by <see cref="ActionMenuBuilder"/>.
/// Colour pickers open as a small panel instead: a menu cannot hold them. Used by the card popover and toolbars.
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
        IReadOnlyList<ActionDescriptor> children = action.ResolveChildren();
        if (children.Count > 0 && children.All(c => c.Presentation == ActionPresentation.ColorPicker))
        {
            BuildColourPanel(button, children).IsOpen = true;
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        ActionMenuBuilder.Populate(menu, children);
        menu.IsOpen = true;
    }

    /// <summary>One row per colour: its name and its picker. Choosing a colour closes the panel.</summary>
    internal static Popup BuildColourPanel(UIElement target, IReadOnlyList<ActionDescriptor> colours)
    {
        var popup = new Popup { PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var rows = new StackPanel();
        foreach (ActionDescriptor colour in colours)
        {
            var picker = new ColorPickerButton
            {
                Label = colour.Label,
                SelectedColorHex = colour.Value as string,
                Margin = new Thickness(14, 0, 0, 0),
                ApplyCommand = new RelayCommand(
                    hex =>
                    {
                        colour.Command?.Execute(hex);
                        popup.IsOpen = false;
                    },
                    hex => colour.Command?.CanExecute(hex) == true)
            };
            AutomationProperties.SetName(picker, colour.Label);
            DockPanel.SetDock(picker, Dock.Right);
            var name = new TextBlock { Text = colour.Label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            rows.Children.Add(new DockPanel { Margin = new Thickness(0, 2, 0, 2), Children = { picker, name } });
        }

        var panel = new Border { Child = rows, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        panel.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        popup.Child = panel;
        return popup;
    }
}
