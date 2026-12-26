using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>
/// The parts of a long text (<see cref="Maswadda.Application.Elements.ReaderParts"/>) under each other; only those on screen are
/// made. The wheel moves the whole list: a part would keep it for itself.
/// </summary>
public sealed class ReaderList : ItemsControl
{
    private ScrollViewer? _scroll;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _scroll = GetTemplateChild("Scroll") as ScrollViewer;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (!e.Handled && Keyboard.Modifiers == ModifierKeys.None && _scroll is { ScrollableHeight: > 0 } scroll)
        {
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset - (e.Delta * 0.4));
            e.Handled = true;
        }
    }
}
