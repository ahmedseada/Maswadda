using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>What the Code card's language list and editor do beyond the shared behaviours.</summary>
public static class CodeBehaviors
{
    /// <summary>
    /// On a dropdown that can also be typed in: runs the command with its text when one is picked, on Enter, and when the box is
    /// left, but not for every letter. Bind its text one way; afterwards, and on Escape, it shows that value again.
    /// </summary>
    public static readonly DependencyProperty ChooseCommandProperty = DependencyProperty.RegisterAttached(
        "ChooseCommand", typeof(ICommand), typeof(CodeBehaviors), new PropertyMetadata(null, OnChooseCommandChanged));

    /// <summary>On the code editor: tells the card that the keyboard is in it, so that Markdown stays source meanwhile.</summary>
    public static readonly DependencyProperty TellsFocusProperty = DependencyProperty.RegisterAttached(
        "TellsFocus", typeof(bool), typeof(CodeBehaviors), new PropertyMetadata(false, OnTellsFocusChanged));

    /// <summary>Takes the keyboard when it turns true, only in the popup: the card on the pad below shows the same value.</summary>
    public static readonly DependencyProperty FocusInPopupProperty = DependencyProperty.RegisterAttached(
        "FocusInPopup", typeof(bool), typeof(CodeBehaviors), new PropertyMetadata(false, OnFocusInPopupChanged));

    public static bool GetFocusInPopup(DependencyObject d) => (bool)d.GetValue(FocusInPopupProperty);

    public static void SetFocusInPopup(DependencyObject d, bool value) => d.SetValue(FocusInPopupProperty, value);

    public static ICommand? GetChooseCommand(DependencyObject d) => (ICommand?)d.GetValue(ChooseCommandProperty);

    public static void SetChooseCommand(DependencyObject d, ICommand? value) => d.SetValue(ChooseCommandProperty, value);

    public static bool GetTellsFocus(DependencyObject d) => (bool)d.GetValue(TellsFocusProperty);

    public static void SetTellsFocus(DependencyObject d, bool value) => d.SetValue(TellsFocusProperty, value);

    private static void OnChooseCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox box)
        {
            return;
        }

        box.DropDownOpened -= OnOpened;
        box.DropDownClosed -= OnClosed;
        box.LostKeyboardFocus -= OnLeft;
        box.PreviewKeyDown -= OnKeyDown;
        box.PreviewMouseWheel -= OnWheel;
        if (e.NewValue is not null)
        {
            box.DropDownOpened += OnOpened;
            box.DropDownClosed += OnClosed;
            box.LostKeyboardFocus += OnLeft;
            box.PreviewKeyDown += OnKeyDown;
            box.PreviewMouseWheel += OnWheel;
        }
    }

    // The text may be another one than was picked last. Without this, picking that one again would change nothing.
    private static void OnOpened(object? sender, EventArgs e)
    {
        var box = (ComboBox)sender!;
        string text = box.Text;
        box.SelectedItem = box.Items.OfType<string>().FirstOrDefault(i => i == text);
        box.SetCurrentValue(ComboBox.TextProperty, text);
    }

    private static void OnClosed(object? sender, EventArgs e) => Choose((ComboBox)sender!);

    private static void OnLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (ComboBox)sender;
        if (!box.IsKeyboardFocusWithin && !box.IsDropDownOpen)
        {
            Choose(box);
        }
    }

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        var box = (ComboBox)sender;
        if (box.IsDropDownOpen)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            Choose(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ShowValue(box);
        }
    }

    // The wheel would pick another language from the closed list.
    private static void OnWheel(object sender, MouseWheelEventArgs e) => e.Handled = !((ComboBox)sender).IsDropDownOpen;

    private static void Choose(ComboBox box)
    {
        GetChooseCommand(box)?.Execute(box.Text);
        ShowValue(box);
    }

    private static void ShowValue(ComboBox box) => box.GetBindingExpression(ComboBox.TextProperty)?.UpdateTarget();

    private static void OnFocusInPopupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && d is TextBox { IsKeyboardFocusWithin: false } box && ElementChrome.GetIsPreview(box))
        {
            box.Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Loaded); // it shows only after this change
        }
    }

    private static void OnTellsFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.GotKeyboardFocus -= OnGotFocus;
        if (e.NewValue is true)
        {
            element.GotKeyboardFocus += OnGotFocus;
        }
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var editor = (UIElement)sender;
        (ElementChrome.GetOwner(editor) as CodeElementViewModel)?.OnEditorFocused(ElementChrome.GetIsPreview(editor));
    }
}
