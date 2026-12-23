using System.Windows.Input;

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
    // WAVE2-MERGE: F/B1 — map these records onto ActionDescriptor (Group = ActionGroups.Ai, Scope Canvas/Card) and let
    // the card/canvas context menus, the Pad ▾ menu (B2) and the command palette consume them instead of the
    // hand-written entries added for now in SpatialCanvasControl.xaml, AiWorkbenchDrawer.xaml and MainViewModel's Quick Open.

    public const string OrganizeId = "ai.organize";
    public const string TableOfContentsId = "ai.toc";
    public const string FindDuplicatesId = "ai.duplicates";
    public const string AutoFileId = "ai.autofile";
    public const string UndoId = "ai.canvasUndo";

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
                    | CanvasIntelligencePlacement.QuickOpen | CanvasIntelligencePlacement.AiWorkbench),
            new(UndoId,
                "Undo Last Organize / Merge / Move",
                "Revert the last canvas-intelligence change (layout, merge, move, copy or table of contents).",
                vm.UndoCommand,
                CanvasIntelligencePlacement.CommandPalette | CanvasIntelligencePlacement.QuickOpen,
                RequiresAi: false)
        ];
    }

    /// <summary>The actions for one placement, in list order.</summary>
    public static IEnumerable<CanvasIntelligenceAction> For(IReadOnlyList<CanvasIntelligenceAction> actions, CanvasIntelligencePlacement placement) =>
        actions.Where(a => (a.Placement & placement) != 0);
}
