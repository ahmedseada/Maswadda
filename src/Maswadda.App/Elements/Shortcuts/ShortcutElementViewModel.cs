using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of OS shortcut elements (folder, app): real Windows shell icon, the target path as a tooltip,
/// and a primary "open" action. Shares the body template in <c>Elements/Shortcuts/ShortcutElement.xaml</c>.
/// </summary>
public abstract class ShortcutElementViewModel : CanvasItemViewModel, IPasteTarget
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

    public override string ChooseHint => "or drop one here, or paste its path";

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

        string newName = NameOf(path);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool followsName = HasAutomaticTitle;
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
    protected string NameOf(string path) => ShortcutModes.NameOf(path, IsFolder);

    /// <summary>
    /// A dropped or pasted path. A folder makes this a Folder card, and a program an App card; any other file is only for a card
    /// that shows apps already.
    /// </summary>
    protected override async Task UseFileAsync(string path)
    {
        EmptyNotice = await TryUseAsync(path) ? null : IsFolder ? "That is not a folder." : "It is not there.";
    }

    private async Task<bool> TryUseAsync(string path)
    {
        (bool isFolder, bool isFile) = await LookAtAsync(path);
        if (!isFolder && !(isFile && (!IsFolder || FileTypeClassifier.IsExecutableOrShortcut(path))))
        {
            return false;
        }

        if (isFolder == IsFolder)
        {
            await PointAtAsync(path);
        }
        else if (Host is BoardViewModel board && AsksForTarget)
        {
            CanvasItem card = base.InMode(isFolder ? CanvasItemType.FolderShortcut : CanvasItemType.AppShortcut, DateTimeOffset.UtcNow);
            await board.ReplaceEmptyAsync(this, ShortcutModes.PointAt(card, path, HasAutomaticTitle));
        }

        return true;
    }

    /// <summary>Ctrl+V on the empty card: a folder or a program, or the path of one. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        IClipboardPort? clipboard = GetAppService<IClipboardPort>();
        if (!AsksForTarget || clipboard is null || await clipboard.GetCardsAsync() is not null)
        {
            return false;
        }

        ClipboardPayload clip = await clipboard.InspectClipboardAsync();
        string? path = clip.Kind switch
        {
            ClipboardPayloadKind.Files when clip.FilePaths is { Count: 1 } files => files[0],
            ClipboardPayloadKind.Text => clip.Text?.Trim().Trim('"'),
            _ => null
        };
        return path is not null && !path.Contains('\n') && Path.IsPathFullyQualified(path) && await TryUseAsync(path);
    }

    protected IFolderDisk Disk => GetAppService<IFolderDisk>() ?? FolderDisk.Instance;

    protected async Task<bool> IsFolderAsync(string path) => (await LookAtAsync(path)).IsFolder;

    /// <summary>What is at the path; nothing when the disk does not answer in time.</summary>
    private async Task<(bool IsFolder, bool IsFile)> LookAtAsync(string path)
    {
        try
        {
            return await FolderDisk.RunAsync(() => Disk.FolderExists(path) ? (true, false) : (false, File.Exists(path))).WaitAsync(FolderDisk.Patience);
        }
        catch (TimeoutException)
        {
            return default;
        }
    }

    protected override string? ModeText => NeedsTarget ? null : TargetPath;

    internal override CanvasItem InMode(CanvasItemType mode, DateTimeOffset now)
    {
        CanvasItem card = base.InMode(mode, now);
        return ShortcutModes.PointAt(card, card.TextContent, HasAutomaticTitle, Host as BoardViewModel);
    }

    private bool HasAutomaticTitle => Title == Definition.NewTitle || (!NeedsTarget
        && (string.Equals(Title, NameOf(TargetPath), StringComparison.OrdinalIgnoreCase) || string.Equals(Title, TargetPath, StringComparison.OrdinalIgnoreCase)));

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
    public override IReadOnlyList<CanvasItemType> Modes => ShortcutModes.All;
    public override ElementCapabilities Capabilities => ElementCapabilities.FileBacked;
    public override string? ResourceDictionaryPath => "Elements/Shortcuts/ShortcutElement.xaml";
}
