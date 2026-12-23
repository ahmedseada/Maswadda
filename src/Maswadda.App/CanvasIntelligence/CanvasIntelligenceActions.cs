using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>Where a canvas-intelligence action should appear.</summary>
[Flags]
public enum CanvasIntelligencePlacement
{
    None = 0,
    CardContextMenu = 1,
    CanvasContextMenu = 2,
    CommandPalette = 4,
    QuickOpen = 8,
    AiWorkbench = 16,
    PadMenu = 32
}

/// <summary>
/// Action descriptor for this feature, field-compatible with F's <c>ActionDescriptor</c> (id, label, tooltip, group,
/// placement, command, requires-AI) so menus, the palette and Quick Open render it without bespoke code.
/// </summary>
/// <param name="Id">Stable id, e.g. <c>ai.organize</c>.</param>
/// <param name="Label">Visible label.</param>
/// <param name="ToolTip">Tooltip / palette subtitle.</param>
/// <param name="Command">Command to run (card actions take the card id as parameter or use the selection).</param>
/// <param name="Placement">Where it belongs.</param>
/// <param name="Group">Menu group (F's ActionGroups.Ai).</param>
/// <param name="RequiresAi">Uses Idrak models when available (still works with keyword matching).</param>
public sealed record CanvasIntelligenceAction(
    string Id,
    string Label,
    string ToolTip,
    ICommand Command,
    CanvasIntelligencePlacement Placement,
    string Group = "AI",
    bool RequiresAi = true);

/// <summary>The feature's action list (one place; every entry point reads it).</summary>
public static class CanvasIntelligenceActions
{
    // Every entry point renders these through the shared ActionDescriptor model: ToCardDescriptors feeds the card
    // context menu (BoardViewModel.ShellCardActions), ToDescriptors the command palette and Quick Open.

    public const string OrganizeId = "ai.organize";
    public const string TableOfContentsId = "ai.toc";
    public const string FindDuplicatesId = "ai.duplicates";
    public const string AutoFileId = "ai.autofile";

    public static IReadOnlyList<CanvasIntelligenceAction> Build(CanvasIntelligenceViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        return
        [
            new(OrganizeId,
                "Organize Pad by Topic…",
                "Group this pad's cards by meaning and preview a tidy layout (Apply / Undo; nothing moves silently).",
                vm.OrganizeNowCommand,
                CanvasIntelligencePlacement.CanvasContextMenu | CanvasIntelligencePlacement.CommandPalette
                    | CanvasIntelligencePlacement.QuickOpen | CanvasIntelligencePlacement.AiWorkbench | CanvasIntelligencePlacement.PadMenu),
            new(TableOfContentsId,
                "Insert Table of Contents (Tree)",
                "Add a foldable TreeView card listing this pad's topic groups and their cards.",
                vm.InsertTableOfContentsCommand,
                CanvasIntelligencePlacement.CommandPalette | CanvasIntelligencePlacement.QuickOpen
                    | CanvasIntelligencePlacement.AiWorkbench | CanvasIntelligencePlacement.PadMenu),
            new(FindDuplicatesId,
                "Find Near-Duplicate Cards…",
                "List cards that say the same thing (this pad, optionally across pads) and merge them on confirmation.",
                vm.FindDuplicatesNowCommand,
                CanvasIntelligencePlacement.CardContextMenu | CanvasIntelligencePlacement.CommandPalette
                    | CanvasIntelligencePlacement.QuickOpen | CanvasIntelligencePlacement.AiWorkbench | CanvasIntelligencePlacement.PadMenu),
            new(AutoFileId,
                "Suggest a Pad for This Card (Auto-file)…",
                "Rank your other pads for the selected card, with the closest cards as the reason; move or copy in one click.",
                vm.AutoFileSelectedNowCommand,
                CanvasIntelligencePlacement.CardContextMenu | CanvasIntelligencePlacement.CommandPalette
                    | CanvasIntelligencePlacement.QuickOpen | CanvasIntelligencePlacement.AiWorkbench)
        ];
    }

    /// <summary>The pad-level actions as descriptors for the command palette / Quick Open (organise, table of contents, duplicates).</summary>
    public static IReadOnlyList<ActionDescriptor> ToDescriptors(IReadOnlyList<CanvasIntelligenceAction> actions) =>
        actions
            .Where(a => (a.Placement & (CanvasIntelligencePlacement.CommandPalette | CanvasIntelligencePlacement.QuickOpen)) != 0)
            .Select(a => new ActionDescriptor(a.Id, a.Label.TrimEnd('…'), a.Command)
            {
                ToolTip = a.ToolTip,
                Group = ActionGroups.Organize,
                Scope = ActionScope.Canvas,
                Placement = ActionPlacement.CommandPalette | ActionPlacement.QuickOpen
            })
            .ToList();

    /// <summary>Card context-menu entries for <paramref name="card"/>: auto-file and near-duplicates of this card.</summary>
    public static IEnumerable<ActionDescriptor> ToCardDescriptors(CanvasIntelligenceViewModel vm, CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(vm);
        ArgumentNullException.ThrowIfNull(card);
        yield return new ActionDescriptor($"{AutoFileId}.card", "Suggest a Pad for This Card…", new AsyncRelayCommand(() => vm.AutoFileCardAsync(card.Id)))
        {
            Group = ActionGroups.Organize,
            Order = 0,
            Placement = ActionPlacement.ContextMenu,
            ToolTip = "Rank your other pads for this card, with the closest cards as the reason; move or copy in one click"
        };
        yield return new ActionDescriptor($"{FindDuplicatesId}.card", "Find Duplicates of This Card…", new AsyncRelayCommand(() => vm.FindDuplicatesOfCardAsync(card.Id)))
        {
            Group = ActionGroups.Organize,
            Order = 10,
            Placement = ActionPlacement.ContextMenu,
            ToolTip = "Look for cards on this and other pads that say the same thing; merge only on confirmation"
        };
    }

    /// <summary>The actions for one placement, in list order.</summary>
    public static IEnumerable<CanvasIntelligenceAction> For(IReadOnlyList<CanvasIntelligenceAction> actions, CanvasIntelligencePlacement placement) =>
        actions.Where(a => (a.Placement & placement) != 0);
}
