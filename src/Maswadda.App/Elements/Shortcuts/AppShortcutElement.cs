using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Pinned executable or shortcut; launches the app. The first mode of the Shortcut element.</summary>
public sealed class AppShortcutElementDefinition : ShortcutElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.AppShortcut;
    public override string DisplayName => "Shortcut";
    public override string ModeName => "App";
    public override string NewTitle => ModeName;
    public override string BadgeText => "APP";
    public override IReadOnlyList<string> OtherNames => ["app", "program", "pin", "اختصار", "application", "exe", "launch", "تطبيق", "برنامج"];
    public override string Description => "Open an app, a folder or another pad from this pad";
    public override string IconKey => "IconApp";
    public override int SliderOrder => 10;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new AppShortcutElementViewModel(this, model, services);
}

public sealed class AppShortcutElementViewModel : ShortcutElementViewModel
{
    public AppShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public override string OpenLabel => "Launch Application";

    public override string ChooseLabel => "Choose app…";

    public override string ChangeTargetLabel => "Change App…";

    public override string RevealLabel => "Show in Folder";

    protected override string? PickTarget(IElementCreationServices services) =>
        services.PickFile(
            "Choose the app or shortcut this card launches",
            "Applications & Shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All Files (*.*)|*.*");

    public override string FallbackIconKey => "IconApp";

    protected override bool IsFolder => false;

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.openExternal", OpenLabel, context.Board.OpenPrimaryExternalCommand);
    }
}
