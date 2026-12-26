using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Maswadda.App.Emoji;

namespace Maswadda.App.Actions;

/// <summary>
/// Renders <see cref="ActionDescriptor"/> lists into WPF menus: a separator between groups, submenus for
/// children, check marks, shortcuts, icons and the danger colour. Shared by every context menu and dropdown.
/// </summary>
public static class ActionMenuBuilder
{
    /// <summary>Replaces the items of <paramref name="menu"/> with the given actions.</summary>
    public static void Populate(ItemsControl menu, IReadOnlyList<ActionDescriptor> actions)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(actions);
        menu.Items.Clear();
        foreach (object item in BuildItems(actions, menu))
        {
            menu.Items.Add(item);
        }
    }

    /// <summary>Menu items (and separators) for the given actions.</summary>
    public static IReadOnlyList<object> BuildItems(IReadOnlyList<ActionDescriptor> actions, FrameworkElement? resourceScope = null)
    {
        var items = new List<object>(actions.Count + 4);
        string? previousGroup = null;
        foreach (ActionDescriptor action in actions)
        {
            if (previousGroup is not null && !string.Equals(previousGroup, action.Group, StringComparison.Ordinal))
            {
                items.Add(new Separator());
            }

            previousGroup = action.Group;
            items.Add(BuildMenuItem(action, resourceScope));
        }

        return items;
    }

    public static MenuItem BuildMenuItem(ActionDescriptor action, FrameworkElement? resourceScope = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        var item = new MenuItem
        {
            Header = EmojiRules.HasEmoji(action.Label)
                ? new TextBlock(EmojiText.ToInline(action.Label))
                : action.Label.Replace("_", "__", StringComparison.Ordinal), // pad and card names may contain "_"
            IsEnabled = action.IsEnabled,
            InputGestureText = action.Shortcut ?? string.Empty,
            ToolTip = action.ToolTip,
            Tag = action.Id
        };

        if (item.Header is TextBlock)
        {
            AutomationProperties.SetName(item, action.Label);
        }

        // A disabled action explains why (e.g. an AI feature that cannot run on this machine).
        ToolTipService.SetShowOnDisabled(item, true);

        if (action.IsChecked.HasValue)
        {
            // Sticky options toggle in place and leave their submenu open; other checks just show the state.
            item.IsCheckable = action.KeepsMenuOpen;
            item.StaysOpenOnClick = action.KeepsMenuOpen;
            item.IsChecked = action.IsChecked.Value;
        }

        if (action.IsDestructive)
        {
            item.SetResourceReference(Control.ForegroundProperty, "DangerBrush");
        }

        if (action.IconKey is not null && (resourceScope?.TryFindResource(action.IconKey) ?? System.Windows.Application.Current?.TryFindResource(action.IconKey)) is Geometry geometry)
        {
            var path = new Path { Data = geometry, Width = 12, Height = 12, Stretch = Stretch.Uniform, StrokeThickness = 1.4 };
            path.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
            item.Icon = path;
        }

        if (action.LazyChildren is { } lazy)
        {
            // Built when the submenu opens (live previews are costly), rebuilt on every opening.
            item.Items.Add(new MenuItem { Header = "…", IsEnabled = false });
            item.SubmenuOpened += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, item))
                {
                    return;
                }

                item.Items.Clear();
                IReadOnlyList<ActionDescriptor> children;
                try
                {
                    children = lazy();
                }
                catch (Exception ex)
                {
                    children = [new ActionDescriptor($"{action.Id}.error", "Not available") { IsEnabled = false, ToolTip = ex.Message }];
                }

                foreach (object child in BuildItems(children.Count > 0 ? children : [new ActionDescriptor($"{action.Id}.empty", "Nothing to offer") { IsEnabled = false }], resourceScope))
                {
                    item.Items.Add(child);
                }
            };
        }
        else if (action.HasChildren)
        {
            foreach (object child in BuildItems(action.Children, resourceScope))
            {
                item.Items.Add(child);
            }
        }
        else
        {
            item.Command = action.Command;
            item.CommandParameter = action.CommandParameter;
        }

        return item;
    }
}
