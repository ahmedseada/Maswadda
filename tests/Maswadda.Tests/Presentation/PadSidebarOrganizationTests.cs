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

/// <summary>Sidebar organisation: per-section sort (remembered), collapse, task badges and summary, open pads with their own history.</summary>
[Trait("Category", "Presentation")]
public sealed class PadSidebarOrganizationTests
{
    [Fact]
    public async Task SectionSort_ByNameAndRecentlyEdited_IsRememberedAfterRestart()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await h.Workspace.CreatePadAsync("Charlie");
        await h.Workspace.CreatePadAsync("alpha");
        await h.Workspace.CreatePadAsync("Bravo");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        Assert.Equal(["Bravo", "alpha", "Charlie"], h.Titles(vm.UngroupedSection));

        await Run(vm.SetGroupSortCommand, new SidebarSortChoice(vm.UngroupedSection, PadSortMode.Name));
        Assert.Equal(["alpha", "Bravo", "Charlie"], h.Titles(vm.UngroupedSection));
        await Run(vm.ToggleGroupCollapsedCommand, vm.FoldersGroup);

        using MainViewModel restarted = h.CreateAnotherMainViewModel();
        await restarted.InitializeAsync();
        Assert.Equal(PadSortMode.Name, restarted.UngroupedSection.SortMode);
        Assert.True(restarted.FoldersGroup.IsCollapsed);
        Assert.Equal(["alpha", "Bravo", "Charlie"], restarted.UngroupedSection.Rows.Select(r => r.Pad.Title));
    }

    [Fact]
    public async Task AutoSortedSection_DisablesManualMoves_AndDropsOnlyChangeMembership()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board b = await h.Workspace.CreatePadAsync("B");
        Board a = await h.Workspace.CreatePadAsync("A");
        await h.Workspace.CreateFolderAsync("Box");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await Run(vm.SetGroupSortCommand, new SidebarSortChoice(vm.FoldersGroup, PadSortMode.Name));
        await Run(vm.MoveBoardToFolderCommand, new PadFolderMove(vm.Boards.Single(p => p.Id == a.Id), h.Folder("Box")));

        IReadOnlyList<SidebarAction> menu = vm.GetPadMenu(h.Row(h.Folder("Box").Section, a.Id));
        Assert.False(menu.Single(m => m.Label == "Move up").IsEnabled);

        await Run(vm.SidebarDropCommand, new DropRequest(h.Row(vm.UngroupedSection, b.Id), h.Row(h.Folder("Box").Section, a.Id), DropPlacement.Before));
        Assert.Equal(["A", "B"], h.Titles(h.Folder("Box").Section));
    }

    [Fact]
    public async Task TaskBadges_AndTheTasksSummary_CountOpenAndDoneTasksOnEveryPad()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board busy = await h.CreatePadAsync("Busy");
        Board quiet = await h.CreatePadAsync("Quiet");
        ICanvasItemRepository items = h.Items;
        DateTimeOffset now = h.Clock.UtcNow;
        CanvasItem open1 = Card(busy.Id, "todo 1", now);
        CanvasItem open2 = Card(busy.Id, "todo 2", now);
        CanvasItem done = Card(busy.Id, "done", now);
        open1.SetTask(true, now);
        open2.SetTask(true, now);
        done.SetTaskDone(true, now);
        await items.SaveBatchAsync([open1, open2, done, Card(quiet.Id, "note", now)]);

        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(quiet.Id);

        BoardListItemViewModel busyPad = vm.Boards.Single(p => p.Id == busy.Id);
        Assert.Equal(2, busyPad.OpenTaskCount);
        Assert.True(busyPad.HasOpenTasks);
        Assert.False(vm.Boards.Single(p => p.Id == quiet.Id).HasOpenTasks);
        Assert.Equal("2 open · 1 done", vm.TasksSummaryText);

        await Run(vm.OpenTasksDashboardCommand, null);
        Assert.Equal(busy.Id, h.Board.ActiveBoard!.Id);
    }

    [Fact]
    public async Task OpenPads_EachKeepItsOwnHistory_AndDeletingAPadMovesItsOpenInstances()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("A");
        Board b = await h.CreatePadAsync("B");
        Board c = await h.CreatePadAsync("C");
        Board d = await h.CreatePadAsync("D");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(a.Id, recordHistory: false);
        await vm.OpenPadAsync(b.Id);
        OpenPadViewModel first = vm.ActiveOpenPad!;

        await vm.OpenPadAsync(c.Id, inNewTab: true);
        OpenPadViewModel second = vm.ActiveOpenPad!;
        Assert.NotSame(first, second);
        Assert.Equal(2, vm.OpenPads.Count);
        Assert.False(vm.CanGoBackBoard);
        await vm.OpenPadAsync(d.Id);
        Assert.Equal([c.Id], vm.BackHistory);

        await vm.ActivateOpenPadAsync(first);
        Assert.Equal(b.Id, h.Board.ActiveBoard!.Id);
        Assert.Equal([a.Id], vm.BackHistory);

        await vm.OpenPadAsync(d.Id, inNewTab: true);
        Assert.Same(second, vm.ActiveOpenPad);

        await vm.DeletePadAsync(vm.Boards.Single(p => p.Id == d.Id));
        Assert.NotEqual(d.Id, h.Board.ActiveBoard!.Id);
        Assert.DoesNotContain(vm.OpenPads, t => t.PadId == d.Id);

        // Deleting the active tab's pad closed that tab and showed the other one; closing the last tab shows
        // "No pad open" (see PadTabsViewModelTests for every close variant).
        Assert.Single(vm.OpenPads);
        await vm.CloseOpenPadAsync(vm.ActiveOpenPad!);
        Assert.Empty(vm.OpenPads);
        Assert.True(vm.HasNoOpenTabs);
        Assert.Null(h.Board.ActiveBoard);
    }

    [Fact]
    public async Task RenamingAPad_UpdatesEveryPlaceItIsShown()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Draft");
        await h.Workspace.SetBoardPinnedAsync(pad.Id, true);
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(pad.Id);

        PadRowViewModel row = h.Row(vm.PinnedSection, pad.Id);
        vm.StartRenameBoardCommand.Execute(row);
        row.EditableTitle = "Final plan";
        await Run(vm.CommitRenameBoardCommand, row);

        Assert.Equal("Final plan", vm.ActiveOpenPad!.Pad.Title);
        Assert.Equal("Final plan", h.Row(vm.UngroupedSection, pad.Id).Pad.Title);
        Assert.Equal("FP", vm.SelectedBoard!.ShortBadge);
    }

    private static CanvasItem Card(Guid boardId, string title, DateTimeOffset now) =>
        CanvasItem.Create(boardId, CanvasItemType.Text, title, CanvasRect.Create(0, 0, 200, 120), StorageMode.Inline, now, "text");

    private static Task Run(System.Windows.Input.ICommand command, object? parameter) =>
        ((AsyncRelayCommand)command).ExecuteAsync(parameter);
}
