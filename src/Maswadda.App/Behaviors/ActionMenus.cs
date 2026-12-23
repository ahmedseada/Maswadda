using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Behaviors;

/// <summary>
/// Opens the sidebar and tab-strip menus (pad, folder and section menus, tab menu, "all tabs" list). Their content is a
/// <see cref="SidebarAction"/> list decided in the view model; it is converted to the app's ONE action model
/// (<see cref="SidebarAction.ToDescriptors"/>) and rendered by the shared <see cref="ActionMenuBuilder"/>, so every menu
/// in the app looks and behaves the same.
/// </summary>
public static class ActionMenus
{
    /// <summary>Opens a context menu with <paramref name="actions"/> on <paramref name="target"/>.</summary>
    public static ContextMenu Show(FrameworkElement target, IReadOnlyList<SidebarAction> actions, PlacementMode placement)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        ActionMenuBuilder.Populate(menu, SidebarAction.ToDescriptors(actions));
        menu.IsOpen = true;
        return menu;
    }
}
