using Maswadda.Application.Models;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class PadOrderingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReorderSection_PoursMembersIntoTheirOwnSlots_AndLeavesEveryOtherPadInPlace()
    {
        // Global order: a(0) x(1) b(2) y(3) c(4); section = {a, b, c}; others x, y.
        Board a = Pad("a", 0), x = Pad("x", 1), b = Pad("b", 2), y = Pad("y", 3), c = Pad("c", 4);
        Board[] all = [a, x, b, y, c];

        IReadOnlyList<SortOrderAssignment> changes = PadOrdering.ReorderSection(all, [c.Id, a.Id, b.Id]);

        Assert.Equal([c.Id, x.Id, a.Id, y.Id, b.Id], Apply(all, changes));
        Assert.DoesNotContain(changes, ch => ch.Id == x.Id || ch.Id == y.Id);
    }

    [Fact]
    public void ReorderSection_WithTiedSortOrders_ProducesDistinctOrdersSoMovesAreVisible()
    {
        Board a = Pad("a", 0, T0.AddMinutes(3)), b = Pad("b", 0, T0.AddMinutes(2)), c = Pad("c", 0, T0.AddMinutes(1));
        Board[] all = [a, b, c];

        IReadOnlyList<SortOrderAssignment> changes = PadOrdering.ReorderSection(all, [b.Id, a.Id, c.Id]);

        Assert.Equal([b.Id, a.Id, c.Id], Apply(all, changes));
        Dictionary<Guid, int> orders = all.ToDictionary(p => p.Id, p => p.SortOrder);
        foreach (SortOrderAssignment change in changes)
        {
            orders[change.Id] = change.SortOrder;
        }

        Assert.Equal(3, orders.Values.Distinct().Count());
    }

    [Fact]
    public void PlaceNextTo_And_MoveBy_ReorderIds()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        Assert.Equal([b, a, c], PadOrdering.PlaceNextTo([a, b, c], b, a, after: false));
        Assert.Equal([b, c, a], PadOrdering.PlaceNextTo([a, b, c], a, c, after: true));
        Assert.Equal([b, c, a], PadOrdering.PlaceNextTo([b, c], a, anchor: null, after: false));
        Assert.Equal([a, b, c], PadOrdering.PlaceNextTo([a, b, c], b, b, after: true));

        Assert.Equal([b, a, c], PadOrdering.MoveBy([a, b, c], b, -1));
        Assert.Null(PadOrdering.MoveBy([a, b, c], a, -1));
        Assert.Null(PadOrdering.MoveBy([a, b, c], Guid.NewGuid(), 1));
    }

    [Fact]
    public void IsInSection_PinnedPadsStayInTheirHome_AndDanglingFoldersCountAsUngrouped()
    {
        Guid folder = Guid.NewGuid();
        var folders = new HashSet<Guid> { folder };
        Board pinnedInFolder = Board.Create("p", null, T0, folderId: folder, isPinned: true);
        Board dangling = Board.Create("d", null, T0, folderId: Guid.NewGuid());

        Assert.True(PadOrdering.IsInSection(pinnedInFolder, PadSectionRef.Pinned, folders));
        Assert.True(PadOrdering.IsInSection(pinnedInFolder, PadSectionRef.Folder(folder), folders));
        Assert.False(PadOrdering.IsInSection(pinnedInFolder, PadSectionRef.Ungrouped, folders));
        Assert.True(PadOrdering.IsInSection(dangling, PadSectionRef.Ungrouped, folders));
    }

    [Fact]
    public void ApplySort_ByNameOrRecentlyEdited_ElseKeepsManualOrder()
    {
        (string Name, int Age)[] manual = [("beta", 2), ("Alpha", 3), ("gamma", 1)];
        Func<(string Name, int Age), DateTimeOffset> edited = p => T0.AddDays(-p.Age);

        Assert.Equal(manual, PadOrdering.ApplySort(manual, PadSortMode.Manual, p => p.Name, edited));
        Assert.Equal(["Alpha", "beta", "gamma"], PadOrdering.ApplySort(manual, PadSortMode.Name, p => p.Name, edited).Select(p => p.Name));
        Assert.Equal(["gamma", "beta", "Alpha"], PadOrdering.ApplySort(manual, PadSortMode.RecentlyEdited, p => p.Name, edited).Select(p => p.Name));
    }

    [Fact]
    public void NextDefaultPadTitle_FillsTheFirstGap()
    {
        Assert.Equal("Pad 1", PadOrdering.NextDefaultPadTitle([]));
        Assert.Equal("Pad 2", PadOrdering.NextDefaultPadTitle(["Pad 1", "Pad 3"]));
        Assert.Equal("Pad 3", PadOrdering.NextDefaultPadTitle(["pad 1", "Pad 2 ", "Notes"]));
    }

    private static IReadOnlyList<Guid> Apply(IReadOnlyList<Board> all, IReadOnlyList<SortOrderAssignment> changes)
    {
        foreach (SortOrderAssignment change in changes)
        {
            all.Single(p => p.Id == change.Id).SetSortOrder(change.SortOrder, T0);
        }

        return PadOrdering.SortPads(all, p => p).Select(p => p.Id).ToList();
    }

    private static Board Pad(string title, int sortOrder, DateTimeOffset? created = null) =>
        Board.Create(title, null, created ?? T0, sortOrder: sortOrder);
}
