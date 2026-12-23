using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Behaviors;

/// <summary>
/// Renders view-model menu descriptions (<see cref="SidebarAction"/>) into WPF context menus. Shared by the sidebar
/// (pad, folder and section menus) and the tab strip (tab menu, "all tabs" list), so menu content is decided and tested
/// in the view model and every menu looks and behaves the same.
/// </summary>
/// <remarks>WAVE2-MERGE: switch to agent F's shared action descriptor once it lands.</remarks>
public static class ActionMenus
{
    /// <summary>Opens a context menu with <paramref name="actions"/> on <paramref name="target"/>.</summary>
    public static ContextMenu Show(FrameworkElement target, IReadOnlyList<SidebarAction> actions, PlacementMode placement)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        foreach (Control item in BuildItems(actions))
        {
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
        return menu;
    }

    public static IEnumerable<Control> BuildItems(IReadOnlyList<SidebarAction> actions) =>
        actions.Select(action => action.IsSeparator ? new Separator() : (Control)BuildItem(action));

    private static MenuItem BuildItem(SidebarAction action)
    {
        var item = new MenuItem
        {
            Header = action.Label.Replace("_", "__", StringComparison.Ordinal), // pad names may contain "_" (not an access key)
            InputGestureText = action.Gesture ?? string.Empty,
            IsEnabled = action.IsEnabled,
            IsChecked = action.IsChecked
        };

        if (action.Children is { Count: > 0 } children)
        {
            foreach (Control child in BuildItems(children))
            {
                item.Items.Add(child);
            }
        }
        else
        {
            item.Command = action.Command;
            item.CommandParameter = action.Parameter;
        }

        return item;
    }
}
