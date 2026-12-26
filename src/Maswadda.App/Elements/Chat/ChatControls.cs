using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Maswadda.App.AskPads;
using Maswadda.App.Emoji;

namespace Maswadda.App.Elements;

/// <summary>The box of a <see cref="ChatMessageBox"/>, its DataContext: Enter sends, Shift+Enter starts a new line, @ opens the list of cards.</summary>
public sealed class ChatInputBox : TextBox
{
    private static readonly DependencyPropertyKey HasEmojiKey = DependencyProperty.RegisterReadOnly(
        nameof(HasEmoji), typeof(bool), typeof(ChatInputBox), new PropertyMetadata(false));

    public static readonly DependencyProperty HasEmojiProperty = HasEmojiKey.DependencyProperty;

    private ChatMessageBox? _followed;

    public ChatInputBox()
    {
        Loaded += (_, _) => Follow(Message);
        Unloaded += (_, _) => Follow(null);
        DataContextChanged += (_, _) => Follow(IsLoaded ? Message : null);
    }

    /// <summary>True when the box shows its emoji in colour while the keyboard is elsewhere.</summary>
    public bool HasEmoji => (bool)GetValue(HasEmojiProperty);

    private ChatMessageBox? Message => DataContext as ChatMessageBox;

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        SetValue(HasEmojiKey, EmojiText.IsInColour(Text));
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

    /// <summary>Escape for a window, which sees it before the box: true when it closed the @ list of the box with the keyboard.</summary>
    public static bool CloseList() => Keyboard.FocusedElement is ChatInputBox { Message: { IsListOpen: true } message } && Press(message, Key.Escape, shift: false);

    private void Follow(ChatMessageBox? message)
    {
        if (_followed is not null)
        {
            _followed.Filled -= OnFilled;
        }

        _followed = message;
        if (message is not null)
        {
            message.Filled += OnFilled;
        }
    }

    private void OnFilled() => Focus();

    // While the binding still carries the typed text to the card, the next change follows.
    private void FollowCaret()
    {
        if (Message is { } message && IsKeyboardFocusWithin && message.Text == Text)
        {
            message.CaretMoved(CaretIndex);
        }
    }
}

/// <summary>Behaviours of the views of both chats.</summary>
public static class ChatView
{
    /// <summary>Lets a button be dragged as well: it carries this answer to the pad.</summary>
    public static readonly DependencyProperty DraggedProperty = DependencyProperty.RegisterAttached(
        "Dragged", typeof(DraggedAnswer), typeof(ChatView), new PropertyMetadata(null, OnDraggedChanged));

    /// <summary>Keeps the end of a growing text in view, unless the user scrolled up.</summary>
    public static readonly DependencyProperty FollowsEndProperty = DependencyProperty.RegisterAttached(
        "FollowsEnd", typeof(bool), typeof(ChatView), new PropertyMetadata(false, OnFollowsEndChanged));

    /// <summary>True on a <see cref="FollowsEndProperty"/> view while its end is out of sight.</summary>
    public static readonly DependencyProperty IsAwayProperty = DependencyProperty.RegisterAttached(
        "IsAway", typeof(bool), typeof(ChatView), new PropertyMetadata(false));

    /// <summary>A new message: it comes into sight, and softly when Windows shows animations.</summary>
    public static readonly DependencyProperty IsNewProperty = DependencyProperty.RegisterAttached(
        "IsNew", typeof(bool), typeof(ChatView), new PropertyMetadata(false, OnIsNewChanged));

    private const double Near = 48;

    private static Point? _pressed;

    public static DraggedAnswer? GetDragged(DependencyObject element) => (DraggedAnswer?)element.GetValue(DraggedProperty);

    public static void SetDragged(DependencyObject element, DraggedAnswer? value) => element.SetValue(DraggedProperty, value);

    public static bool GetFollowsEnd(DependencyObject element) => (bool)element.GetValue(FollowsEndProperty);

    public static void SetFollowsEnd(DependencyObject element, bool value) => element.SetValue(FollowsEndProperty, value);

    public static bool GetIsAway(DependencyObject element) => (bool)element.GetValue(IsAwayProperty);

    public static void SetIsAway(DependencyObject element, bool value) => element.SetValue(IsAwayProperty, value);

    public static bool GetIsNew(DependencyObject element) => (bool)element.GetValue(IsNewProperty);

    public static void SetIsNew(DependencyObject element, bool value) => element.SetValue(IsNewProperty, value);

    private static void OnIsNewChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || d is not FrameworkElement element)
        {
            return;
        }

        if (element.IsLoaded)
        {
            Enter(element);
            return;
        }

        element.Loaded += OnLoaded;

        static void OnLoaded(object sender, RoutedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            element.Loaded -= OnLoaded;
            Enter(element);
        }
    }

    private static void Enter(FrameworkElement element)
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { FillBehavior = FillBehavior.Stop });
        }

        for (DependencyObject? above = VisualTreeHelper.GetParent(element); above is not null; above = VisualTreeHelper.GetParent(above))
        {
            if (above is ScrollViewer viewer && GetFollowsEnd(viewer))
            {
                viewer.ScrollToEnd();
                return;
            }
        }
    }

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
        if (sender is not ScrollViewer viewer || e.OriginalSource != sender)
        {
            return;
        }

        // The end was in sight before the text grew or the view got smaller.
        if ((e.ExtentHeightChange > 0 || e.ViewportHeightChange < 0)
            && e.VerticalOffset >= e.ExtentHeight - e.ExtentHeightChange - (e.ViewportHeight - e.ViewportHeightChange) - 2)
        {
            viewer.ScrollToEnd();
            SetIsAway(viewer, false);
            return;
        }

        SetIsAway(viewer, e.ExtentHeight - e.ViewportHeight - e.VerticalOffset > Near);
    }
}
