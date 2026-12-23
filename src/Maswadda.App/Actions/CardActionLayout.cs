namespace Maswadda.App.Actions;

/// <summary>
/// The popover / context-menu split (shell QA §6e), applied to every element's actions so no action shows in both:
/// <list type="bullet">
/// <item>The floating <b>popover</b> holds the frequent, in-place controls: the primary action (and Preview/Edit), fold,
/// task, connect, B/I/size/font/alignment, colours, direction, the element's own options, React, Frameless and one
/// "✦ Idrak" button (only while AI is on).</item>
/// <item>The right-click <b>context menu</b> holds the structural and rare actions: rename, open/show in Explorer, Copy ▸,
/// Duplicate, Move to pad ▸, Convert ▸ / Split / Combine, bring to front / send to back, organise, "Idrak AI ▸" (only
/// while AI is on) and Delete.</item>
/// </list>
/// An element that states BOTH places (<see cref="ActionPlacement.Menus"/>) lets this policy decide; an element that states
/// one place gets exactly that. AI actions never appear on their own in either menu: they are gathered under the single
/// Idrak entry (<see cref="IdrakMenuId"/>, the only descriptor deliberately placed in both) and stay in the command palette.
/// </summary>
public static class CardActionLayout
{
    /// <summary>The "✦ Idrak" popover button and "Idrak AI ▸" context submenu (the same descriptor in both places).</summary>
    public const string IdrakMenuId = "ai.menu";

    /// <summary>
    /// Ids that are deliberately shown in both the popover and the context menu: the Idrak entry, the per-card Frameless
    /// toggle (a user requirement: popover and context menu) and Open (the primary action of file and folder cards, and
    /// the context menu's "open / show in Explorer" group).
    /// </summary>
    public static IReadOnlySet<string> SharedIds { get; } = new HashSet<string>(StringComparer.Ordinal) { IdrakMenuId, "card.frameless", "card.openExternal" };

    /// <summary>Frequent in-place card actions that belong in the popover whatever their group.</summary>
    private static readonly HashSet<string> PopoverIds = new(StringComparer.Ordinal)
    {
        "card.preview", "card.edit", "card.fold", "card.task", "card.connect", "card.react", "card.reactGif", "card.frameless", "card.direction"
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
                if (SharedIds.Contains(action.Id))
                {
                    arranged.Add(action);
                    continue;
                }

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
                Placement = ActionPlacement.Menus,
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

    private static bool IsPopoverAction(ActionDescriptor action, string? primaryActionId) =>
        action.Id == primaryActionId
        || PopoverIds.Contains(action.Id)
        || action.Group is ActionGroups.Format or ActionGroups.Element
        // Model-free tools filed under AI (Check syntax, Export MP3) are per-type options.
        || action.Group == ActionGroups.Ai;
}
