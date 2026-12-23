using Maswadda.Application.Models;
using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

/// <summary>
/// Proves every pad edit is column-scoped: an edit can never write back a stale copy of the other fields
/// (the "grouping renames my pads" and "changing the background ungroups my pad" bugs).
/// </summary>
[Trait("Category", "Infrastructure")]
public sealed class PadEditPersistenceTests
{
    [Fact]
    public async Task Rename_ThenPinMoveAndReorder_KeepsTheNewTitle()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Board 3");
        Board other = await h.CreatePadAsync("Other");
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Work");

        await h.Workspace.RenameBoardAsync(pad.Id, "Roadmap");
        await h.Workspace.SetBoardPinnedAsync(pad.Id, true);
        await h.Workspace.MoveBoardToFolderAsync(pad.Id, folder.Id);
        await h.Workspace.MovePadAsync(other.Id, PadSectionRef.Folder(folder.Id), pad.Id, placeAfter: false);
        await h.Workspace.MovePadWithinSectionAsync(pad.Id, PadSectionRef.Folder(folder.Id), -1);

        Board reloaded = await h.ReloadAsync(pad.Id);
        Assert.Equal("Roadmap", reloaded.Title);
        Assert.True(reloaded.IsPinned);
        Assert.Equal(folder.Id, reloaded.FolderId);
        Assert.Equal("Other", (await h.ReloadAsync(other.Id)).Title);
    }

    [Fact]
    public async Task BackgroundLineNumbersGridAndViewport_KeepFolderPinSortAndTitle()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Sketches");
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Design");
        await h.Workspace.MoveBoardToFolderAsync(pad.Id, folder.Id);
        await h.Workspace.SetBoardPinnedAsync(pad.Id, true);
        await h.Workspace.MovePadWithinSectionAsync(pad.Id, PadSectionRef.Pinned, 0);
        int sortBefore = (await h.ReloadAsync(pad.Id)).SortOrder;

        await h.Workspace.SetCanvasBackgroundAsync(pad.Id, "GraphPaper");
        await h.Workspace.SetShowCodeLineNumbersAsync(pad.Id, false);
        await h.Workspace.SetGridSnapAsync(pad.Id, true);
        await h.Workspace.SaveViewportAsync(pad.Id, ViewportState.Create(120, -40, 1.5));

        Board reloaded = await h.ReloadAsync(pad.Id);
        Assert.Equal("GraphPaper", reloaded.CanvasBackgroundStyle);
        Assert.False(reloaded.ShowCodeLineNumbers);
        Assert.True(reloaded.IsGridSnapEnabled);
        Assert.Equal(1.5, reloaded.Viewport.Zoom, 3);
        Assert.Equal(folder.Id, reloaded.FolderId);
        Assert.True(reloaded.IsPinned);
        Assert.Equal(sortBefore, reloaded.SortOrder);
        Assert.Equal("Sketches", reloaded.Title);
    }

    [Fact]
    public async Task Reordering_NeverTouchesTitlesOrOtherColumns()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        List<Board> pads = [];
        foreach (string title in new[] { "Alpha", "Beta", "Gamma", "Delta" })
        {
            Board pad = await h.CreatePadAsync(title);
            await h.Workspace.SetCanvasBackgroundAsync(pad.Id, $"bg-{title}");
            pads.Add(pad);
        }

        await h.Workspace.RenameBoardAsync(pads[2].Id, "Gamma renamed");
        Assert.True(await h.Workspace.MovePadWithinSectionAsync(pads[2].Id, PadSectionRef.Ungrouped, 1));
        Assert.True(await h.Workspace.MovePadAsync(pads[0].Id, PadSectionRef.Ungrouped, pads[3].Id, placeAfter: true));

        foreach (Board pad in pads)
        {
            Board reloaded = await h.ReloadAsync(pad.Id);
            Assert.Equal(pad.Id == pads[2].Id ? "Gamma renamed" : pad.Title, reloaded.Title);
            Assert.Equal(pad.Id == pads[2].Id ? "bg-Gamma" : $"bg-{pad.Title}", reloaded.CanvasBackgroundStyle);
            Assert.Null(reloaded.FolderId);
            Assert.False(reloaded.IsPinned);
        }
    }

    [Fact]
    public async Task AStaleCopyOfAPad_CannotRevertARenameMadeElsewhere()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Board 1");
        Board staleCopy = await h.ReloadAsync(pad.Id);

        await h.Workspace.RenameBoardAsync(pad.Id, "Fresh name");
        // Edits made through the old copy's id go through targeted updates and keep the new name.
        await h.Workspace.SaveViewportAsync(staleCopy.Id, ViewportState.Create(5, 5, 1));
        await h.Workspace.SetBoardPinnedAsync(staleCopy.Id, true);
        await h.Workspace.MovePadWithinSectionAsync(staleCopy.Id, PadSectionRef.Pinned, 1);

        Assert.Equal("Fresh name", (await h.ReloadAsync(pad.Id)).Title);
    }

    [Fact]
    public async Task MovePad_PlacesPadsAndKeepsPinnedPadsInTheirFolder()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board a = await h.CreatePadAsync("A");
        Board b = await h.CreatePadAsync("B");
        Board c = await h.CreatePadAsync("C");
        BoardFolder folder = await h.Workspace.CreateFolderAsync("Group");

        await h.Workspace.MovePadAsync(a.Id, PadSectionRef.Folder(folder.Id));
        await h.Workspace.MovePadAsync(b.Id, PadSectionRef.Folder(folder.Id), a.Id, placeAfter: false);
        await h.Workspace.SetBoardPinnedAsync(c.Id, true);
        await h.Workspace.MovePadAsync(c.Id, PadSectionRef.Folder(folder.Id), a.Id, placeAfter: true);

        IReadOnlyList<Board> all = await h.Workspace.GetBoardsAsync();
        HashSet<Guid> folders = [folder.Id];
        Assert.Equal(["B", "A", "C"], Section(all, PadSectionRef.Folder(folder.Id), folders));
        Assert.Equal(["C"], Section(all, PadSectionRef.Pinned, folders));
        Assert.Empty(Section(all, PadSectionRef.Ungrouped, folders));

        await h.Workspace.MovePadAsync(b.Id, PadSectionRef.Ungrouped);
        Assert.Null((await h.ReloadAsync(b.Id)).FolderId);
    }

    [Fact]
    public async Task Folders_ReorderRenameCollapse_AndDeleteKeepsPads()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        BoardFolder one = await h.Workspace.CreateFolderAsync("One");
        BoardFolder two = await h.Workspace.CreateFolderAsync("Two");
        BoardFolder three = await h.Workspace.CreateFolderAsync("Three");
        Board pad = await h.CreatePadAsync("Inside");
        await h.Workspace.MoveBoardToFolderAsync(pad.Id, two.Id);

        Assert.True(await h.Workspace.MoveFolderAsync(three.Id, one.Id, placeAfter: false));
        Assert.True(await h.Workspace.MoveFolderByAsync(one.Id, 1));
        await h.Workspace.RenameFolderAsync(two.Id, "Second");
        await h.Workspace.SetFolderCollapsedAsync(two.Id, true);

        IReadOnlyList<BoardFolder> folders = Maswadda.Application.Services.PadOrdering.SortFolders(await h.Workspace.GetFoldersAsync(), f => f);
        Assert.Equal(["Three", "Second", "One"], folders.Select(f => f.Name));
        Assert.True(folders.Single(f => f.Id == two.Id).IsCollapsed);

        await h.Workspace.DeleteFolderAsync(two.Id);
        Board kept = await h.ReloadAsync(pad.Id);
        Assert.Equal("Inside", kept.Title);
        Assert.Null(kept.FolderId);
    }

    [Fact]
    public async Task CreatePad_GoesToTheTopOfItsSection()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await h.CreatePadAsync("Old 1");
        await h.CreatePadAsync("Old 2");
        Board created = await h.Workspace.CreatePadAsync("New");

        IReadOnlyList<Board> all = await h.Workspace.GetBoardsAsync();
        Assert.Equal("New", Section(all, PadSectionRef.Ungrouped, new HashSet<Guid>())[0]);
        Assert.Equal(created.Id, all.MinBy(b => b.SortOrder)!.Id);
    }

    private static IReadOnlyList<string> Section(IReadOnlyList<Board> all, PadSectionRef section, IReadOnlySet<Guid> folders) =>
        Maswadda.Application.Services.PadOrdering.PadsInSection(all, b => b, section, folders).Select(b => b.Title).ToList();
}
