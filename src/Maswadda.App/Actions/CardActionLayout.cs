namespace Maswadda.App.Actions;

/// <summary>
/// The popover / context-menu split (shell QA §6e), applied to every element's actions: each action is in one of the two,
/// never in both. <see cref="GroupForPopover"/> and <see cref="GroupForContextMenu"/> then keep both short: related actions
/// go under one named entry.
/// <list type="bullet">
/// <item>The floating <b>popover</b> holds the frequent, in-place controls: the primary action (and Preview/Edit), fold,
/// task, connect, React, "Tools ▾" (the element's own options), "Text ▾", "Colours ▾" and one "✦ Idrak" button (only while
/// AI is on).</item>
/// <item>The right-click <b>context menu</b> holds the structural and rare actions: rename, Show as ▸ (an element's modes), open/show in Explorer, Copy ▸,
/// Duplicate, Move to pad ▸, Card Options ▸ (Frameless …), Code Tools ▸, Convert ▸, Arrange ▸, Organize ▸, Study &amp; Tour ▸
/// Delete and Settings….</item>
/// </list>
/// An element that states BOTH places (<see cref="ActionPlacement.Menus"/>) lets this policy decide; an element that states
/// one place gets exactly that. AI actions never appear on their own in either menu: they are gathered under the single
/// Idrak entry of the popover (<see cref="IdrakMenuId"/>) and stay in the command palette.
/// </summary>
public static class CardActionLayout
{
    /// <summary>The "✦ Idrak" popover button.</summary>
    public const string IdrakMenuId = "ai.menu";

    /// <summary>The group of the context menu's submenus, so they stand together between two separators.</summary>
    private const string SubmenusGroup = "Submenus";

    /// <summary>Frequent in-place card actions that belong in the popover whatever their group.</summary>
    private static readonly HashSet<string> PopoverIds = new(StringComparer.Ordinal)
    {
        "card.preview", "card.edit", "card.fold", "card.task", "card.connect", "card.react", "card.reactGif", "card.direction"
    };

    /// <summary>Resolves the placement of every action and adds the Idrak entry (sorted input, sorted output).</summary>
    /// <param name="actions">The element's actions, sorted (<see cref="ActionList.Build()"/>).</param>
    /// <param name="primaryActionId">The id of the element's primary action (it always goes to the popover).</param>
    /// <param name="isAiEnabled">Settings › AI on: the Idrak entry is shown.</param>
    public static IReadOnlyList<ActionDescriptor> Arrange(IReadOnlyList<ActionDescriptor> actions, string? primaryActionId, bool isAiEnabled)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var arranged = new List<ActionDescriptor>(actions.Count + 1);
        var ai = new List<ActionDescriptor>();
        foreach (ActionDescriptor action in actions)
        {
            if (action.RequiresAi)
            {
                // Reachable from the Idrak entry and the palette, never loose in a menu.
                ActionDescriptor paletteOnly = action with { Placement = action.Placement & ~ActionPlacement.Menus };
                ai.Add(action);
                arranged.Add(paletteOnly);
                continue;
            }

            if ((action.Placement & ActionPlacement.Menus) == ActionPlacement.Menus)
            {
                ActionPlacement place = IsPopoverAction(action, primaryActionId) ? ActionPlacement.Popover : ActionPlacement.ContextMenu;
                arranged.Add(action with { Placement = (action.Placement & ~ActionPlacement.Menus) | place });
                continue;
            }

            arranged.Add(action);
        }

        if (ai.Count > 0 && isAiEnabled)
        {
            arranged.Add(new ActionDescriptor(IdrakMenuId, "Idrak AI")
            {
                ShortLabel = "✦ Idrak",
                IconKey = "IconSparkle",
                Group = ActionGroups.Ai,
                Order = -1,
                Placement = ActionPlacement.Popover,
                ToolTip = "AI actions for this card (Idrak, on this device)",
                Children = ai.Select(a => a with { Placement = ActionPlacement.None }).ToList()
            });
        }

        // Keep the group/order sort stable after the changes above.
        return arranged
            .Select((a, index) => (a, index))
            .OrderBy(t => ActionGroups.RankOf(t.a.Group))
            .ThenBy(t => t.a.Order)
            .ThenBy(t => t.index)
            .Select(t => t.a)
            .ToList();
    }

    /// <summary>
    /// The popover's buttons: the quick ones as they are, the rest under "Tools ▾", "Text ▾" and "Colours ▾". A group of one
    /// stays a button of its own.
    /// </summary>
    /// <param name="actions">The popover's actions, sorted.</param>
    /// <param name="primaryActionId">The element's primary action: always a button.</param>
    public static IReadOnlyList<ActionDescriptor> GroupForPopover(IReadOnlyList<ActionDescriptor> actions, string? primaryActionId)
    {
        ArgumentNullException.ThrowIfNull(actions);
        List<ActionDescriptor> gifs = actions.Where(a => a.Id == "card.reactGif").ToList();
        bool canNestGifs = actions.Any(a => a.Id == "card.react" && a.LazyChildren is null);
        var top = new List<ActionDescriptor>();
        var tools = new List<ActionDescriptor>();
        var text = new List<ActionDescriptor>();
        var colours = new List<ActionDescriptor>();
        foreach (ActionDescriptor action in actions)
        {
            if (action.Id == primaryActionId || action.Id == IdrakMenuId)
            {
                top.Add(action);
            }
            else if (action.Id == "card.react" && canNestGifs)
            {
                top.Add(action with { Children = [.. action.Children, .. gifs.Select(g => g with { Group = "Gif" })] });
            }
            else if (action.Id == "card.reactGif" && canNestGifs)
            {
                // In React's own list.
            }
            else if (action.Presentation == ActionPresentation.ColorPicker)
            {
                colours.Add(action);
            }
            else if (action.Group == ActionGroups.Format && (action.Id == "card.direction" || action.Id.StartsWith("format.", StringComparison.Ordinal)))
            {
                text.Add(action);
            }
            else if (action.Group is ActionGroups.Element or ActionGroups.Format or ActionGroups.Ai)
            {
                tools.Add(action with { Group = ActionGroups.Element });
            }
            else
            {
                top.Add(action);
            }
        }

        // The Idrak entry stays last.
        List<ActionDescriptor> idrak = top.Where(a => a.Id == IdrakMenuId).ToList();
        return
        [
            .. top.Where(a => a.Id != IdrakMenuId),
            .. Collapse("popover.tools", "Tools", "This card's own tools", ActionGroups.Element, tools),
            .. Collapse("popover.text", "Text", "Bold, italic, size, font, alignment and direction", ActionGroups.Format, text),
            .. Collapse("popover.colours", "Colours", "Text, background, border and accent colours", ActionGroups.Format, colours),
            .. idrak
        ];
    }

    /// <summary>
    /// The context menu: rename and open, copy / duplicate / move, one block of named submenus, Delete, Settings. A group of one stays
    /// a plain entry.
    /// </summary>
    /// <param name="actions">The context menu's actions, sorted.</param>
    public static IReadOnlyList<ActionDescriptor> GroupForContextMenu(IReadOnlyList<ActionDescriptor> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        List<ActionDescriptor> Of(params string[] groups) => actions.Where(a => groups.Contains(a.Group)).ToList();
        string[] known =
        [
            ActionGroups.Open, ActionGroups.Edit, ActionGroups.Card, ActionGroups.Element, ActionGroups.Format, ActionGroups.Code,
            ActionGroups.Convert, ActionGroups.Arrange, ActionGroups.Organize, ActionGroups.Ai, ActionGroups.Danger, ActionGroups.Settings
        ];
        List<ActionDescriptor> open = Of(ActionGroups.Open);
        return
        [
            .. open.Where(a => a.Id == "card.rename"),
            .. Collapse("menu.open", "Open & File", null, ActionGroups.Open, open.Where(a => a.Id != "card.rename").ToList()),
            .. Of(ActionGroups.Edit),
            .. Collapse("menu.options", "Card Options", null, SubmenusGroup, Of(ActionGroups.Card, ActionGroups.Element, ActionGroups.Format)),
            .. Collapse("menu.code", "Code Tools", null, SubmenusGroup, Of(ActionGroups.Code)),
            .. Collapse("menu.convert", "Convert", null, SubmenusGroup, Of(ActionGroups.Convert)),
            .. Collapse("menu.arrange", "Arrange", null, SubmenusGroup, Of(ActionGroups.Arrange)),
            .. Collapse("menu.organize", "Organize", null, SubmenusGroup, Of(ActionGroups.Organize)),
            .. Collapse("menu.study", "Study & Tour", null, SubmenusGroup, Of(ActionGroups.Ai)),
            .. actions.Where(a => !known.Contains(a.Group)),
            .. Of(ActionGroups.Danger),
            .. Of(ActionGroups.Settings)
        ];
    }

    private static IEnumerable<ActionDescriptor> Collapse(string id, string label, string? toolTip, string group, List<ActionDescriptor> members) =>
        members.Count < 2
            ? members.Select(a => a with { Group = group })
            : [new ActionDescriptor(id, label) { ToolTip = toolTip, Group = group, Children = members }];

    private static bool IsPopoverAction(ActionDescriptor action, string? primaryActionId) =>
        action.Id == primaryActionId
        || PopoverIds.Contains(action.Id)
        || action.Group is ActionGroups.Format or ActionGroups.Element
        // Model-free tools filed under AI (Check syntax, Export MP3) are per-type options.
        || action.Group == ActionGroups.Ai;
}
