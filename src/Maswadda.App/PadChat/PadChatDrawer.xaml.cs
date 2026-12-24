using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.AskPads;

namespace Maswadda.App.PadChat;

/// <summary>The chat beside the pad. An answer can be dragged onto the canvas.</summary>
public partial class PadChatDrawer : UserControl
{
    private Point? _pressed;

    public PadChatDrawer()
    {
        InitializeComponent();
    }

    private void OnAnswerMouseDown(object sender, MouseButtonEventArgs e) => _pressed = e.GetPosition(this);

    private void OnAnswerMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            return;
        }

        if (_pressed is not { } start || sender is not FrameworkElement { DataContext: PadChatTurn { Text: { } text } turn } source)
        {
            return;
        }

        Vector moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressed = null;
        DragDrop.DoDragDrop(source, new DataObject(AnswerCards.DragFormat, new DraggedAnswer(turn.Question, text)), DragDropEffects.Copy);
    }

    // Follow the text as it grows, unless the user scrolled up.
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && sender is ScrollViewer viewer
            && e.VerticalOffset >= e.ExtentHeight - e.ExtentHeightChange - e.ViewportHeight - 2)
        {
            viewer.ScrollToEnd();
        }
    }
}
