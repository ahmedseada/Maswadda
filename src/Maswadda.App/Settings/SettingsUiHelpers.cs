using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Maswadda.App.Settings;

/// <summary>
/// Attached behaviour for setting text boxes: typing only edits the text; <c>CommitCommand</c> runs on Enter and when
/// the box loses focus, so values are validated once, on commit, never per keystroke.
/// </summary>
public static class TextBoxCommit
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command",
        typeof(ICommand),
        typeof(TextBoxCommit),
        new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject element) => (ICommand?)element.GetValue(CommandProperty);

    public static void SetCommand(DependencyObject element, ICommand? value) => element.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.LostKeyboardFocus -= OnLostKeyboardFocus;
        box.KeyDown -= OnKeyDown;
        if (e.NewValue is ICommand)
        {
            box.LostKeyboardFocus += OnLostKeyboardFocus;
            box.KeyDown += OnKeyDown;
        }
    }

    private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(sender as TextBox);

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
        {
            Commit(sender as TextBox);
            if (sender is TextBox box)
            {
                box.SelectAll();
            }

            e.Handled = true;
        }
    }

    private static void Commit(TextBox? box)
    {
        if (box is null)
        {
            return;
        }

        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        ICommand? command = GetCommand(box);
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}

/// <summary>Looks up an application resource by key (for example an icon geometry named by a view model).</summary>
public sealed class ResourceKeyToResourceConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && System.Windows.Application.Current?.TryFindResource(key) is { } resource
            ? resource
            : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Negates a boolean (used to make a popup's toggle ignore clicks while the popup is open).</summary>
public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}
