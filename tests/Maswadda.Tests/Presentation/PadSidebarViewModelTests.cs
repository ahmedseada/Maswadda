using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class PadSidebarViewModelTests
{
    [Fact]
    public async Task RenameInAFolderRow_ThenPinMoveAndReorder_TitlesNeverRevert()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("Board 1");
        Board b = await h.CreatePadAsync("Board 2");
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Work");
        await h.Workspace.MoveBoardToFolderAsync(a.Id, folder.Id);
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;

        PadRowViewModel row = h.Row(h.Folder("Work").Section, a.Id);
        vm.StartRenameBoardCommand.Execute(row);
        Assert.True(row.IsRenaming);
        row.EditableTitle = "Roadmap";
        await Run(vm.CommitRenameBoardCommand, row);

        await Run(vm.TogglePinBoardCommand, row);
        await Run(vm.MoveBoardToFolderCommand, new PadFolderMove(vm.Boards.Single(p => p.Id == b.Id), h.Folder("Work")));
        await Run(vm.MoveBoardUpCommand, h.Row(h.Folder("Work").Section, b.Id));
        await Run(vm.MoveBoardDownCommand, h.Row(vm.PinnedSection, a.Id));

        Assert.Equal("Roadmap", (await h.ReloadAsync(a.Id)).Title);
        Assert.Equal("Board 2", (await h.ReloadAsync(b.Id)).Title);
        Assert.Contains("Roadmap", h.Titles(h.Folder("Work").Section));
        Assert.Equal(["Roadmap"], h.Titles(vm.PinnedSection));
    }

    [Fact]
    public async Task APinnedPad_ShowsInPinnedAndInItsFolder_AndAddingItToAFolderIsVisible()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Ideas");
        await h.Workspace.CreateFolderAsync("Later");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;

        await Run(vm.TogglePinBoardCommand, vm.Boards.Single(p => p.Id == pad.Id));
        Assert.Equal(["Ideas"], h.Titles(vm.PinnedSection));
        Assert.Equal(["Ideas"], h.Titles(vm.UngroupedSection));

        await Run(vm.MoveBoardToFolderCommand, new PadFolderMove(vm.Boards.Single(p => p.Id == pad.Id), h.Folder("Later")));
        Assert.Equal(["Ideas"], h.Titles(vm.PinnedSection));
        Assert.Equal(["Ideas"], h.Titles(h.Folder("Later").Section));
        Assert.Empty(vm.UngroupedSection.Rows);
        Assert.Same(vm.PinnedSection.Rows[0].Pad, h.Folder("Later").Rows[0].Pad);
    }

    [Fact]
    public async Task TheOpenPad_StaysKnownAfterRefreshes_AndAfterItMovesToAFolder()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("A");
        Board b = await h.CreatePadAsync("B");
        await h.Workspace.CreateFolderAsync("F1");
        await h.Workspace.CreateFolderAsync("F2");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.NavigateToBoardAsync(b.Id);

        await Run(vm.TogglePinBoardCommand, vm.Boards.Single(p => p.Id == a.Id));
        await Run(vm.MoveBoardUpCommand, h.Row(vm.UngroupedSection, a.Id));
        Assert.NotNull(vm.SelectedBoard);
        Assert.Equal(b.Id, vm.SelectedBoard!.Id);

        await Run(vm.MoveBoardToFolderCommand, new PadFolderMove(vm.CurrentPad!, h.Folder("F1")));
        await Run(vm.MoveBoardToFolderCommand, new PadFolderMove(vm.CurrentPad!, h.Folder("F2")));
        Assert.Equal(h.Folder("F2").Id, (await h.ReloadAsync(b.Id)).FolderId);
        Assert.True(vm.Boards.Single(p => p.Id == b.Id).IsActive);
        Assert.False(vm.Boards.Single(p => p.Id == a.Id).IsActive);
    }

    /// <summary>The + of a folder: the open pad stays where it is. It joins a folder only by its own menu or a drag.</summary>
    [Fact]
    public async Task ANewPadInAFolder_LeavesTheOpenPadAlone()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board open = await h.CreatePadAsync("Open");
        await h.Workspace.CreateFolderAsync("Work");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.NavigateToBoardAsync(open.Id);
        Assert.DoesNotContain(vm.GetFolderMenu(h.Folder("Work")), a => a.Label.StartsWith("Add ", StringComparison.Ordinal));

        await Run(vm.CreatePadInFolderCommand, h.Folder("Work"));
        PadRowViewModel made = Assert.Single(h.Folder("Work").Section.Rows);
        Assert.NotEqual(open.Id, made.Pad.Id);
        Assert.Equal(made.Pad.Id, vm.CurrentPadId);
        Assert.Null((await h.ReloadAsync(open.Id)).FolderId);
        Assert.Equal(["Open"], h.Titles(vm.UngroupedSection));
    }

    [Fact]
    public async Task DeletingAPadThatIsNotOpen_StaysPut_DeletingTheOpenPad_OpensItsNeighbour()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board first = await h.Workspace.CreatePadAsync("Third");
        Board second = await h.Workspace.CreatePadAsync("Second");
        Board third = await h.Workspace.CreatePadAsync("First");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        Assert.Equal(["First", "Second", "Third"], h.Titles(vm.UngroupedSection));

        await vm.NavigateToBoardAsync(second.Id);
        await vm.DeletePadAsync(vm.Boards.Single(p => p.Id == first.Id), vm.UngroupedSection);
        Assert.Equal(second.Id, h.Board.ActiveBoard!.Id);

        await vm.DeletePadAsync(vm.Boards.Single(p => p.Id == second.Id), vm.UngroupedSection);
        Assert.Equal(third.Id, h.Board.ActiveBoard!.Id);
        Assert.Equal(third.Id, vm.SelectedBoard!.Id);
        Assert.DoesNotContain(second.Id, vm.BackHistory);
    }

    [Fact]
    public async Task BackAndForward_WalkTheWholeHistory_IncludingPortals()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("A");
        Board b = await h.CreatePadAsync("B");
        Board c = await h.CreatePadAsync("C");
        Board d = await h.CreatePadAsync("D");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.NavigateToBoardAsync(a.Id, pushHistory: false);

        await vm.NavigateToBoardAsync(b.Id);
        await vm.NavigateToBoardAsync(c.Id);
        Assert.Equal("← B", vm.BackBreadcrumbText);

        await Run(vm.NavigateBackBoardCommand, null);
        await Run(vm.NavigateBackBoardCommand, null);
        Assert.Equal(a.Id, h.Board.ActiveBoard!.Id);
        Assert.False(vm.CanGoBackBoard);
        Assert.True(vm.CanGoForwardBoard);

        await Run(vm.NavigateForwardBoardCommand, null);
        Assert.Equal(b.Id, h.Board.ActiveBoard!.Id);
        Assert.Equal("C →", vm.ForwardBreadcrumbText);

        await vm.NavigateToBoardAsync(d.Id);
        Assert.False(vm.CanGoForwardBoard);
        Assert.Equal([a.Id, b.Id], vm.BackHistory);
    }

    [Fact]
    public async Task RapidClicks_NeverShowOnePadsCardsUnderAnotherPadsTitle()
    {
        var gate = new GatedBoardRepository.Gate();
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(inner => new GatedBoardRepository(inner, gate));
        await h.CreatePadAsync("One");
        await h.CreatePadAsync("Two");
        await h.CreatePadAsync("Three");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        Guid[] notOpen = vm.Boards.Select(p => p.Id).Where(id => id != h.Board.ActiveBoard!.Id).ToArray();
        Guid target = notOpen[0];
        Guid other = notOpen[1];

        gate.Hold(target);
        Task first = vm.NavigateToBoardAsync(target);
        await vm.NavigateToBoardAsync(other);
        gate.Release(target);
        await first;

        Assert.Equal(other, h.Board.ActiveBoard!.Id);
        Assert.Equal(other, vm.SelectedBoard!.Id);
    }

    [Fact]
    public async Task DragAndDrop_AddsToFolders_Reorders_AndUngroups()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.Workspace.CreatePadAsync("A");
        Board b = await h.Workspace.CreatePadAsync("B");
        await h.Workspace.CreateFolderAsync("Box");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        BoardFolderViewModel box = h.Folder("Box");

        var onHeader = new DropRequest(h.Row(vm.UngroupedSection, a.Id), box, DropPlacement.Into);
        Assert.True(vm.SidebarDropCommand.CanExecute(onHeader));
        Assert.False(vm.SidebarDropCommand.CanExecute(onHeader with { Placement = DropPlacement.Before }));
        await Run(vm.SidebarDropCommand, onHeader);
        Assert.Equal(["A"], h.Titles(h.Folder("Box").Section));

        await Run(vm.SidebarDropCommand, new DropRequest(h.Row(vm.UngroupedSection, b.Id), h.Row(box.Section, a.Id), DropPlacement.Before));
        Assert.Equal(["B", "A"], h.Titles(box.Section));

        await Run(vm.SidebarDropCommand, new DropRequest(h.Row(box.Section, a.Id), vm.UngroupedSection, DropPlacement.Into));
        Assert.Equal(["B"], h.Titles(box.Section));
        Assert.Equal(["A"], h.Titles(vm.UngroupedSection));
        Assert.Equal("A", (await h.ReloadAsync(a.Id)).Title);

        Assert.False(vm.SidebarDropCommand.CanExecute(new DropRequest(h.Row(vm.UngroupedSection, a.Id), h.Row(vm.UngroupedSection, a.Id), DropPlacement.After)));
    }

    [Fact]
    public async Task PadMenu_OffersEveryFolder_NewFolder_RemoveFromFolder_PinAndDelete()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Notes");
        await h.Workspace.CreateFolderAsync("One");
        await h.Workspace.CreateFolderAsync("Two");
        await h.Main.InitializeAsync();

        IReadOnlyList<SidebarAction> menu = h.Main.GetPadMenu(h.Row(h.Main.UngroupedSection, pad.Id));
        SidebarAction moveTo = menu.Single(a => a.Label == "Move to folder");
        Assert.Equal(["One", "Two", "—", "New folder…", "Remove from folder"], moveTo.Children!.Select(c => c.Label));
        Assert.False(moveTo.Children!.Single(c => c.Label == "Remove from folder").IsEnabled);
        Assert.Contains(menu, a => a.Label == "Rename" && a.Gesture == "F2");
        Assert.Contains(menu, a => a.Label == "Add to Pinned pads");
        Assert.Contains(menu, a => a.Label == "Delete pad…");

        IReadOnlyList<SidebarAction> folderMenu = h.Main.GetFolderMenu(h.Folder("One"));
        Assert.Contains(folderMenu, a => a.Label.StartsWith("Delete folder", StringComparison.Ordinal));
        Assert.Contains(folderMenu, a => a.Label == "Rename");
    }

    [Fact]
    public async Task FolderRename_CommitsWithEnter_CancelsWithEscape_AndDeleteKeepsPads()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Kept");
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Old");
        await h.Workspace.MoveBoardToFolderAsync(pad.Id, folder.Id);
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        BoardFolderViewModel folderVm = h.Folder("Old");

        vm.StartRenameFolderCommand.Execute(folderVm);
        folderVm.EditableName = "Discarded";
        vm.CancelRenameFolderCommand.Execute(folderVm);
        Assert.Equal("Old", folderVm.Name);

        vm.StartRenameFolderCommand.Execute(folderVm);
        folderVm.EditableName = "New";
        await Run(vm.CommitRenameFolderCommand, folderVm);
        Assert.Equal("New", (await h.Workspace.GetFoldersAsync()).Single().Name);

        await vm.DeleteFolderAsync(folderVm);
        Assert.Empty(vm.Folders);
        Assert.Equal(["Kept"], h.Titles(vm.UngroupedSection));
    }

    [Fact]
    public async Task CardTitleRename_EscapeRestoresTheTitle_EnterSavesIt()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.NavigateToBoardAsync(pad.Id);
        CanvasItemViewModel? card = await h.Board.CreateTextNoteWithContentAsync(0, 0, "Card", "text");
        Assert.NotNull(card);

        h.Board.BeginRenameItemCommand.Execute(card);
        Assert.True(card!.IsRenamingTitle);
        card.Title = "Typo";
        h.Board.CancelRenameItemCommand.Execute(card);
        Assert.Equal("Card", card.Title);
        Assert.False(card.IsRenamingTitle);

        h.Board.BeginRenameItemCommand.Execute(card);
        card.Title = "Renamed";
        await Run(h.Board.CommitRenameItemCommand, card);
        Assert.Equal("Renamed", card.Model.Title);
    }

    private static Task Run(System.Windows.Input.ICommand command, object? parameter) =>
        ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    /// <summary>Board repository decorator whose loads of chosen pads wait until released.</summary>
    private sealed class GatedBoardRepository(IBoardRepository inner, GatedBoardRepository.Gate gate) : IBoardRepository
    {
        public Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

        public async Task<Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default)
        {
            await gate.WaitAsync(boardId);
            return await inner.GetByIdAsync(boardId, ct);
        }

        public Task SaveAsync(Board board, CancellationToken ct = default) => inner.SaveAsync(board, ct);
        public Task DeleteAsync(Guid boardId, CancellationToken ct = default) => inner.DeleteAsync(boardId, ct);
        public Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) => inner.GetFoldersAsync(ct);
        public Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default) => inner.SaveFolderAsync(folder, ct);
        public Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default) => inner.DeleteFolderAsync(folderId, ct);
        public Task SetViewportAsync(Guid boardId, ViewportState viewport, DateTimeOffset updatedAt, CancellationToken ct = default) =>
            inner.SetViewportAsync(boardId, viewport, updatedAt, ct);

        public sealed class Gate
        {
            private readonly Dictionary<Guid, TaskCompletionSource> _held = [];

            public void Hold(Guid id) => _held[id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Release(Guid id) => _held[id].TrySetResult();

            public Task WaitAsync(Guid id) => _held.TryGetValue(id, out TaskCompletionSource? tcs) ? tcs.Task : Task.CompletedTask;
        }
    }
}
