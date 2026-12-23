using System.IO;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Pinned local folder; opens in Explorer.</summary>
public sealed class FolderShortcutElementDefinition : ShortcutElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.FolderShortcut;
    public override string DisplayName => "Folder";
    public override string Description => "Pin a local Windows folder (opens in Explorer)";
    public override string IconKey => "IconFolder";
    public override int SliderOrder => 0;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new FolderShortcutElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? folderPath = context.Services.PickFolder("Select Local Folder Shortcut");
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return Task.FromResult<CanvasItemViewModel?>(null);
        }

        string name = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: string.IsNullOrWhiteSpace(name) ? folderPath : name,
            textContent: folderPath,
            filePath: folderPath,
            originalFileName: name,
            enterEditMode: false,
            size: DefaultSize);
    }
}

public sealed class FolderShortcutElementViewModel : ShortcutElementViewModel
{
    public FolderShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public override string OpenLabel => "Open in Explorer";

    public override string FallbackIconKey => "IconFolder";

    protected override bool IsFolder => true;

    /// <summary>A folder "exists on disk" when the directory exists (files use File.Exists).</summary>
    public override bool HasFileOnDisk
    {
        get
        {
            try
            {
                return !string.IsNullOrWhiteSpace(TargetPath) && Directory.Exists(TargetPath);
            }
            catch
            {
                return false;
            }
        }
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.openExternal", OpenLabel, context.Board.OpenPrimaryExternalCommand);
    }
}
