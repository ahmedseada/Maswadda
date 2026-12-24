using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Domain.Entities;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

[Trait("Category", "Presentation")]
public sealed class PadTabsViewModelTests
{
    [Fact]
    public async Task CloseVariants_NeverClosePinnedTabs_OnlyForceCloseAllDoes_AndClosedTabsReopenInPlace()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C", "D", "E", "F");
        vm.ToggleTabPin(Tab(vm, "A"));
        vm.ToggleTabPin(Tab(vm, "B"));
        Assert.Equal(["A*", "B*", "C", "D", "E", "F"], Strip(vm));
        Assert.Equal("F", vm.ActiveOpenPad!.Pad.Title);

        await vm.CloseTabsAsync(Tab(vm, "D"), PadTabCloseKind.ToTheRight);
        Assert.Equal(["A*", "B*", "C", "D"], Strip(vm));
        Assert.Equal("D", vm.ActiveOpenPad!.Pad.Title);   // the active tab closed: the clicked tab is shown
        Assert.Equal("D", h.Board.ActiveBoard!.Title);

        await vm.CloseTabsAsync(Tab(vm, "D"), PadTabCloseKind.ToTheLeft);
        Assert.Equal(["A*", "B*", "D"], Strip(vm));

        // Ctrl+Shift+T brings them back one by one, each in its old place.
        await vm.ReopenClosedTabAsync();
        await vm.ReopenClosedTabAsync();
        await vm.ReopenClosedTabAsync();
        Assert.Equal(["A*", "B*", "C", "D", "E", "F"], Strip(vm));
        Assert.Equal("F", vm.ActiveOpenPad!.Pad.Title);

        // Close on a pinned tab (×, middle-click, Ctrl+W) keeps it and says how to close it.
        await vm.SelectTabByNumberAsync(1);
        await vm.CloseActiveTabAsync();
        await vm.CloseTabsAsync(Tab(vm, "B"), PadTabCloseKind.Close);
        Assert.Equal(6, vm.OpenPads.Count);
        Assert.Contains(h.Main.Notifications.Notifications, n => n.Title == "Pinned Tab");

        await vm.SelectTabByNumberAsync(9);
        await vm.CloseTabsAsync(Tab(vm, "E"), PadTabCloseKind.Others);
        Assert.Equal(["A*", "B*", "E"], Strip(vm));
        Assert.Equal("E", vm.ActiveOpenPad!.Pad.Title);

        await vm.CloseTabsAsync(Tab(vm, "E"), PadTabCloseKind.All);
        Assert.Equal(["A*", "B*"], Strip(vm));
        Assert.Equal("B", vm.ActiveOpenPad!.Pad.Title);

        await vm.CloseTabsAsync(Tab(vm, "A"), PadTabCloseKind.ForceAll);
        Assert.Empty(vm.OpenPads);
        Assert.True(vm.HasNoOpenTabs);
        Assert.Null(vm.ActiveOpenPad);
        Assert.Null(h.Board.ActiveBoard);
        Assert.Null(vm.CurrentPad);
        Assert.All(vm.Boards, p => Assert.False(p.IsOpenInTab));
        Assert.True(vm.CanReopenClosedTab);
        Assert.Equal(["A", "B", "E", "C", "D", "F"], vm.RecentlyClosedTabs.Select(t => t.Pad.Title));

        await vm.ReopenClosedTabAsync();
        Assert.Equal(["A*"], Strip(vm));
        Assert.Equal("A", h.Board.ActiveBoard!.Title);
    }

    [Fact]
    public async Task KeepCurrentTab_KeepsTheActiveTabInBulkCloses_AndTheMenuSaysSo()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C", "D", "E", "F");
        vm.ToggleTabPin(Tab(vm, "A"));
        vm.ToggleTabPin(Tab(vm, "B"));

        IReadOnlyList<string> labelsOff = vm.GetTabMenu(Tab(vm, "C")).Select(a => a.Label).ToList();
        Assert.Contains("Close to the right (3)", labelsOff);
        Assert.Contains("Close all (4)", labelsOff);

        vm.ToggleKeepCurrentTabCommand.Execute(null);
        Assert.True(vm.KeepCurrentTabOnBulkClose);
        IReadOnlyList<SidebarAction> menu = vm.GetTabMenu(Tab(vm, "C"));
        Assert.Contains(menu, a => a.Label == "Close to the right (keeps current) (2)");
        Assert.Contains(menu, a => a.Label == "Close all but current (3)");
        Assert.Contains(menu, a => a.Label == "Close others (keeps current) (2)");
        Assert.Contains(menu, a => a.Label == "Keep current tab open in bulk closes" && a.IsChecked);
        Assert.Contains(menu, a => a.Label == "Force close all, pinned too (6)" && a.IsEnabled);

        await Run(vm.CloseTabsCommand, new PadTabCloseRequest(Tab(vm, "C"), PadTabCloseKind.ToTheRight));
        Assert.Equal(["A*", "B*", "C", "F"], Strip(vm));
        Assert.Equal("F", vm.ActiveOpenPad!.Pad.Title);

        await Run(vm.CloseTabsCommand, new PadTabCloseRequest(Tab(vm, "C"), PadTabCloseKind.All));
        Assert.Equal(["A*", "B*", "F"], Strip(vm));

        // "Close others" from the current tab, and "Close" itself, are not changed by the choice.
        Assert.Empty(vm.PlanTabClose(Tab(vm, "F"), PadTabCloseKind.Others));
        await Run(vm.CloseActiveTabCommand, null);
        Assert.Equal(["A*", "B*"], Strip(vm));

        // Force close all ignores "keep current" too.
        await vm.CloseTabsAsync(null, PadTabCloseKind.ForceAll);
        Assert.True(vm.HasNoOpenTabs);
    }

    [Fact]
    public async Task ReopeningAClosedTab_RestoresItsPinAndBackForwardHistory()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C");
        Guid b = Tab(vm, "B").PadId;

        await vm.ActivateOpenPadAsync(Tab(vm, "C"));
        await vm.OpenPadAsync(Pad(vm, "A").Id);         // C's tab now shows A, Back = [C]
        Assert.Equal(["A", "B", "A"], Titles(vm));
        await vm.ActivateOpenPadAsync(vm.OpenPads[1]);
        vm.ToggleTabPin(vm.OpenPads[1]);                  // pin B
        Assert.Equal(["B*", "A", "A"], Strip(vm));

        await vm.CloseTabsAsync(null, PadTabCloseKind.ForceAll);
        Assert.True(vm.HasNoOpenTabs);

        await Run(vm.ReopenClosedTabCommand, null);       // B, pinned, at the front
        await Run(vm.ReopenClosedTabCommand, null);       // first A tab
        await Run(vm.ReopenClosedTabCommand, null);       // A is already open: that tab is shown, no duplicate
        Assert.Equal(["B*", "A"], Strip(vm));
        Assert.Equal(b, vm.OpenPads[0].PadId);

        // Reopen a chosen entry from the "No pad open" list keeps its history.
        await vm.CloseTabsAsync(null, PadTabCloseKind.ForceAll);
        await vm.OpenPadAsync(Pad(vm, "C").Id);
        await vm.OpenPadAsync(Pad(vm, "B").Id);
        Assert.Equal([Pad(vm, "C").Id], vm.BackHistory);
        await vm.CloseActiveTabAsync();
        ClosedTabItem item = vm.RecentlyClosedTabs.First(t => t.Pad.Title == "B" && t.Entry.Back.Count == 1);
        await Run(vm.ReopenClosedTabCommand, item);
        Assert.Equal("B", h.Board.ActiveBoard!.Title);
        Assert.Equal([Pad(vm, "C").Id], vm.BackHistory);
        Assert.True(vm.CanGoBackBoard);
    }

    [Fact]
    public async Task Reordering_KeepsPinnedAndUnpinnedTabsInTheirOwnZones()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C", "D", "E");
        vm.ToggleTabPin(Tab(vm, "A"));
        vm.ToggleTabPin(Tab(vm, "B"));

        Assert.False(vm.TabDropCommand.CanExecute(new DropRequest(Tab(vm, "C"), Tab(vm, "A"), DropPlacement.Before)));
        Assert.False(vm.TabDropCommand.CanExecute(new DropRequest(Tab(vm, "A"), Tab(vm, "D"), DropPlacement.After)));
        Assert.False(vm.MoveTab(Tab(vm, "E"), Tab(vm, "B"), after: true));

        await Run(vm.TabDropCommand, new DropRequest(Tab(vm, "E"), Tab(vm, "C"), DropPlacement.Before));
        Assert.Equal(["A*", "B*", "E", "C", "D"], Strip(vm));
        await Run(vm.TabDropCommand, new DropRequest(Tab(vm, "A"), Tab(vm, "B"), DropPlacement.After));
        Assert.Equal(["B*", "A*", "E", "C", "D"], Strip(vm));
        await Run(vm.TabDropCommand, new DropRequest(Tab(vm, "E"), PadTabDropZone.End, DropPlacement.Into));
        await Run(vm.TabDropCommand, new DropRequest(Tab(vm, "B"), PadTabDropZone.End, DropPlacement.Into));
        Assert.Equal(["A*", "B*", "C", "D", "E"], Strip(vm));
        Assert.False(vm.TabDropCommand.CanExecute(new DropRequest(Tab(vm, "E"), PadTabDropZone.End, DropPlacement.Into)));

        // Pinning moves a tab to the end of the pinned zone; unpinning to the start of the others.
        vm.ToggleTabPin(Tab(vm, "D"));
        Assert.Equal(["A*", "B*", "D*", "C", "E"], Strip(vm));
        vm.ToggleTabPin(Tab(vm, "A"));
        Assert.Equal(["B*", "D*", "A", "C", "E"], Strip(vm));
        Assert.True(Tab(vm, "A").IsFirstUnpinned);
        Assert.Equal([1, 2, 3, 4, 5], vm.OpenPads.Select(t => t.Position));

        // A sidebar pad dropped on the strip opens in a new tab there (never inside the pinned zone).
        Board f = await h.CreatePadAsync("F");
        await vm.RefreshSidebarAsync();
        PadRowViewModel row = h.Row(vm.UngroupedSection, f.Id);
        await Run(vm.TabDropCommand, new DropRequest(row, Tab(vm, "B"), DropPlacement.Before));
        Assert.Equal(["B*", "D*", "F", "A", "C", "E"], Strip(vm));
        Assert.Equal("F", vm.ActiveOpenPad!.Pad.Title);
    }

    [Fact]
    public async Task KeyboardSwitching_IsPositional_WithCtrlNumbers()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C");
        Assert.Equal("C", vm.ActiveOpenPad!.Pad.Title);

        await Run(vm.NextTabCommand, null);
        Assert.Equal("A", h.Board.ActiveBoard!.Title);
        await Run(vm.PreviousTabCommand, null);
        Assert.Equal("C", h.Board.ActiveBoard!.Title);
        await Run(vm.PreviousTabCommand, null);
        Assert.Equal("B", h.Board.ActiveBoard!.Title);

        await Run(vm.GoToTabCommand, 1);
        Assert.Equal("A", vm.ActiveOpenPad!.Pad.Title);
        await Run(vm.GoToTabCommand, 9);
        Assert.Equal("C", vm.ActiveOpenPad!.Pad.Title);
        await Run(vm.GoToTabCommand, 5);                   // no tab 5: nothing changes
        Assert.Equal("C", vm.ActiveOpenPad!.Pad.Title);
        Assert.Contains("Ctrl+2", Tab(vm, "B").HintText);
    }

    [Fact]
    public async Task Tabs_Pins_Order_ActiveTab_AndClosedTabs_SurviveARestart()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C", "D", "Gone");
        vm.ToggleTabPin(Tab(vm, "C"));
        await vm.ActivateOpenPadAsync(Tab(vm, "B"));
        await vm.OpenPadAsync(Pad(vm, "A").Id);            // B's tab shows A now, Back = [B]
        await vm.OpenPadAsync(Pad(vm, "B").Id);            // ...and back to B, Back = [B, A]
        await vm.CloseTabsAsync(Tab(vm, "D"), PadTabCloseKind.Close);
        vm.KeepCurrentTabOnBulkClose = true;
        await vm.ActivateOpenPadAsync(Tab(vm, "B"));
        Assert.Equal(["C*", "A", "B", "Gone"], Strip(vm));
        Guid gone = Tab(vm, "Gone").PadId;
        await vm.FlushTabsSaveAsync();
        await h.Workspace.DeleteBoardAsync(gone);          // deleted while the app was closed

        using MainViewModel restarted = h.CreateAnotherMainViewModel();
        await restarted.InitializeAsync();

        Assert.Equal(["C*", "A", "B"], Strip(restarted));
        Assert.Equal("B", restarted.ActiveOpenPad!.Pad.Title);
        Assert.Equal("B", restarted.Board.ActiveBoard!.Title);
        Assert.Equal([Pad(restarted, "B").Id, Pad(restarted, "A").Id], restarted.BackHistory);
        Assert.True(restarted.KeepCurrentTabOnBulkClose);
        Assert.True(restarted.CanReopenClosedTab);
        Assert.True(Pad(restarted, "A").IsOpenInTab);
        Assert.False(Pad(restarted, "D").IsOpenInTab);

        await restarted.ReopenClosedTabAsync();
        Assert.Equal(["C*", "A", "B", "D"], Strip(restarted));
    }

    [Fact]
    public async Task ClosingEveryTab_IsRestoredAsNoPadOpen_ButAFirstRunOpensTheDefaultPad()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B");
        await vm.CloseTabsAsync(null, PadTabCloseKind.ForceAll);
        await vm.FlushTabsSaveAsync();

        using MainViewModel restarted = h.CreateAnotherMainViewModel();
        await restarted.InitializeAsync();
        Assert.True(restarted.HasNoOpenTabs);
        Assert.Null(restarted.Board.ActiveBoard);
        Assert.True(restarted.CanReopenClosedTab);

        await restarted.OpenPadAsync(Pad(restarted, "A").Id);   // opening a pad from the sidebar creates a tab
        Assert.Equal(["A"], Strip(restarted));
        Assert.Equal("A", restarted.Board.ActiveBoard!.Title);
    }

    [Fact]
    public async Task RenameAndDelete_UpdateTabsLive_AndDeletingAPadClosesItsTabs()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B", "C", "D");
        vm.ToggleTabPin(Tab(vm, "A"));

        PadRowViewModel row = h.Row(vm.UngroupedSection, Tab(vm, "B").PadId);
        vm.StartRenameBoardCommand.Execute(row);
        row.EditableTitle = "Renamed";
        await Run(vm.CommitRenameBoardCommand, row);
        Assert.Equal(["A*", "Renamed", "C", "D"], Strip(vm));
        Assert.Same(vm.Boards.Single(p => p.Title == "Renamed"), vm.OpenPads[1].Pad);

        await vm.DeletePadAsync(Pad(vm, "A"));             // a pinned, inactive tab: closed, nothing else moves
        Assert.Equal(["Renamed", "C", "D"], Strip(vm));
        Assert.Equal("D", vm.ActiveOpenPad!.Pad.Title);

        await vm.DeletePadAsync(Pad(vm, "D"));             // the active tab: the neighbouring tab is shown
        Assert.Equal(["Renamed", "C"], Strip(vm));
        Assert.Equal("C", h.Board.ActiveBoard!.Title);
        Assert.False(vm.CanReopenClosedTab);               // deleted pads never go on the reopen stack

        await vm.CloseTabsAsync(Tab(vm, "C"), PadTabCloseKind.Close);
        await vm.DeletePadAsync(Pad(vm, "C"));             // a closed tab's pad: forgotten by Ctrl+Shift+T
        Assert.False(vm.CanReopenClosedTab);

        await vm.DeletePadAsync(Pad(vm, "Renamed"));       // the only tab: its pad's neighbour opens, as before tabs
        Assert.Single(vm.OpenPads);
        Assert.NotNull(h.Board.ActiveBoard);
        Assert.DoesNotContain(vm.OpenPads, t => t.Pad.Title == "Renamed");
    }

    [Fact]
    public async Task Sidebar_ClickOpensANewTab_OrGoesToTheTabThatAlreadyShowsThePad()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("A");
        Board b = await h.CreatePadAsync("B");
        Board c = await h.CreatePadAsync("C");
        Board d = await h.CreatePadAsync("D");
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(a.Id, recordHistory: false);

        await Run(vm.OpenBoardCommand, h.Row(vm.UngroupedSection, b.Id));
        Assert.Equal(["A", "B"], Strip(vm));               // a plain click opens a new tab; A stays open
        Assert.Equal("B", vm.ActiveOpenPad!.Pad.Title);
        Assert.Equal(b.Id, h.Board.ActiveBoard!.Id);

        await Run(vm.OpenBoardInNewTabCommand, h.Row(vm.UngroupedSection, c.Id));
        Assert.Equal(["A", "B", "C"], Strip(vm));
        await Run(vm.OpenBoardCommand, h.Row(vm.UngroupedSection, b.Id));
        Assert.Equal(["A", "B", "C"], Strip(vm));          // already open: its tab is focused, no duplicate
        Assert.Equal("B", vm.ActiveOpenPad!.Pad.Title);
        Assert.True(Pad(vm, "A").IsOpenInTab);
        Assert.False(Pad(vm, "D").IsOpenInTab);
        Assert.True(Pad(vm, "B").IsOpenInTab);
        Assert.True(Pad(vm, "C").IsOpenInTab);

        vm.ToggleTabPin(vm.ActiveOpenPad);
        await vm.OpenPadAsync(d.Id);                       // from a pinned tab: a new tab, the pinned one keeps B
        Assert.Equal(["B*", "D", "A", "C"], Strip(vm));
        Assert.Equal("D", vm.ActiveOpenPad!.Pad.Title);

        Assert.Equal("Open in new tab", vm.GetPadMenu(h.Row(vm.UngroupedSection, a.Id))[0].Label);
    }

    [Fact]
    public async Task ANewPad_OpensInItsOwnTab()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        MainViewModel vm = await OpenTabsAsync(h, "A", "B");

        await Run(vm.CreateBoardCommand, null);

        Assert.Equal(3, vm.OpenPads.Count);
        Assert.Equal(["A", "B"], Titles(vm).Take(2));
        Assert.Same(vm.OpenPads[2], vm.ActiveOpenPad);
    }

    [Fact]
    public async Task APortal_GoesToTheOpenTab_OrOpensInThisTabWithBack()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board c = await h.CreatePadAsync("C");
        MainViewModel vm = await OpenTabsAsync(h, "A", "B");
        Guid a = Tab(vm, "A").PadId;

        await vm.FollowPortalAsync(a);
        Assert.Equal(["A", "B"], Strip(vm));
        Assert.Equal("A", vm.ActiveOpenPad!.Pad.Title);
        Assert.Equal(a, h.Board.ActiveBoard!.Id);

        await vm.FollowPortalAsync(c.Id);
        Assert.Equal(["C", "B"], Strip(vm));
        Assert.Equal([a], vm.BackHistory);
    }

    [Fact]
    public async Task CopyPadName_RevealInSidebar_AndThePinnedTabMenu()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Work");
        Board a = await h.CreatePadAsync("Alpha_1");
        await h.Workspace.MoveBoardToFolderAsync(a.Id, folder.Id);
        await h.Workspace.SetFolderCollapsedAsync(folder.Id, true);
        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(a.Id, inNewTab: true);
        OpenPadViewModel tab = Tab(vm, "Alpha_1");

        vm.CopyPadNameCommand.Execute(tab);
        Assert.Equal("Alpha_1", h.Clipboard.LastSetText);

        vm.IsSidebarOpen = false;
        Guid? revealed = null;
        vm.PadRevealRequested += (_, id) => revealed = id;
        await Run(vm.RevealPadInSidebarCommand, tab);
        Assert.True(vm.IsSidebarOpen);
        Assert.False(h.Folder("Work").IsCollapsed);
        Assert.Equal(a.Id, revealed);

        vm.ToggleTabPin(tab);
        IReadOnlyList<SidebarAction> menu = vm.GetTabMenu(tab);
        Assert.False(menu[0].IsEnabled);
        Assert.Contains("unpin", menu[0].Label, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(menu, m => m.Label == "Unpin tab");
        Assert.Contains(vm.GetOpenTabsMenu(), m => m.Label == "Alpha_1  (pinned)" && m.IsChecked && m.Gesture == "Ctrl+1");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Creates the pads and opens each in its own tab, in order (the last one is active).</summary>
    private static async Task<MainViewModel> OpenTabsAsync(PadWorkspaceHarness h, params string[] titles)
    {
        List<Board> pads = [];
        foreach (string title in titles)
        {
            pads.Add(await h.CreatePadAsync(title));
        }

        await h.Main.InitializeAsync();
        MainViewModel vm = h.Main;
        await vm.OpenPadAsync(pads[0].Id, recordHistory: false);
        foreach (Board pad in pads.Skip(1))
        {
            await vm.OpenPadAsync(pad.Id, inNewTab: true);
        }

        Assert.Equal(titles, Titles(vm));
        return vm;
    }

    private static OpenPadViewModel Tab(MainViewModel vm, string title) => vm.OpenPads.Single(t => t.Pad.Title == title);

    private static BoardListItemViewModel Pad(MainViewModel vm, string title) => vm.Boards.Single(p => p.Title == title);

    private static IReadOnlyList<string> Titles(MainViewModel vm) => vm.OpenPads.Select(t => t.Pad.Title).ToList();

    /// <summary>Tab titles in strip order, pinned tabs marked with "*".</summary>
    private static IReadOnlyList<string> Strip(MainViewModel vm) =>
        vm.OpenPads.Select(t => t.IsPinned ? t.Pad.Title + "*" : t.Pad.Title).ToList();

    private static Task Run(System.Windows.Input.ICommand command, object? parameter) =>
        command is AsyncRelayCommand asyncCommand ? asyncCommand.ExecuteAsync(parameter) : Execute(command, parameter);

    private static Task Execute(System.Windows.Input.ICommand command, object? parameter)
    {
        command.Execute(parameter);
        return Task.CompletedTask;
    }
}
