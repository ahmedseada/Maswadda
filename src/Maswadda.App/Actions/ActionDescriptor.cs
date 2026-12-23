using System.Windows.Input;

namespace Maswadda.App.Actions;

/// <summary>What an action applies to.</summary>
public enum ActionScope
{
    /// <summary>Acts on the selected card(s); contributed by elements.</summary>
    Card = 0,

    /// <summary>Acts on the current pad/canvas (zoom, fit, background, paste).</summary>
    Canvas = 1,

    /// <summary>App-wide (theme, settings, new pad, open drawers).</summary>
    App = 2
}

/// <summary>Where an action may be shown. One descriptor can appear in several places.</summary>
[Flags]
public enum ActionPlacement
{
    None = 0,

    /// <summary>The floating card popover above the selection.</summary>
    Popover = 1,

    /// <summary>The right-click context menu (card or canvas).</summary>
    ContextMenu = 2,

    /// <summary>A toolbar button.</summary>
    Toolbar = 4,

    /// <summary>The command palette (Ctrl+Shift+P).</summary>
    CommandPalette = 8,

    /// <summary>Quick Open results (Ctrl+P).</summary>
    QuickOpen = 16,

    /// <summary>Popover and context menu.</summary>
    Menus = Popover | ContextMenu,

    /// <summary>Context menu and command palette (the default for card actions).</summary>
    MenuAndPalette = ContextMenu | CommandPalette,

    All = Popover | ContextMenu | Toolbar | CommandPalette | QuickOpen
}

/// <summary>
/// The ONE action/command model of the app. Every popover button, context-menu item, toolbar button,
/// command-palette entry and Quick Open command is described by an <see cref="ActionDescriptor"/>;
/// hosts filter by <see cref="Placement"/>, group by <see cref="Group"/> and render the label, icon,
/// shortcut and command. Descriptors are immutable snapshots: build them when the menu opens, so
/// <see cref="IsChecked"/>/<see cref="IsEnabled"/> reflect the current state.
/// </summary>
public sealed record ActionDescriptor
{
    public ActionDescriptor(string id, string label, ICommand? command = null, object? commandParameter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Id = id;
        Label = label;
        Command = command;
        CommandParameter = commandParameter;
    }

    /// <summary>Stable id, e.g. <c>card.fold</c>, <c>image.ocr</c>, <c>app.theme.cycle</c>. Hosts and tests key on it.</summary>
    public string Id { get; }

    /// <summary>Short visible label ("Fold / Unfold").</summary>
    public string Label { get; }

    public ICommand? Command { get; init; }

    public object? CommandParameter { get; init; }

    /// <summary>Tooltip or palette subtitle.</summary>
    public string? ToolTip { get; init; }

    /// <summary>Geometry resource key from Themes/Styles.xaml (e.g. <c>IconEdit</c>) or null.</summary>
    public string? IconKey { get; init; }

    /// <summary>Display-only key gesture ("F2", "Ctrl+Space").</summary>
    public string? Shortcut { get; init; }

    /// <summary>Group name; hosts draw a separator between groups. See <see cref="ActionGroups"/>.</summary>
    public string Group { get; init; } = ActionGroups.Card;

    /// <summary>Sort order inside the group (lower first).</summary>
    public int Order { get; init; }

    public ActionScope Scope { get; init; } = ActionScope.Card;

    public ActionPlacement Placement { get; init; } = ActionPlacement.MenuAndPalette;

    /// <summary>True for Idrak AI actions; hosts may hide them while AI features are off.</summary>
    public bool RequiresAi { get; init; }

    /// <summary>Shown with a check mark when not null.</summary>
    public bool? IsChecked { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Rendered in the danger colour (Delete).</summary>
    public bool IsDestructive { get; init; }

    /// <summary>Sub-actions (a submenu, or a "▾" dropdown in the popover).</summary>
    public IReadOnlyList<ActionDescriptor> Children { get; init; } = [];

    public bool HasChildren => Children.Count > 0;

    public bool IsCheckable => IsChecked.HasValue;

    /// <summary>Runs the command if it can execute; returns whether it ran.</summary>
    public bool TryExecute()
    {
        if (Command is null || !IsEnabled || !Command.CanExecute(CommandParameter))
        {
            return false;
        }

        Command.Execute(CommandParameter);
        return true;
    }
}

/// <summary>Well-known action groups, in display order.</summary>
public static class ActionGroups
{
    public const string Open = "Open";
    public const string Card = "Card";
    public const string Element = "Element";
    public const string Format = "Format";
    public const string Arrange = "Arrange";
    public const string Ai = "AI";
    public const string Danger = "Danger";

    /// <summary>Display order of the groups above; unknown groups sort after AI, before Danger.</summary>
    public static int RankOf(string group) => group switch
    {
        Open => 0,
        Card => 1,
        Element => 2,
        Format => 3,
        Arrange => 4,
        Ai => 5,
        Danger => 99,
        _ => 50
    };
}
