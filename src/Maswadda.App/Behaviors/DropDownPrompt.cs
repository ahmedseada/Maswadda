using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Maswadda.App.Behaviors;

/// <summary>
/// For a dropdown that does something with the pick instead of keeping it, such as "Templates…": the shared ComboBox style
/// shows <see cref="TextProperty"/> in the closed box, and the box forgets each pick, so the same one can be picked again.
/// Because every pick acts at once, a closed box opens for the keys that would otherwise pick, and the wheel passes it by.
/// </summary>
public static class DropDownPrompt
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text",
        typeof(string),
        typeof(DropDownPrompt),
        new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox box || (e.OldValue is null) == (e.NewValue is null))
        {
            return;
        }

        box.SelectionChanged -= OnPicked;
        box.PreviewKeyDown -= OnKeyDown;
        box.PreviewTextInput -= OnTextInput;
        box.PreviewMouseWheel -= OnWheel;
        if (e.NewValue is not null)
        {
            box.SelectionChanged += OnPicked;
            box.PreviewKeyDown += OnKeyDown;
            box.PreviewTextInput += OnTextInput;
            box.PreviewMouseWheel += OnWheel;
        }
    }

    private static void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        var box = (ComboBox)sender;
        if (e.OriginalSource == box && box.SelectedIndex >= 0)
        {
            // Later: the box is still busy with this pick.
            box.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () => box.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, -1));
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        var box = (ComboBox)sender;
        if (!box.IsDropDownOpen && Keyboard.Modifiers == ModifierKeys.None && Opens(e.Key))
        {
            box.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    /// <summary>The keys that pick straight from a closed box, or open it.</summary>
    public static bool Opens(Key key) => key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space or Key.Enter;

    private static void OnTextInput(object sender, TextCompositionEventArgs e)
    {
        var box = (ComboBox)sender;
        if (!box.IsDropDownOpen)
        {
            box.IsDropDownOpen = true;
            e.Handled = true;
        }
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var box = (ComboBox)sender;
        if (!box.IsDropDownOpen && box.Parent is UIElement parent)
        {
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = box });
        }
    }
}
