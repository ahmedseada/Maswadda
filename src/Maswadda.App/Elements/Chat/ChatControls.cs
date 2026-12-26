using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.AskPads;

namespace Maswadda.App.Elements;

/// <summary>The box of a <see cref="ChatMessageBox"/>, its DataContext: Enter sends, Shift+Enter starts a new line, @ opens the list of cards.</summary>
public sealed class ChatInputBox : TextBox
{
    private ChatMessageBox? Message => DataContext as ChatMessageBox;

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (Message?.TakeCaret() is { } caret)
        {
            CaretIndex = caret;
        }

        FollowCaret();
    }

    protected override void OnSelectionChanged(RoutedEventArgs e)
    {
        base.OnSelectionChanged(e);
        FollowCaret();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && Message is { } message)
        {
            e.Handled = Press(message, e.Key, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }
    }

    /// <summary>True when the key was for the chat and not for the text.</summary>
    public static bool Press(ChatMessageBox message, Key key, bool shift)
    {
        ArgumentNullException.ThrowIfNull(message);
        switch (key)
        {
            case Key.Down or Key.Up when message.IsChoosing:
                message.MoveChoice(key == Key.Down ? 1 : -1);
                return true;
            case Key.Enter or Key.Tab when message.IsChoosing && !shift:
                message.PickCurrent();
                return true;
            case Key.Escape when message.IsListOpen:
                message.Dismiss();
                return true;
            case Key.Enter when !shift:
                message.SendCommand.Execute(null);
                return true;
            default:
                return false;
        }
    }

    // While the binding still carries the typed text to the card, the next change follows.
    private void FollowCaret()
    {
        if (Message is { } message && IsKeyboardFocusWithin && message.Text == Text)
        {
            message.CaretMoved(CaretIndex);
        }
    }
}

/// <summary>Behaviours of the Chat card's view.</summary>
public static class ChatView
{
    /// <summary>Lets a button be dragged as well: it carries this answer to the pad.</summary>
    public static readonly DependencyProperty DraggedProperty = DependencyProperty.RegisterAttached(
        "Dragged", typeof(DraggedAnswer), typeof(ChatView), new PropertyMetadata(null, OnDraggedChanged));

    /// <summary>Keeps the end of a growing text in view, unless the user scrolled up.</summary>
    public static readonly DependencyProperty FollowsEndProperty = DependencyProperty.RegisterAttached(
        "FollowsEnd", typeof(bool), typeof(ChatView), new PropertyMetadata(false, OnFollowsEndChanged));

    private static Point? _pressed;

    public static DraggedAnswer? GetDragged(DependencyObject element) => (DraggedAnswer?)element.GetValue(DraggedProperty);

    public static void SetDragged(DependencyObject element, DraggedAnswer? value) => element.SetValue(DraggedProperty, value);

    public static bool GetFollowsEnd(DependencyObject element) => (bool)element.GetValue(FollowsEndProperty);

    public static void SetFollowsEnd(DependencyObject element, bool value) => element.SetValue(FollowsEndProperty, value);

    private static void OnDraggedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.PreviewMouseLeftButtonDown -= OnPress;
        element.PreviewMouseMove -= OnMove;
        if (e.NewValue is not null)
        {
            element.PreviewMouseLeftButtonDown += OnPress;
            element.PreviewMouseMove += OnMove;
        }
    }

    private static void OnPress(object sender, MouseButtonEventArgs e) => _pressed = e.GetPosition((IInputElement)sender);

    private static void OnMove(object sender, MouseEventArgs e)
    {
        var element = (UIElement)sender;
        if (e.LeftButton != MouseButtonState.Pressed || _pressed is not { } start || GetDragged(element) is not { } answer)
        {
            _pressed = null;
            return;
        }

        Vector moved = e.GetPosition(element) - start;
        if (Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance)
        {
            _pressed = null;
            element.ReleaseMouseCapture(); // a pressed button holds the mouse
            DragDrop.DoDragDrop(element, new DataObject(AnswerCards.DragFormat, answer), DragDropEffects.Copy);
        }
    }

    private static void OnFollowsEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer viewer)
        {
            viewer.ScrollChanged -= OnScrollChanged;
            if (e.NewValue is true)
            {
                viewer.ScrollChanged += OnScrollChanged;
            }
        }
    }

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && sender is ScrollViewer viewer && e.OriginalSource == sender
            && e.VerticalOffset >= e.ExtentHeight - e.ExtentHeightChange - e.ViewportHeight - 2)
        {
            viewer.ScrollToEnd();
        }
    }
}
