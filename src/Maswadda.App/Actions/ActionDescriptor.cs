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

    /// <summary>
    /// Sub-actions built only when the submenu opens (costly lists such as "Convert to ▸" with live previews).
    /// Takes precedence over <see cref="Children"/>.
    /// </summary>
    public Func<IReadOnlyList<ActionDescriptor>>? LazyChildren { get; init; }

    public bool HasChildren => Children.Count > 0 || LazyChildren is not null;

    /// <summary>Compact label for the popover and toolbars ("B", "✓ Task", "✦ Idrak"); menus use <see cref="Label"/>.</summary>
    public string? ShortLabel { get; init; }

    /// <summary>How the popover/toolbar renders the action (menus ignore it).</summary>
    public ActionPresentation Presentation { get; init; } = ActionPresentation.Auto;

    /// <summary>The current value a value-presenting action shows (the colour hex of a colour picker).</summary>
    public object? Value { get; init; }

    /// <summary>A checkable option that keeps its menu open when toggled (sticky choices under a submenu).</summary>
    public bool KeepsMenuOpen { get; init; }

    /// <summary>The label hosts with little room show.</summary>
    public string DisplayLabel => ShortLabel ?? Label;

    /// <summary>The sub-actions, building lazy ones now.</summary>
    public IReadOnlyList<ActionDescriptor> ResolveChildren() => LazyChildren?.Invoke() ?? Children;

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

/// <summary>How a popover or toolbar draws an action.</summary>
public enum ActionPresentation
{
    /// <summary>A text button (<see cref="ActionDescriptor.DisplayLabel"/>); a "▾" dropdown when it has children; highlighted when checked.</summary>
    Auto = 0,

    /// <summary>An icon-only button (<see cref="ActionDescriptor.IconKey"/>) with the label as tooltip.</summary>
    Icon = 1,

    /// <summary>A colour swatch that opens the colour picker; <see cref="ActionDescriptor.Value"/> is the current hex.</summary>
    ColorPicker = 2
}

/// <summary>Well-known action groups, in display order.</summary>
public static class ActionGroups
{
    public const string Open = "Open";

    /// <summary>Copy ▸, Duplicate, Move to pad ▸.</summary>
    public const string Edit = "Edit";

    /// <summary>Convert to ▸, Split into cards ▸, Combine into ▸.</summary>
    public const string Convert = "Convert";
    public const string Card = "Card";
    public const string Element = "Element";

    /// <summary>Check…, run tests, write code, Send to Agent….</summary>
    public const string Code = "Code";
    public const string Format = "Format";
    public const string Arrange = "Arrange";

    /// <summary>Organize by meaning: auto-file, near-duplicates (they need the search model).</summary>
    public const string Organize = "Organize";
    public const string Ai = "AI";
    public const string Danger = "Danger";

    /// <summary>"Settings…", the last entry of every card's right-click menu.</summary>
    public const string Settings = "Settings";

    /// <summary>Display order of the groups above; unknown groups sort after AI, before Danger; Settings is last.</summary>
    public static int RankOf(string group) => group switch
    {
        Open => 0,
        Card => 1,
        Element => 2,
        Code => 3,
        Format => 4,
        Edit => 5,
        Convert => 6,
        Arrange => 7,
        Organize => 8,
        Ai => 9,
        Danger => 99,
        Settings => 100,
        _ => 50
    };
}
