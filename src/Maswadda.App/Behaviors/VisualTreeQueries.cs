using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Maswadda.App.Behaviors;

/// <summary>Small visual-tree lookups shared by the behaviours and the views that use them.</summary>
public static class VisualTreeQueries
{
    /// <summary>The nearest ancestor (or self) of type <typeparamref name="T"/>, walking visual then logical parents.</summary>
    public static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T match)
            {
                return match;
            }

            d = Parent(d);
        }

        return null;
    }

    /// <summary>True for a box that takes typed text. A password box and a terminal are none of the text boxes, but their keys are their own too.</summary>
    public static bool IsTextInput(object? element) => element is TextBoxBase or PasswordBox or Terminal.AnsiTerminalControl;

    /// <summary>True when <paramref name="d"/> sits inside a button or text box below <paramref name="stopAt"/>.</summary>
    public static bool IsInsideInteractiveControl(DependencyObject? d, DependencyObject stopAt)
    {
        while (d is not null && !ReferenceEquals(d, stopAt))
        {
            if (d is ButtonBase or TextBoxBase or PasswordBox)
            {
                return true;
            }

            d = Parent(d);
        }

        return false;
    }

    /// <summary>Logical parent first (so popups and context menus lead back to their owner), else the visual parent.</summary>
    private static DependencyObject? Parent(DependencyObject d) =>
        LogicalTreeHelper.GetParent(d)
        ?? (d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : null);
}
