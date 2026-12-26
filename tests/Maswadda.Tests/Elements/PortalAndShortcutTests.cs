using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Pad Portal (list picker, live target title, retarget, D22), Folder/App shortcuts (open everywhere, D01; change
/// target) and "Edit for every type" (D15): Edit appears only where it means something and always does something.
/// </summary>
public sealed class PortalAndShortcutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaPortalTests_{Guid.NewGuid():N}");

    public PortalAndShortcutTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    // ------------------------------------------------------------------ the pad list picker (D22)

    [Fact]
    public void PadPicker_ListsOtherPads_PinnedFirst_ThenByName_WithNewPadOnTop()
    {
        Guid current = Guid.NewGuid();
        Guid alpha = Guid.NewGuid();
        Guid zulu = Guid.NewGuid();
        Guid pinned = Guid.NewGuid();
        PadPickerEntry[] pads =
        [
            new(current, "Current", false),
            new(zulu, "zulu", false, "Work"),
            new(alpha, "Alpha", false),
            new(pinned, "Pinned pad", true)
        ];

        IReadOnlyList<DialogChoice> choices = PadPicker.BuildChoices(pads, excludeBoardId: current);

        Assert.Equal(PadPicker.NewPadKey, choices[0].Key);
        Assert.True(choices[0].IsAction);
        Assert.Equal(["Pinned pad", "Alpha", "zulu"], choices.Skip(1).Select(c => c.Label));
        Assert.Equal("Pinned", choices[1].Detail);
        Assert.Equal("Work", choices[3].Detail);
        Assert.DoesNotContain(choices, c => c.Key == current.ToString("D"));

        Assert.Equal(new ElementBoardChoice(alpha, "Alpha"), PadPicker.Resolve(choices[2], pads));
        Assert.Null(PadPicker.Resolve(choices[0], pads));
        Assert.Null(PadPicker.Resolve(null, pads));
        Assert.Null(PadPicker.Resolve(new DialogChoice(Guid.NewGuid().ToString("D"), "Gone"), pads));
    }

    [Fact]
    public void Picker_FilterMatchesLabelAndDetail_AndKeepsActions()
    {
        DialogChoice[] choices = [new("+new", "New pad…"), new("1", "Groceries"), new("2", "Sprint", "Work"), new("3", "Ideas")];

        Assert.Equal(choices, DialogChoiceFilter.Apply(choices, "  "));
        Assert.Equal(["New pad…", "Groceries"], DialogChoiceFilter.Apply(choices, "GROC").Select(c => c.Label));
        Assert.Equal(["New pad…", "Sprint"], DialogChoiceFilter.Apply(choices, "work").Select(c => c.Label));
        Assert.Equal(["New pad…"], DialogChoiceFilter.Apply(choices, "zzz").Select(c => c.Label));
    }

    [Fact]
    public async Task Picker_WithoutAWindow_ReturnsNothing_InsteadOfSilentlyPickingAPad()
    {
        var dialog = new DialogViewModel(new InlineUiDeliveryBus());
        Assert.Null(await dialog.PickAsync("Pick", "Choose", [new DialogChoice("1", "Only pad")]));

        // The main window's picker passes that through: cancel creates no portal and no "Sub-Pad".
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        await harness.CreatePadAsync("A");
        await harness.CreatePadAsync("B");
        int pads = harness.Main.Boards.Count;
        Assert.Null(await ((IElementCreationServices)harness.Main).PickBoardAsync("Link Another Scratchpad"));
        Assert.Equal(pads, harness.Main.Boards.Count);
    }

    // ------------------------------------------------------------------ portal card

    [Fact]
    public async Task Portal_ShowsTheLiveTargetTitle_FollowsRenames_AndFlagsDeletedPads()
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync();
        var titles = new Dictionary<Guid, string>();
        fixture.Board.BoardTitleResolver = id => titles.GetValueOrDefault(id);
        Guid target = Guid.NewGuid();
        titles[target] = "Ideas";
        Board home = await fixture.LoadPadAsync("Home",
            Portal(target, "Pad: Old name"),
            Portal(target, "My shortcut to ideas", y: 300));
        BoardPortalElementViewModel auto = Assert.IsType<BoardPortalElementViewModel>(fixture.Board.Items.Single(i => i.Title.StartsWith("Pad: ", StringComparison.Ordinal) || i.Title == "Pad: Ideas"));
        BoardPortalElementViewModel custom = Assert.IsType<BoardPortalElementViewModel>(fixture.Board.Items.Single(i => i.Title == "My shortcut to ideas"));

        // On load the automatic title follows the pad's current name and is saved; a typed title is kept.
        await fixture.Board.RefreshPortalTitlesAsync();
        Assert.Equal("Ideas", auto.TargetTitle);
        Assert.Equal("Pad: Ideas", auto.Title);
        Assert.Equal("Pad: Ideas", (await fixture.Workspace.LoadBoardAsync(home.Id))!.Items.Single(i => i.Id == auto.Id).Title);
        Assert.Equal("My shortcut to ideas", custom.Title);
        Assert.Equal("Ideas", custom.TargetLabel);

        // A rename follows at once.
        titles[target] = "Ideas 2027";
        await fixture.Board.RefreshPortalTitlesAsync();
        Assert.Equal("Pad: Ideas 2027", auto.Title);
        Assert.Equal("Ideas 2027", custom.TargetLabel);

        // A deleted pad is flagged and Open is disabled with an explanation.
        titles.Remove(target);
        await fixture.Board.RefreshPortalTitlesAsync();
        Assert.True(auto.IsTargetMissing);
        Assert.False(auto.CanOpenTarget);
        ActionDescriptor open = auto.GetActions(fixture.Board.CreateActionContext()).Single(a => a.Id == "portal.open");
        Assert.False(open.IsEnabled);
        Assert.Contains("deleted", open.ToolTip);
    }

    [Fact]
    public async Task Portal_ChangeTarget_UsesThePicker_AndSavesTheNewPad()
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        var titles = new Dictionary<Guid, string> { [first] = "First", [second] = "Second" };
        var services = new FakeCreationServices { Board = new ElementBoardChoice(second, "Second") };
        fixture.Board.BoardTitleResolver = id => titles.GetValueOrDefault(id);
        fixture.Board.CreationServices = services;
        await fixture.LoadPadAsync("Home", Portal(first, "Pad: First"));
        BoardPortalElementViewModel portal = Assert.IsType<BoardPortalElementViewModel>(fixture.Board.Items.Single());

        ActionDescriptor edit = portal.GetActions(fixture.Board.CreateActionContext()).Single(a => a.Id == "card.edit");
        Assert.Equal("Change Target Pad…", edit.Label);

        // The board's Edit (popover button) runs the element's edit action: the picker.
        fixture.Board.SelectItem(portal, additive: false);
        Assert.True(fixture.Board.EditPrimaryCommand.CanExecute(null));
        await ((AsyncRelayCommand)portal.ChangeTargetCommand).ExecuteAsync(null);

        Assert.Equal("Change Portal Target", services.LastPickTitle);
        Assert.Equal(second, portal.TargetBoardId);
        Assert.Equal("Pad: Second", portal.Title);
        CanvasItem stored = (await fixture.Items.GetByIdAsync(portal.Id))!;
        Assert.Equal(second.ToString("D"), stored.TextContent);
        Assert.Equal("Pad: Second", stored.Title);
    }

    // ------------------------------------------------------------------ folder / app shortcuts (D01) and Edit (D15)

    [Fact]
    public async Task Folder_OpensFromThePopover_WithClearLabels_AndEditChangesTheFolder()
    {
        string first = Directory.CreateDirectory(Path.Combine(_root, "Projects")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(_root, "Archive")).FullName;
        var services = new FakeCreationServices { Folder = second };
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync();
        fixture.Board.CreationServices = services;
        await fixture.LoadPadAsync("Home", boardId => CanvasItem.Create(boardId, CanvasItemType.FolderShortcut, "Projects", CanvasRect.Create(0, 0, 220, 160),
            StorageMode.ExternalLinked, DateTimeOffset.UtcNow, textContent: first, filePath: first, originalFileName: "Projects"));
        FolderShortcutElementViewModel folder = Assert.IsType<FolderShortcutElementViewModel>(fixture.Board.Items.Single());
        IReadOnlyList<ActionDescriptor> menu = folder.GetActions(fixture.Board.CreateActionContext(), ActionPlacement.ContextMenu);

        Assert.True(folder.HasFileOnDisk);
        Assert.Equal("Open Folder", folder.GetActions(fixture.Board.CreateActionContext(), ActionPlacement.Popover).Single(a => a.Id == "card.openExternal").Label);
        Assert.DoesNotContain(menu, a => a.Id == "card.openExternal");
        Assert.Equal("Show in Parent Folder", menu.Single(a => a.Id == "card.reveal").Label);
        // Each action is in one menu only: Edit and Open are popover actions.
        Assert.Equal("Change Folder…", folder.GetActions(fixture.Board.CreateActionContext(), ActionPlacement.Popover).Single(a => a.Id == "card.edit").Label);
        Assert.Equal("card.openExternal", folder.GetPrimaryAction(fixture.Board.CreateActionContext())?.Id);

        // Edit on the board runs "Change Folder…": the card points at the new folder, keeps following its name, and is saved.
        fixture.Board.SelectItem(folder, additive: false);
        fixture.Board.EditPrimaryCommand.Execute(null);
        await WaitUntilAsync(() => folder.TargetPath == second);
        Assert.Equal("Archive", folder.Title);
        Assert.False(folder.IsEditing);
        CanvasItem stored = (await fixture.Items.GetByIdAsync(folder.Id))!;
        Assert.Equal(second, stored.FilePath);
        Assert.Equal(second, stored.TextContent);
        Assert.Equal("Archive", stored.OriginalFileName);
    }

    [Fact]
    public async Task Edit_IsOfferedOnlyWhereItDoesSomething()
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync();
        await fixture.LoadPadAsync("Home",
            Card(CanvasItemType.Text, "Note", "hello"),
            Card(CanvasItemType.BulletList, "Bullets", "one\ntwo", y: 300),
            Card(CanvasItemType.Code, "Code", "x = 1", y: 600));
        BoardViewModel board = fixture.Board;
        CanvasItemViewModel note = board.Items.Single(i => i.Title == "Note");
        CanvasItemViewModel bullets = board.Items.Single(i => i.Title == "Bullets");
        CanvasItemViewModel code = board.Items.Single(i => i.Title == "Code");

        // Lists are edited in place: no Edit action, and the board's Edit is disabled for them.
        board.SelectItem(bullets, additive: false);
        Assert.DoesNotContain(bullets.GetActions(board.CreateActionContext()), a => a.Id == "card.edit");
        Assert.False(board.EditPrimaryCommand.CanExecute(null));

        // Text and Code: Edit starts editing (the code editor focuses itself while IsEditing).
        board.SelectItem(note, additive: false);
        board.EditPrimaryCommand.Execute(null);
        Assert.True(note.IsEditing);
        board.SelectItem(code, additive: false);
        board.EditPrimaryCommand.Execute(null);
        Assert.True(code.IsEditing);
    }

    private static Func<Guid, CanvasItem> Portal(Guid target, string title, double y = 0) => boardId =>
        CanvasItem.Create(boardId, CanvasItemType.BoardPortal, title, CanvasRect.Create(0, y, 240, 160), StorageMode.Inline, DateTimeOffset.UtcNow,
            textContent: target.ToString("D"));

    private static Func<Guid, CanvasItem> Card(CanvasItemType type, string title, string text, double y = 0) => boardId =>
        CanvasItem.Create(boardId, type, title, CanvasRect.Create(0, y, 300, 200), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private sealed class FakeCreationServices : IElementCreationServices
    {
        public ElementBoardChoice? Board { get; set; }

        public string? Folder { get; set; }

        public string? LastPickTitle { get; private set; }

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") =>
            Task.FromResult<string?>(null);

        public Task<ElementBoardChoice?> PickBoardAsync(string title)
        {
            LastPickTitle = title;
            return Task.FromResult(Board);
        }

        public string? PickFolder(string title) => Folder;

        public string? PickFile(string title, string filter) => null;
    }
}
