using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Pinned local folder; opens in Explorer or in an integrated-terminal tab.</summary>
public sealed class FolderShortcutElementDefinition : ShortcutElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.FolderShortcut;
    public override string DisplayName => "Folder";
    public override IReadOnlyList<string> OtherNames => ["directory", "explorer", "مجلد"];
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
        OpenInTerminalCommand = new RelayCommand(OpenInTerminal, onError: ex => Notifications.ReportCrash("Open in Terminal", ex));
    }

    public override string OpenLabel => "Open Folder";

    public override string ChangeTargetLabel => "Change Folder…";

    public override string RevealLabel => "Show in Parent Folder";

    protected override string? PickTarget(IElementCreationServices services) => services.PickFolder("Choose the folder this card opens");

    /// <summary>
    /// Opens an integrated-terminal tab in this folder through <see cref="TerminalCommands.OpenFolder"/>, which the main
    /// window's terminal host handles (a missing folder is reported there with a toast instead of opening home).
    /// </summary>
    public override ICommand OpenInTerminalCommand { get; }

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

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("folder.openTerminal", "Open in Terminal", OpenInTerminalCommand, ActionGroups.Open, 45, ActionPlacement.ContextMenu,
            toolTip: "Open a terminal tab in this folder");
    }

    private void OpenInTerminal()
    {
        // The routed command bubbles from the main window to the TerminalPanelHost's command binding.
        if (System.Windows.Application.Current?.MainWindow is { } window)
        {
            TerminalCommands.OpenFolder.Execute(TargetPath, window);
        }
    }
}
