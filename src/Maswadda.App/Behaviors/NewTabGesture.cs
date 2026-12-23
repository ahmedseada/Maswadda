using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.Behaviors;

/// <summary>
/// "Open in a new tab" gestures for anything that opens a pad (sidebar rows, rail buttons, folder flyout rows):
/// Ctrl+click or middle-click runs <c>Command</c> with <c>CommandParameter</c> (or the element's DataContext).
/// Clicks on buttons or text boxes inside the element (its "…" menu, pin, rename box) are left alone.
/// </summary>
public static class NewTabGesture
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(NewTabGesture), new PropertyMetadata(null, OnCommandChanged));

    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.RegisterAttached(
        "CommandParameter", typeof(object), typeof(NewTabGesture), new PropertyMetadata(null));

    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);
    public static object? GetCommandParameter(DependencyObject d) => d.GetValue(CommandParameterProperty);
    public static void SetCommandParameter(DependencyObject d, object? value) => d.SetValue(CommandParameterProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        element.MouseUp -= OnMouseUp;
        if (e.NewValue is ICommand)
        {
            element.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            element.MouseUp += OnMouseUp;
        }
    }

    /// <summary>Ctrl+click: handled on press, so the element's own click (open in the current tab) never runs.</summary>
    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && TryRun(sender, e))
        {
            e.Handled = true;
        }
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && TryRun(sender, e))
        {
            e.Handled = true;
        }
    }

    private static bool TryRun(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || GetCommand(element) is not { } command ||
            VisualTreeQueries.IsInsideInteractiveControl(e.OriginalSource as DependencyObject, element))
        {
            return false;
        }

        object? parameter = GetCommandParameter(element) ?? element.DataContext;
        if (!command.CanExecute(parameter))
        {
            return false;
        }

        command.Execute(parameter);
        return true;
    }
}
