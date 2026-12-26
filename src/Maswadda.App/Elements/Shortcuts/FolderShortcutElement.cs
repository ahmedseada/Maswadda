using System.IO;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>A local folder: a small Explorer on the pad. A new card is empty and asks for its folder.</summary>
public sealed class FolderShortcutElementDefinition : ShortcutElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.FolderShortcut;
    public override string DisplayName => "Folder";
    public override IReadOnlyList<string> OtherNames => ["directory", "explorer", "مجلد"];
    public override string Description => "Browse a Windows folder on the pad";
    public override string IconKey => "IconFolder";
    public override int SliderOrder => 0;

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new FolderShortcutElementViewModel(this, model, services);
}

/// <summary>
/// The Folder card. It stores the folder's path and nothing of its content, which only <see cref="Tree"/> knows. A guest of a
/// shared pad gets no path, and the card reads nothing on a guest's computer.
/// </summary>
public sealed partial class FolderShortcutElementViewModel : ShortcutElementViewModel, IPasteTarget, IFolderTreeHost
{
    private FolderTreeViewModel? _tree;
    private string? _emptyNotice;
    private bool _isMissing;

    public FolderShortcutElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        OpenInTerminalCommand = new AsyncRelayCommand(() => OpenInTerminalAsync(TargetPath), onError: ex => Notifications.ReportCrash("Open in Terminal", ex));
        OpenFolderCommand = new AsyncRelayCommand(() => OpenInWindowsAsync(TargetPath, isFolder: true), onError: ex => Notifications.ReportCrash("Open Folder", ex));
        RevealFolderCommand = new AsyncRelayCommand(() => RevealAsync(TargetPath), onError: ex => Notifications.ReportCrash("Show in Parent Folder", ex));
        UseFolderCommand = new AsyncRelayCommand<string>(UseAsync, onError: ex => Notifications.ReportCrash("Choose Folder", ex));
    }

    public override string OpenLabel => "Open Folder";

    public override string ChangeTargetLabel => IsEmpty ? "Choose Folder…" : "Change Folder…";

    public override string RevealLabel => "Show in Parent Folder";

    protected override string? PickTarget(IElementCreationServices services) => services.PickFolder("Choose the folder this card shows");

    /// <summary>Opens a terminal tab in this folder (<see cref="TerminalCommands.OpenFolder"/>, which the main window handles).</summary>
    public override ICommand OpenInTerminalCommand { get; }

    /// <summary>Opens the card's folder in Explorer.</summary>
    public ICommand OpenFolderCommand { get; }

    public ICommand RevealFolderCommand { get; }

    /// <summary>Gets the path that was dropped on the empty card.</summary>
    public ICommand UseFolderCommand { get; }

    public override string FallbackIconKey => "IconFolder";

    protected override bool IsFolder => true;

    /// <summary>Its icon is drawn: Windows would read the folder for it.</summary>
    protected override bool LoadsThumbnail => false;

    public bool IsEmpty => TargetPath.Length == 0;

    /// <summary>On a guest's screen: where the folder is.</summary>
    public string? ElsewhereText => Host is BoardViewModel { IsGuestPad: true } ? "This folder is on the owner's computer." : null;

    /// <summary>The empty card asks for a folder.</summary>
    public bool AsksForFolder => IsEmpty && ElsewhereText is null;

    /// <summary>What was wrong with the last thing dropped on the empty card.</summary>
    public string? EmptyNotice { get => _emptyNotice; private set => SetProperty(ref _emptyNotice, value); }

    /// <summary>The folder view; null while there is no folder to show.</summary>
    public FolderTreeViewModel? Tree
    {
        get
        {
            if (IsEmpty || ElsewhereText is not null)
            {
                return null;
            }

            if (_tree is null || _tree.Root.Path != TargetPath)
            {
                bool showHidden = _tree?.ShowHidden ?? false;
                _tree = new FolderTreeViewModel(TargetPath, Disk, this, Tools?.TextSearch) { ShowHidden = showHidden };
                _tree.RootRead += OnRootRead;
            }

            return _tree;
        }
    }

    private IFolderDisk Disk => GetAppService<IFolderDisk>() ?? FolderDisk.Instance;

    /// <summary>
    /// Whether the folder is there, as far as is known: asking the disk here would hold up the window, as menus and buttons ask
    /// for this all the time. The folder view finds out when it reads the folder.
    /// </summary>
    public override bool HasFileOnDisk => !IsEmpty && !_isMissing && ElsewhereText is null;

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        IsEmpty ? new ActionDescriptor("folder.choose", ChangeTargetLabel, ChangeTargetCommand) : new ActionDescriptor("card.openExternal", OpenLabel, OpenFolderCommand);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        const ActionPlacement InMenu = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        if (IsEmpty)
        {
            actions.Add("card.edit", ChangeTargetLabel, ChangeTargetCommand, ActionGroups.Open, 10, Everywhere, iconKey: "IconEdit");
            return;
        }

        if (HasFileOnDisk)
        {
            actions.Add("card.openExternal", OpenLabel, OpenFolderCommand, ActionGroups.Open, 0, Everywhere, iconKey: "IconExternal", toolTip: TargetPath);
            actions.Add("card.reveal", RevealLabel, RevealFolderCommand, ActionGroups.Open, 40, Everywhere, iconKey: "IconFolder");
        }

        actions.Add("folder.openTerminal", "Open in Terminal", OpenInTerminalCommand, ActionGroups.Open, 45, ActionPlacement.ContextMenu,
            toolTip: "Open a terminal tab in this folder");
        if (Tree is { } tree)
        {
            actions.Add("folder.refresh", "Refresh", new AsyncRelayCommand(tree.RefreshAsync, onError: ex => Notifications.ReportCrash("Refresh", ex)), ActionGroups.Open, 46, InMenu, shortcut: "F5");
            actions.Add(new ActionDescriptor("folder.showHidden", "Show Hidden", new RelayCommand(() => tree.ShowHidden = !tree.ShowHidden))
            {
                Group = ActionGroups.Open, Order = 47, Placement = InMenu, IsChecked = tree.ShowHidden,
                ToolTip = "Hidden files, and folders such as .git, bin, obj and node_modules" + (tree.HiddenCount > 0 ? $" ({tree.HiddenCount:N0} here)" : string.Empty)
            });
        }
    }

    protected override void OnModelRefreshed()
    {
        base.OnModelRefreshed();
        if (_tree is not null && _tree.Root.Path != TargetPath)
        {
            _isMissing = false;
        }

        NotifyFolder();
    }

    /// <summary>Ctrl+V on the empty card: a folder, or the path of one. Anything else is a paste for the pad.</summary>
    public async Task<bool> PasteAsync()
    {
        IClipboardPort? clipboard = GetAppService<IClipboardPort>();
        if (!AsksForFolder || clipboard is null || clipboard.GetCards() is not null)
        {
            return false;
        }

        ClipboardPayload clip = clipboard.InspectClipboard();
        string? path = clip.Kind switch
        {
            ClipboardPayloadKind.Files when clip.FilePaths is { Count: 1 } files => files[0],
            ClipboardPayloadKind.Text => clip.Text?.Trim().Trim('"'),
            _ => null
        };
        if (path is null || path.Contains('\n') || !Path.IsPathFullyQualified(path) || !await IsFolderAsync(path))
        {
            return false;
        }

        await PointAtAsync(path);
        return true;
    }

    private async Task UseAsync(string? path)
    {
        bool isFolder = path is not null && await IsFolderAsync(path);
        EmptyNotice = isFolder ? null : "That is not a folder.";
        if (isFolder)
        {
            await PointAtAsync(path);
        }
    }

    private async Task<bool> IsFolderAsync(string path)
    {
        try
        {
            return await FolderDisk.RunAsync(() => Disk.FolderExists(path)).WaitAsync(FolderDisk.Patience);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void OnRootRead()
    {
        bool isMissing = _tree?.Root.Listing?.IsMissing == true;
        if (_isMissing != isMissing)
        {
            _isMissing = isMissing;
            NotifyFolder();
        }
    }

    private void NotifyFolder()
    {
        OnPropertyChanged(nameof(HasFileOnDisk));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AsksForFolder));
        OnPropertyChanged(nameof(ElsewhereText));
        OnPropertyChanged(nameof(ChangeTargetLabel));
        OnPropertyChanged(nameof(Tree));
    }
}
