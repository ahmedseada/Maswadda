using System.Collections.Frozen;
using Maswadda.App.Actions;

namespace Maswadda.App.Sharing;

/// <summary>
/// The card actions a guest with control gets, by id: the basic ones. An allow list, so a new action of the app is off here
/// until somebody decides that it needs no AI, no file, no program, no other pad and nothing from the web.
/// </summary>
internal static class GuestActions
{
    /// <summary>The window's own action.</summary>
    public const string CopyToMyPad = "share.copyToMyPad";

    private static readonly FrozenSet<string> Allowed =
        new[] { "panel.put", "panel.out", "panel.arrange", "panel.arrange.free", "panel.arrange.columns", "panel.arrange.grid", "card.edit", "card.rename", "card.connect", "card.direction", "card.clear", "card.format", "card.delete", "edit.duplicate", CopyToMyPad }.ToFrozenSet();

    public static bool Allows(ActionDescriptor action) => Allowed.Contains(action.Id);
}
