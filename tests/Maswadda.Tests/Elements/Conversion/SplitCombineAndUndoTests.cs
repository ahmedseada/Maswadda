using Maswadda.Application.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements.Conversion;

[Trait("Category", "Conversion")]
public sealed class SplitCombineAndUndoTests
{
    private readonly ConversionTestKit _kit = new();

    [Fact]
    public void Split_ByLine_LaysPiecesOutInAColumnBesideTheSource_AndConnectsThem()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "alpha\nbeta\ngamma", x: 100, y: 50, width: 280, height: 170);
        ConversionPlan plan = _kit.Service.PlanSplit(note, new ConversionBoardContext([], 7), new SplitOptions(SplitMode.Lines));

        Assert.True(plan.Succeeded, plan.FailureReason);
        Assert.Equal("Split into 3 cards", plan.Summary);
        IReadOnlyList<CanvasItem> pieces = plan.Change.AddedItems;
        Assert.Equal(["alpha", "beta", "gamma"], pieces.Select(p => p.TextContent));
        Assert.All(pieces, p => Assert.Equal(100 + 280 + CardLayout.OffsetFromSource, p.Bounds.X));
        Assert.Equal(50, pieces[0].Bounds.Y);
        Assert.Equal(pieces[0].Bounds.Bottom + CardLayout.Gap, pieces[1].Bounds.Y);
        Assert.Equal([7, 8, 9], pieces.Select(p => p.ZIndex));
        Assert.All(pieces, p => Assert.Equal("#FEF3C7", p.BackgroundColor));
        Assert.Equal(3, plan.Change.AddedConnections.Count);
        Assert.All(plan.Change.AddedConnections, c => Assert.Equal(note.Id, c.SourceItemId));
        Assert.Empty(plan.Change.RemovedItems);
    }

    [Fact]
    public void Split_WrapsIntoANewColumn_AfterSixPieces()
    {
        CanvasItem list = _kit.Card(CanvasItemType.BulletList, string.Join('\n', Enumerable.Range(1, 8).Select(i => $"item {i}")));
        IReadOnlyList<CanvasItem> pieces = _kit.Service.PlanSplit(list, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Lines)).Change.AddedItems;
        Assert.Equal(8, pieces.Count);
        Assert.Equal(pieces[0].Bounds.X, pieces[5].Bounds.X);
        Assert.True(pieces[6].Bounds.X > pieces[5].Bounds.Right);
        Assert.Equal(pieces[0].Bounds.Y, pieces[6].Bounds.Y);
    }

    [Fact]
    public void Split_TaskList_MakesTaskCards_WithTheirTickState()
    {
        CanvasItem tasks = _kit.Card(CanvasItemType.TaskList, "[x] done thing\n[ ] open thing");
        IReadOnlyList<CanvasItem> pieces = _kit.Service.PlanSplit(tasks, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Lines)).Change.AddedItems;
        Assert.All(pieces, p => Assert.Equal(CanvasItemType.Text, p.ItemType));
        Assert.Equal(["done thing", "open thing"], pieces.Select(p => p.TextContent));
        Assert.All(pieces, p => Assert.True(p.IsTask));
        Assert.Equal([true, false], pieces.Select(p => p.IsTaskDone));
    }

    [Fact]
    public void Split_ByItem_KeepsSubtrees_AsCardsOfTheSameType()
    {
        CanvasItem tree = _kit.Card(CanvasItemType.TreeView, "Home\n  milk\n  eggs\nWork\n  fix bug\nLone");
        IReadOnlyList<CanvasItem> pieces = _kit.Service.PlanSplit(tree, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Items)).Change.AddedItems;
        Assert.Equal([CanvasItemType.TreeView, CanvasItemType.TreeView, CanvasItemType.Text], pieces.Select(p => p.ItemType));
        Assert.Equal("Home\n  milk\n  eggs", pieces[0].TextContent);
        Assert.Equal("Home", pieces[0].Title);
        Assert.Equal("Lone", pieces[2].TextContent);
    }

    [Fact]
    public void Split_ByParagraph_UsesHeadingsAsTitles()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "# Intro\nFirst paragraph.\n\n# Steps\n- one\n- two");
        IReadOnlyList<CanvasItem> pieces = _kit.Service.PlanSplit(note, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Paragraphs)).Change.AddedItems;
        Assert.Equal(["Intro", "Steps"], pieces.Select(p => p.Title));
        Assert.Equal("First paragraph.", pieces[0].TextContent);
    }

    [Fact]
    public void Split_EachLineAsChosenType_FallsBackToNotes_WithWarning()
    {
        CanvasItem list = _kit.Card(CanvasItemType.BulletList, "25 min\nnot a duration");
        ConversionPlan plan = _kit.Service.PlanSplit(list, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Lines, CanvasItemType.Timer));
        Assert.Equal([CanvasItemType.Timer, CanvasItemType.Text], plan.Change.AddedItems.Select(p => p.ItemType));
        Assert.Contains(plan.Warnings, w => w.Contains("can't become a Timer", StringComparison.Ordinal));
    }

    [Fact]
    public void Split_SingleLine_IsRefusedWithReason()
    {
        ConversionPlan plan = _kit.Service.PlanSplit(_kit.Card(CanvasItemType.Text, "only one line"), new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Lines));
        Assert.False(plan.Succeeded);
        Assert.Equal("The card has a single line.", plan.FailureReason);
    }

    [Fact]
    public void Split_ReplacingTheSource_RepointsItsConnectionsToEveryPiece()
    {
        CanvasItem left = _kit.Card(CanvasItemType.Text, "left");
        CanvasItem source = _kit.Card(CanvasItemType.BulletList, "a\nb");
        CanvasItem right = _kit.Card(CanvasItemType.Text, "right");
        CanvasConnection incoming = CanvasConnection.Create(_kit.BoardId, left.Id, source.Id, _kit.Clock.UtcNow, "feeds");
        CanvasConnection outgoing = CanvasConnection.Create(_kit.BoardId, source.Id, right.Id, _kit.Clock.UtcNow);

        ConversionPlan plan = _kit.Service.PlanSplit(source, new ConversionBoardContext([incoming, outgoing], 0), new SplitOptions(SplitMode.Lines, KeepSource: false));
        Assert.Equal([source.Id], plan.Change.RemovedItems.Select(i => i.Id));
        Assert.Equal(2, plan.Change.RemovedConnections.Count);
        List<Guid> pieces = plan.Change.AddedItems.Select(p => p.Id).ToList();
        Assert.Equal(4, plan.Change.AddedConnections.Count);
        Assert.All(pieces, p => Assert.Contains(plan.Change.AddedConnections, c => c.SourceItemId == left.Id && c.TargetItemId == p && c.Label == "feeds"));
        Assert.All(pieces, p => Assert.Contains(plan.Change.AddedConnections, c => c.SourceItemId == p && c.TargetItemId == right.Id));
        Assert.Equal(source.Bounds.X, plan.Change.AddedItems[0].Bounds.X);
    }

    [Fact]
    public void Combine_FollowsReadingOrder_AndRepointsConnections()
    {
        CanvasItem third = _kit.Card(CanvasItemType.Text, "third", x: 0, y: 400);
        CanvasItem second = _kit.Card(CanvasItemType.Text, "second", x: 400, y: 10);
        CanvasItem first = _kit.Card(CanvasItemType.Text, "first", x: 0, y: 0);
        CanvasItem outside = _kit.Card(CanvasItemType.Text, "outside", x: 900, y: 0);
        CanvasConnection internalLine = CanvasConnection.Create(_kit.BoardId, first.Id, second.Id, _kit.Clock.UtcNow);
        CanvasConnection a = CanvasConnection.Create(_kit.BoardId, outside.Id, first.Id, _kit.Clock.UtcNow);
        CanvasConnection b = CanvasConnection.Create(_kit.BoardId, outside.Id, third.Id, _kit.Clock.UtcNow);

        ConversionPlan plan = _kit.Service.PlanCombine([third, second, first], CanvasItemType.TaskList, new ConversionBoardContext([internalLine, a, b], 5));
        Assert.True(plan.Succeeded, plan.FailureReason);
        CanvasItem combined = Assert.Single(plan.Change.AddedItems);
        Assert.Equal("[ ] first\n[ ] second\n[ ] third", combined.TextContent);
        Assert.Equal(0, combined.Bounds.X);
        Assert.Equal(0, combined.Bounds.Y);
        Assert.Equal(3, plan.Change.RemovedItems.Count);
        Assert.Equal(3, plan.Change.RemovedConnections.Count);
        CanvasConnection moved = Assert.Single(plan.Change.AddedConnections);
        Assert.Equal((outside.Id, combined.Id), (moved.SourceItemId, moved.TargetItemId));
    }

    [Fact]
    public void Combine_TaskCards_KeepTheirTickState_AndKeepOriginalsLeavesThem()
    {
        CanvasItem done = _kit.Card(CanvasItemType.Text, "ship it", y: 0, isTask: true, isDone: true);
        CanvasItem open = _kit.Card(CanvasItemType.Text, "test it", y: 300, isTask: true);
        ConversionPlan plan = _kit.Service.PlanCombine([done, open], CanvasItemType.TaskList, new ConversionBoardContext([], 0), new CombineOptions(KeepOriginals: true));
        Assert.Equal("[x] ship it\n[ ] test it", plan.Change.AddedItems[0].TextContent);
        Assert.Empty(plan.Change.RemovedItems);
        Assert.Empty(plan.Change.RemovedConnections);
    }

    [Fact]
    public void Combine_TitledNotes_IntoTree_NestsLinesUnderTitles()
    {
        CanvasItem a = _kit.Card(CanvasItemType.Text, "milk\neggs", "Shopping", y: 0);
        CanvasItem b = _kit.Card(CanvasItemType.Text, "fix bug", "Work", y: 300);
        CanvasItem tree = _kit.Service.PlanCombine([a, b], CanvasItemType.TreeView, new ConversionBoardContext([], 0)).Change.AddedItems[0];
        Assert.Equal("Shopping\n  milk\n  eggs\nfix bug", tree.TextContent);
    }

    [Fact]
    public void Combine_TwoNotes_IntoTextDiff()
    {
        CanvasItem draft = _kit.Card(CanvasItemType.Text, "Hello world", "Draft", x: 0);
        CanvasItem final = _kit.Card(CanvasItemType.Text, "Hello brave world", "Final", x: 400);
        CanvasItem diff = _kit.Service.PlanCombine([draft, final], CanvasItemType.TextDiff, new ConversionBoardContext([], 0)).Change.AddedItems[0];
        TextDiffElementCore core = TextDiffElementCore.Load(diff.TextContent);
        Assert.Equal(("Draft", "Hello world"), (core.LeftLabel, core.Left));
        Assert.Equal(("Final", "Hello brave world"), (core.RightLabel, core.Right));
        Assert.False(_kit.Service.EvaluateCombine([draft, final, _kit.Card(CanvasItemType.Text, "x", y: 900)], CanvasItemType.TextDiff).IsAvailable);
    }

    [Fact]
    public void Combine_Tables_StacksRows_UnderOneHeader()
    {
        string t1 = new TableElementCore(new TableElementData { Cells = [["Fruit", "Qty"], ["Apple", "3"]] }).Save();
        string t2 = new TableElementCore(new TableElementData { Cells = [["Fruit", "Qty"], ["Pear", "5"]] }).Save();
        CanvasItem combined = _kit.Service.PlanCombine([_kit.Card(CanvasItemType.Table, t1, y: 0), _kit.Card(CanvasItemType.Table, t2, y: 300)], CanvasItemType.Table, new ConversionBoardContext([], 0)).Change.AddedItems[0];
        TableElementCore table = TableElementCore.Load(combined.TextContent);
        Assert.Equal(3, table.RowCount);
        Assert.Equal("Pear", table.GetCell(2, 0));
    }

    [Fact]
    public void ConvertInPlace_KeepsIdTitleColoursTaskAndFoldState()
    {
        CanvasItem note = CanvasItem.Create(_kit.BoardId, CanvasItemType.Text, "Shopping", CanvasRect.Create(10, 20, 280, 170), StorageMode.Inline, _kit.Clock.UtcNow,
            textContent: "milk\neggs", accentColor: "#123456", textColor: "#111111", backgroundColor: "#FEF3C7", borderColor: "#3B82F6",
            isCollapsed: true, isTask: true, isTaskDone: true, fontFamily: "Georgia", isBold: true);
        ConversionPlan plan = _kit.Service.PlanConvert([note], CanvasItemType.TaskList);
        CardUpdate update = Assert.Single(plan.Change.UpdatedItems);
        CanvasItem after = update.After;
        Assert.Equal(note.Id, after.Id);
        Assert.Equal(CanvasItemType.TaskList, after.ItemType);
        Assert.Equal("[ ] milk\n[ ] eggs", after.TextContent);
        Assert.Equal(("Shopping", "#123456", "#111111", "#FEF3C7", "#3B82F6"), (after.Title, after.AccentColor, after.TextColor, after.BackgroundColor, after.BorderColor));
        Assert.True(after.IsCollapsed && after.IsTask && after.IsTaskDone && after.IsBold);
        Assert.Equal("Georgia", after.FontFamily);
        Assert.Equal((10d, 20d), (after.Bounds.X, after.Bounds.Y));
        Assert.Equal(CanvasItemType.Text, update.Before.ItemType);
    }

    [Fact]
    public void ConvertInPlace_GenericTitle_TakesTheSuggestedOne()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "https://github.com", "Note");
        CanvasItem after = _kit.Service.PlanConvert([note], CanvasItemType.Link).Change.UpdatedItems[0].After;
        Assert.Equal("github.com", after.Title);
    }

    [Fact]
    public void SelectedLines_BecomeANewCard_LeavingALinkBehind()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "Intro\n- buy milk\n- call mom\nOutro", x: 0, y: 0);
        int start = note.TextContent!.IndexOf("- buy", StringComparison.Ordinal);
        int length = "- buy milk\n- call mom".Length;
        ConversionPlan plan = _kit.Service.PlanSelection(note, start, length, CanvasItemType.TaskList, new ConversionBoardContext([], 3));

        Assert.True(plan.Succeeded, plan.FailureReason);
        CanvasItem created = Assert.Single(plan.Change.AddedItems);
        Assert.Equal("[ ] buy milk\n[ ] call mom", created.TextContent);
        Assert.Equal($"Intro\n↗ {created.Title}\nOutro", plan.Change.UpdatedItems[0].After.TextContent);
        CanvasConnection link = Assert.Single(plan.Change.AddedConnections);
        Assert.Equal((note.Id, created.Id), (link.SourceItemId, link.TargetItemId));

        ConversionPlan copy = _kit.Service.PlanSelection(note, start, length, CanvasItemType.BulletList, new ConversionBoardContext([], 3), new SelectionOptions(MoveOutOfSource: false, LeaveLink: false));
        Assert.Empty(copy.Change.UpdatedItems);
        Assert.Empty(copy.Change.AddedConnections);
    }

    [Fact]
    public async Task EveryOperation_IsUndoneByItsInverse_InOneStep()
    {
        var items = new InMemoryCanvasItemRepository();
        var connections = new InMemoryConnectionRepository();
        CanvasItem a = _kit.Card(CanvasItemType.Text, "one\ntwo", "A", y: 0);
        CanvasItem b = _kit.Card(CanvasItemType.TaskList, "[x] t", "B", y: 300);
        CanvasItem c = _kit.Card(CanvasItemType.Text, "other", "C", x: 900);
        CanvasConnection ab = CanvasConnection.Create(_kit.BoardId, a.Id, b.Id, _kit.Clock.UtcNow);
        CanvasConnection ca = CanvasConnection.Create(_kit.BoardId, c.Id, a.Id, _kit.Clock.UtcNow);
        await items.SaveBatchAsync([a, b, c]);
        await connections.SaveAsync(ab);
        await connections.SaveAsync(ca);
        string before = await Describe(items, connections);

        var board = new ConversionBoardContext([ab, ca], 10);
        ConversionPlan[] plans =
        [
            _kit.Service.PlanConvert([a, b], CanvasItemType.BulletList),
            _kit.Service.PlanCombine([a, b], CanvasItemType.Table, board),
            _kit.Service.PlanSplit(a, board, new SplitOptions(SplitMode.Lines)),
            _kit.Service.PlanSplit(a, board, new SplitOptions(SplitMode.Lines, KeepSource: false)),
            _kit.Service.PlanSelection(a, 0, 3, CanvasItemType.BulletList, board)
        ];

        foreach (ConversionPlan plan in plans)
        {
            Assert.True(plan.Succeeded, plan.FailureReason);
            // Plans are written through the shared card-graph applier (the same path as the per-pad undo history).
            CanvasChangeSet step = plan.Change.ToChangeSet(plan.Summary);
            await CanvasChangeApplier.ApplyAsync(step, items, connections);
            Assert.NotEqual(before, await Describe(items, connections));
            await CanvasChangeApplier.ApplyAsync(step.Inverse(), items, connections);
            Assert.Equal(before, await Describe(items, connections));
        }
    }

    [Fact]
    public void Rewriter_DropsSelfLoopsAndDuplicates()
    {
        Guid x = Guid.NewGuid(), y = Guid.NewGuid(), z = Guid.NewGuid(), merged = Guid.NewGuid();
        CanvasConnection xy = CanvasConnection.Create(_kit.BoardId, x, y, _kit.Clock.UtcNow);
        CanvasConnection zx = CanvasConnection.Create(_kit.BoardId, z, x, _kit.Clock.UtcNow);
        CanvasConnection zy = CanvasConnection.Create(_kit.BoardId, z, y, _kit.Clock.UtcNow);
        RepointPlan rewrite = ConnectionRepointer.Plan([xy, zx, zy], new Dictionary<Guid, Guid> { [x] = merged, [y] = merged }, _kit.Clock.UtcNow);
        Assert.Equal(3, rewrite.Removed.Count);
        CanvasConnection kept = Assert.Single(rewrite.Added);
        Assert.Equal((z, merged), (kept.SourceItemId, kept.TargetItemId));
    }

    [Fact]
    public void ReadingOrder_IsRowsTopToBottom_ThenLeftToRight()
    {
        CanvasRect[] rects =
        [
            CanvasRect.Create(300, 210, 100, 100),
            CanvasRect.Create(0, 0, 100, 100),
            CanvasRect.Create(300, 20, 100, 100),
            CanvasRect.Create(0, 200, 100, 100)
        ];
        Assert.Equal([1, 2, 3, 0], CardLayout.ReadingOrder(rects));
    }

    private async Task<string> Describe(InMemoryCanvasItemRepository items, InMemoryConnectionRepository connections)
    {
        IReadOnlyList<CanvasItem> all = await items.GetByBoardIdAsync(_kit.BoardId);
        IReadOnlyList<CanvasConnection> lines = await connections.GetByBoardIdAsync(_kit.BoardId);
        return string.Join("\n", all.OrderBy(i => i.Id).Select(i => $"{i.Id}|{i.ItemType}|{i.Title}|{i.TextContent}|{i.Bounds.X},{i.Bounds.Y}")) + "\n--\n" +
               string.Join("\n", lines.Select(l => $"{l.SourceItemId}->{l.TargetItemId}|{l.Label}").Order(StringComparer.Ordinal));
    }
}
