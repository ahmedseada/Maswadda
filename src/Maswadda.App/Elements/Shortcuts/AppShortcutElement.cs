using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Pinned executable or shortcut; launches the app.</summary>
public sealed class AppShortcutElementDefinition : ShortcutElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.AppShortcut;
    public override string DisplayName => "App";
    public override IReadOnlyList<string> OtherNames => ["program", "application", "exe", "launch", "تطبيق", "برنامج"];
    public override string Description => "Pin an executable or shortcut (launches the application)";
    public override string IconKey => "IconApp";
    public override int SliderOrder => 10;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new AppShortcutElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? appPath = context.Services.PickFile(
            "Select App / Executable Shortcut",
            "Applications & Shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(appPath))
        {
            return Task.FromResult<CanvasItemViewModel?>(null);
        }

        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: Path.GetFileNameWithoutExtension(appPath),
            textContent: appPath,
            filePath: appPath,
            originalFileName: Path.GetFileName(appPath),
            enterEditMode: false,
            size: DefaultSize);
    }
}

public sealed class AppShortcutElementViewModel : ShortcutElementViewModel
{
    public AppShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public override string OpenLabel => "Launch Application";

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
