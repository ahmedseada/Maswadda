using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>
/// The drag handle in front of a list row: the source of the shared <see cref="Behaviors.DragReorder"/> behaviour.
/// It is a <see cref="Thumb"/> so the canvas treats it as an interactive part of the card (pressing it never starts a
/// card drag), but it does not capture the mouse, so DragReorder can start the row drag.
/// </summary>
public sealed class RowGrip : Thumb
{
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        // No capture and no DragDelta: DragReorder (a preview handler on this element) does the dragging.
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => e.Handled = true;
}
