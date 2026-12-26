using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of OS shortcut elements (folder, app): real Windows shell icon, the target path as a tooltip,
/// and a primary "open" action. Shares the body template in <c>Elements/Shortcuts/ShortcutElement.xaml</c>.
/// </summary>
public abstract class ShortcutElementViewModel : CanvasItemViewModel
{
    protected ShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ChangeTargetCommand = new AsyncRelayCommand(ChangeTargetAsync, onError: ex => Notifications.ReportCrash(ChangeTargetLabel, ex));
    }

    /// <summary>The shortcut's Edit: pick another folder or app (D15: Edit always does something meaningful).</summary>
    public ICommand ChangeTargetCommand { get; }

    /// <summary>Label of <see cref="ChangeTargetCommand"/> ("Change Folder…", "Change App…").</summary>
    public abstract string ChangeTargetLabel { get; }

    /// <summary>Label of "show it in its parent folder" (Explorer with the item selected).</summary>
    public abstract string RevealLabel { get; }

    protected override bool NeedsTarget => TargetPath.Length == 0;

    protected override Task ChooseAsync() => ChangeTargetAsync();

    /// <summary>Asks for the new target through the board's pickers; null when cancelled.</summary>
    protected abstract string? PickTarget(IElementCreationServices services);

    /// <summary>Points the shortcut at another folder/app; an automatic title (the old name) follows the new one.</summary>
    private async Task ChangeTargetAsync()
    {
        if (Host?.CreateActionContext().Board is not { CreationServices: { } services })
        {
            return;
        }

        await PointAtAsync(PickTarget(services));
    }

    /// <summary>Makes <paramref name="path"/> the target; nothing when it is empty or already the target.</summary>
    protected async Task PointAtAsync(string? path)
    {
        if (Host is null || string.IsNullOrWhiteSpace(path) || string.Equals(path, TargetPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string oldName = NameOf(TargetPath);
        string newName = NameOf(path);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool followsName = string.Equals(Title, oldName, StringComparison.OrdinalIgnoreCase) || string.Equals(Title, TargetPath, StringComparison.OrdinalIgnoreCase)
            || (TargetPath.Length == 0 && Title == Definition.DisplayName);
        Model.RelinkExternal(path, newName, now);
        if (followsName)
        {
            Model.Rename(newName, now);
        }

        RefreshFromModel();
        ReloadThumbnail();
        await Host.SaveElementAsync(this);
    }

    /// <summary>The folder or file name the card shows for <paramref name="path"/>.</summary>
    protected virtual string NameOf(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = IsFolder ? Path.GetFileName(trimmed) : Path.GetFileNameWithoutExtension(trimmed);
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        BoardViewModel b = context.Board;
        if (AsksForTarget)
        {
            return;
        }

        if (HasFileOnDisk)
        {
            actions.Add("card.openExternal", OpenLabel, b.OpenPrimaryExternalCommand, ActionGroups.Open, 0, Everywhere, iconKey: "IconExternal",
                toolTip: TargetPath);
            actions.Add("card.reveal", RevealLabel, b.RevealPrimaryCommand, ActionGroups.Open, 40, Everywhere, iconKey: "IconFolder");
        }

        actions.Add("card.edit", ChangeTargetLabel, ChangeTargetCommand, ActionGroups.Open, 10, Everywhere, iconKey: "IconEdit",
            toolTip: HasFileOnDisk ? $"Now: {TargetPath}" : $"Not found on disk: {TargetPath}");
    }

    /// <summary>The target path (file path column, else the text).</summary>
    public string TargetPath => ResolvedFilePath ?? TextContent ?? string.Empty;

    /// <summary>Label of the body's main button ("Open in Explorer", "Launch Application").</summary>
    public abstract string OpenLabel { get; }

    /// <summary>Geometry key shown when no shell icon could be read.</summary>
    public abstract string FallbackIconKey { get; }

    /// <summary>Opens an integrated-terminal tab in the target (folders); null when the shortcut has no terminal action.</summary>
    public virtual ICommand? OpenInTerminalCommand => null;

    /// <summary>Shows the body's "Terminal" button.</summary>
    public bool CanOpenInTerminal => OpenInTerminalCommand is not null;

    protected abstract bool IsFolder { get; }

    protected override bool LoadsThumbnail => true;

    protected override ImageSource? DecodeThumbnail(string path) => ShellIconExtractor.TryExtractIcon(path, IsFolder);

    public override string ToPlainText() => TargetPath;

    public override string ToMarkdown() =>
        MarkdownBlocks.Heading(Title) + (string.IsNullOrWhiteSpace(TargetPath) ? string.Empty : MarkdownBlocks.InlineCode(TargetPath));

    protected override void OnModelRefreshed() 
    {
        OnPropertyChanged(nameof(TargetPath));
        NotifyTarget();
    }
}

/// <summary>Shared definition defaults of shortcut elements.</summary>
public abstract class ShortcutElementDefinition : ElementDefinition
{
    public override ElementCategory Category => ElementCategory.Shortcuts;
    public override ElementCapabilities Capabilities => ElementCapabilities.FileBacked;
    public override string? ResourceDictionaryPath => "Elements/Shortcuts/ShortcutElement.xaml";
}
