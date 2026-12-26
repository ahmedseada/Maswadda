using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;

namespace Maswadda.App.AppWindows;

/// <summary>"Deploy › Open as App" of every card. The export joins it under Deploy when it exists.</summary>
internal sealed class OpenAsAppActions(Func<AppTarget, Task> open, Action<Exception> onError) : ICardActionProvider
{
    public const string Prefix = "deploy";

    private const string Tip = "Opens this card in a window of its own, live with the pad";

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (context.Board.IsGuestPad)
        {
            return;
        }

        ICommand command = new AsyncRelayCommand(() => open(AppTarget.Card(element.Id)), onError: onError);
        actions.Add(new ActionDescriptor(Prefix, "Deploy")
        {
            Group = "Deploy", Placement = ActionPlacement.ContextMenu, IconKey = "IconApp",
            Children = [new ActionDescriptor(Prefix + ".openCard", "Open as App", command) { ToolTip = Tip }]
        });
        actions.Add(new ActionDescriptor(Prefix + ".openCard.palette", "Deploy: open as app", command) { Placement = ActionPlacement.CommandPalette, ToolTip = Tip, IconKey = "IconApp" });
    }
}
