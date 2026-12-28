using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.AppExport;
using Maswadda.Domain.Enums;

namespace Maswadda.App.AppWindows;

/// <summary>"Pin on Top" and "Deploy › Open as App" of every card, and "Export as App…" of the cards that may leave this PC.</summary>
internal sealed class OpenAsAppActions(Func<AppTarget, Task> open, Func<AppTarget, Task> export, Func<AppTarget, Task> pin, Action<Exception> onError) : ICardActionProvider
{
    public const string Prefix = "deploy";

    private const string Tip = "Opens this card in a window of its own, live with the pad";
    private const string PinTip = "Keeps this card in a small window over all other windows";
    private const string ExportTip = "Makes a program of its own with only this card, for a PC without Maswadda";
    private const string ExportPanelTip = "Makes a program of its own with this panel and its cards, for a PC without Maswadda";

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (context.Board.IsGuestPad)
        {
            return;
        }

        ICommand command = new AsyncRelayCommand(() => open(AppTarget.Card(element.Id)), onError: onError);
        ICommand exporting = new AsyncRelayCommand(() => export(AppTarget.Card(element.Id)), onError: onError);
        ICommand pinning = new AsyncRelayCommand(() => pin(AppTarget.Card(element.Id)), onError: onError);
        string? whyNot = ExportRules.WhyNot(element.ItemType);
        string exportTip = element.ItemType == CanvasItemType.Panel ? ExportPanelTip : ExportTip;
        bool isPanel = element.ItemType == CanvasItemType.Panel; // nothing to show without its cards, which are on the pad
        if (!isPanel)
        {
            actions.Add(new ActionDescriptor(Prefix + ".openCard.palette", "Deploy: open as app", command) { Placement = ActionPlacement.CommandPalette, ToolTip = Tip, IconKey = "IconApp" });
            actions.Add(new ActionDescriptor(Prefix + ".pin", "Pin on Top", pinning)
            {
                Group = "Deploy", Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, ToolTip = PinTip, IconKey = "IconPin"
            });
        }

        actions.Add(new ActionDescriptor(Prefix, "Deploy")
        {
            Group = "Deploy", Placement = ActionPlacement.ContextMenu, IconKey = "IconApp",
            Children =
            [
                .. isPanel ? [] : new[] { new ActionDescriptor(Prefix + ".openCard", "Open as App", command) { ToolTip = Tip } },
                new ActionDescriptor(Prefix + ".exportCard", whyNot is null ? "Export as App…" : $"Export as App: not for this card, {whyNot}", exporting) { IsEnabled = whyNot is null, ToolTip = whyNot is null ? exportTip : $"This card cannot be exported: {whyNot}." }
            ]
        });
        if (whyNot is null)
        {
            actions.Add(new ActionDescriptor(Prefix + ".exportCard.palette", "Deploy: export as app…", exporting) { Placement = ActionPlacement.CommandPalette, ToolTip = exportTip, IconKey = "IconApp" });
        }
    }
}
