using Maswadda.Application.CardGraph;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.CanvasIntelligence;

public sealed class CardGraphRewriterTests
{
    [Fact]
    public async Task Merge_RepointsEveryLine_DropsSelfLoopsAndDuplicates_AndUndoRestoresAll()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Groceries");
        CanvasItem a = await f.AddCardAsync(pad.Id, "Shopping", "Buy milk and eggs");
        CanvasItem b = await f.AddCardAsync(pad.Id, "Shopping list", "Buy milk and eggs today", x: 400);
        CanvasItem c = await f.AddCardAsync(pad.Id, "Budget", "Weekly budget", y: 300);
        CanvasItem d = await f.AddCardAsync(pad.Id, "Store", "Corner store", x: 400, y: 300);
        CanvasConnection cb = await f.ConnectAsync(pad.Id, c.Id, b.Id, "needs");
        CanvasConnection bd = await f.ConnectAsync(pad.Id, b.Id, d.Id);
        CanvasConnection ab = await f.ConnectAsync(pad.Id, a.Id, b.Id);
        CanvasConnection ca = await f.ConnectAsync(pad.Id, c.Id, a.Id, "needs");

        CardGraphResult result = await f.Rewriter.MergeAsync(new CardMergeRequest(a.Id, [b.Id]));

        Assert.Equal(a.Id, result.PrimaryItemId);
        Assert.Null(await f.Items.GetByIdAsync(b.Id));
        CanvasItem merged = (await f.Items.GetByIdAsync(a.Id))!;
        Assert.Equal("Buy milk and eggs today", merged.TextContent); // B's text contains A's: the superset wins
        IReadOnlyList<CanvasConnection> lines = await f.Connections.GetByBoardIdAsync(pad.Id);
        Assert.DoesNotContain(lines, l => l.SourceItemId == l.TargetItemId);
        Assert.Single(lines, l => l.SourceItemId == c.Id && l.TargetItemId == a.Id && l.Label == "needs");
        Assert.Single(lines, l => l.SourceItemId == a.Id && l.TargetItemId == d.Id);
        Assert.Equal(2, lines.Count);
        Assert.True(f.History.CanUndo);

        await f.History.UndoAsync();

        Assert.NotNull(await f.Items.GetByIdAsync(b.Id));
        Assert.Equal("Buy milk and eggs", (await f.Items.GetByIdAsync(a.Id))!.TextContent);
        IReadOnlyList<CanvasConnection> restored = await f.Connections.GetByBoardIdAsync(pad.Id);
        Assert.Equal(
            new[] { cb.Id, bd.Id, ab.Id, ca.Id }.OrderBy(id => id),
            restored.Select(l => l.Id).OrderBy(id => id));

        await f.History.RedoAsync();
        Assert.Null(await f.Items.GetByIdAsync(b.Id));
        Assert.Equal(2, (await f.Connections.GetByBoardIdAsync(pad.Id)).Count);
    }

    [Fact]
    public async Task Merge_FreeText_AppendsUnderSeparator_WhenNeitherContainsTheOther()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Notes");
        CanvasItem a = await f.AddCardAsync(pad.Id, "Idea", "Ship the beta in March");
        CanvasItem b = await f.AddCardAsync(pad.Id, "Idea 2", "Invite ten testers first");

        await f.Rewriter.MergeAsync(new CardMergeRequest(a.Id, [b.Id]));

        string text = (await f.Items.GetByIdAsync(a.Id))!.TextContent!;
        Assert.StartsWith("Ship the beta in March", text, StringComparison.Ordinal);
        Assert.Contains(CardMergeRules.Separator("Idea 2"), text, StringComparison.Ordinal);
        Assert.EndsWith("Invite ten testers first", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Merge_TaskLists_UnionsRows_DoneWinsPerRow_CardTaskStaysOpenOnConflict_ColoursFillGaps()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Chores");
        CanvasItem a = await f.AddCardAsync(pad.Id, "Errands", "[ ] milk\n[x] eggs", CanvasItemType.TaskList, configure: i =>
        {
            i.SetTask(true, f.Clock.UtcNow);
            i.SetTaskDone(true, f.Clock.UtcNow);
            i.SetBorderColor("#3B82F6", f.Clock.UtcNow);
        });
        CanvasItem b = await f.AddCardAsync(pad.Id, "Errands copy", "[x] Milk\n[ ] bread", CanvasItemType.TaskList, configure: i =>
        {
            i.SetTask(true, f.Clock.UtcNow);
            i.SetBorderColor("#F43F5E", f.Clock.UtcNow);
            i.SetBackgroundColor("#FEF3C7", f.Clock.UtcNow);
        });

        await f.Rewriter.MergeAsync(new CardMergeRequest(a.Id, [b.Id]));

        CanvasItem merged = (await f.Items.GetByIdAsync(a.Id))!;
        Assert.Equal("[x] milk\n[x] eggs\n[ ] bread", merged.TextContent);
        Assert.True(merged.IsTask);
        Assert.False(merged.IsTaskDone); // one copy still open: the merged card stays open
        Assert.Equal("#3B82F6", merged.BorderColor); // survivor's colour wins
        Assert.Equal("#FEF3C7", merged.BackgroundColor); // gap filled from the other card
    }

    [Fact]
    public void MergeTaskState_DoneOnlyWhenEveryTaskCopyIsDone()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid board = Guid.NewGuid();
        CanvasItem done = CanvasItem.Create(board, CanvasItemType.Text, "a", CanvasRect.Create(0, 0, 100, 60), StorageMode.Inline, now, isTask: true, isTaskDone: true);
        CanvasItem plain = CanvasItem.Create(board, CanvasItemType.Text, "b", CanvasRect.Create(0, 0, 100, 60), StorageMode.Inline, now);
        CanvasItem open = CanvasItem.Create(board, CanvasItemType.Text, "c", CanvasRect.Create(0, 0, 100, 60), StorageMode.Inline, now, isTask: true);

        Assert.Equal((true, true), CardMergeRules.MergeTaskState([done, plain]));
        Assert.Equal((true, false), CardMergeRules.MergeTaskState([done, open]));
        Assert.Equal((false, false), CardMergeRules.MergeTaskState([plain]));
    }

    [Fact]
    public void MergeReactionsJson_UnionsEmojiWithHighestCount_KeepsOtherProperties()
    {
        string? merged = CardMergeRules.MergeReactionsJson(
        [
            """{"reactions":[{"emoji":"👍","count":2}],"reactionsHidden":true}""",
            null,
            """{"reactions":[{"emoji":"👍","count":1},{"emoji":"🎉","count":1}]}"""
        ]);

        Assert.NotNull(merged);
        Assert.Contains("\"reactionsHidden\":true", merged, StringComparison.Ordinal);
        using var doc = System.Text.Json.JsonDocument.Parse(merged!);
        var reactions = doc.RootElement.GetProperty("reactions").EnumerateArray()
            .Select(r => (r.GetProperty("emoji").GetString(), r.GetProperty("count").GetInt32()))
            .ToList();
        Assert.Equal(new (string?, int)[] { ("👍", 2), ("🎉", 1) }, reactions);
        Assert.Null(CardMergeRules.MergeReactionsJson([null, "not json"]));
    }

    [Fact]
    public async Task Merge_IsRefused_ForSecretsAndForCardsWithDifferentFiles()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Media");
        CanvasItem img1 = await f.AddCardAsync(pad.Id, "Photo", "sunset", CanvasItemType.Image);
        CanvasItem img2 = CanvasItem.Create(pad.Id, CanvasItemType.Image, "Photo 2", CanvasRect.Create(0, 0, 200, 200), StorageMode.ExternalLinked, f.Clock.UtcNow, textContent: "sunset", filePath: @"C:\pics\other.png", originalFileName: "other.png");
        await f.Items.SaveAsync(img2);
        CanvasItem secret = await f.AddCardAsync(pad.Id, "Key", "s3cr3t", CanvasItemType.Secret);
        CanvasItem note = await f.AddCardAsync(pad.Id, "Note", "s3cr3t");

        await Assert.ThrowsAsync<CardGraphException>(() => f.Rewriter.MergeAsync(new CardMergeRequest(note.Id, [img2.Id])));
        await Assert.ThrowsAsync<CardGraphException>(() => f.Rewriter.MergeAsync(new CardMergeRequest(note.Id, [secret.Id])));
        Assert.False(f.History.CanUndo);

        // A text note can be folded into the image card (its text joins the caption, the file is kept).
        await f.Rewriter.MergeAsync(new CardMergeRequest(img1.Id, [note.Id]));
        Assert.Contains("s3cr3t", (await f.Items.GetByIdAsync(img1.Id))!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Merge_AcrossPads_LeavesAPortalThatKeepsTheRemoteLines()
    {
        using var f = new CardGraphFixture();
        Board home = await f.AddBoardAsync("Home");
        Board other = await f.AddBoardAsync("Other");
        CanvasItem keep = await f.AddCardAsync(home.Id, "Plan", "Quarterly plan draft");
        CanvasItem dup = await f.AddCardAsync(other.Id, "Plan copy", "Quarterly plan draft");
        CanvasItem neighbour = await f.AddCardAsync(other.Id, "Owner", "Sara");
        await f.ConnectAsync(other.Id, neighbour.Id, dup.Id, "owns");

        CardGraphResult result = await f.Rewriter.MergeAsync(new CardMergeRequest(keep.Id, [dup.Id]));

        Guid portalId = Assert.Single(result.CreatedItemIds);
        CanvasItem portal = (await f.Items.GetByIdAsync(portalId))!;
        Assert.Equal(CanvasItemType.BoardPortal, portal.ItemType);
        Assert.Equal(home.Id.ToString("D"), portal.TextContent);
        CanvasConnection line = Assert.Single(await f.Connections.GetByBoardIdAsync(other.Id));
        Assert.Equal((neighbour.Id, portalId, "owns"), (line.SourceItemId, line.TargetItemId, line.Label));
        Assert.Single(result.Notes);

        await f.History.UndoAsync();
        Assert.Null(await f.Items.GetByIdAsync(portalId));
        CanvasConnection back = Assert.Single(await f.Connections.GetByBoardIdAsync(other.Id));
        Assert.Equal(dup.Id, back.TargetItemId);
    }

    [Fact]
    public async Task Split_MovesLinesToFirstPart_DeletesSource_UndoRestores()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Split");
        CanvasItem source = await f.AddCardAsync(pad.Id, "Two ideas", "Idea one\nIdea two");
        CanvasItem other = await f.AddCardAsync(pad.Id, "Other", "x");
        await f.ConnectAsync(pad.Id, other.Id, source.Id, "about");
        CanvasItem p1 = CardGraphTemplates.PartOf(source, CanvasItemType.Text, "Idea one", "Idea one", CanvasRect.Create(0, 0, 200, 100), f.Clock.UtcNow);
        CanvasItem p2 = CardGraphTemplates.PartOf(source, CanvasItemType.Text, "Idea two", "Idea two", CanvasRect.Create(0, 150, 200, 100), f.Clock.UtcNow);

        CardGraphResult result = await f.Rewriter.SplitAsync(new CardSplitRequest(source.Id, [p1, p2]));

        Assert.Equal(new[] { p1.Id, p2.Id }, result.CreatedItemIds);
        Assert.Null(await f.Items.GetByIdAsync(source.Id));
        CanvasConnection line = Assert.Single(await f.Connections.GetByBoardIdAsync(pad.Id));
        Assert.Equal((other.Id, p1.Id), (line.SourceItemId, line.TargetItemId));

        await f.History.UndoAsync();
        Assert.NotNull(await f.Items.GetByIdAsync(source.Id));
        Assert.Null(await f.Items.GetByIdAsync(p1.Id));
        Assert.Equal(source.Id, Assert.Single(await f.Connections.GetByBoardIdAsync(pad.Id)).TargetItemId);
    }

    [Fact]
    public void ConnectionRepointer_AllParts_CopiesEveryLineToEveryPart()
    {
        Guid board = Guid.NewGuid(), src = Guid.NewGuid(), x = Guid.NewGuid(), p1 = Guid.NewGuid(), p2 = Guid.NewGuid();
        CanvasConnection line = CanvasConnection.Create(board, x, src, DateTimeOffset.UtcNow, "ref");

        RepointPlan plan = ConnectionRepointer.Plan([line], new Dictionary<Guid, IReadOnlyList<Guid>> { [src] = [p1, p2] }, DateTimeOffset.UtcNow);

        Assert.Single(plan.Removed);
        Assert.Equal(new[] { p1, p2 }, plan.Added.Select(a => a.TargetItemId));
        Assert.All(plan.Added, a => Assert.Equal("ref", a.Label));
    }

    [Fact]
    public async Task Transfer_Move_KeepsInternalLines_RemovesLinesToCardsLeftBehind_UndoRestores()
    {
        using var f = new CardGraphFixture();
        Board from = await f.AddBoardAsync("Inbox");
        Board to = await f.AddBoardAsync("Physics");
        await f.AddCardAsync(to.Id, "Existing", "Quantum notes", x: 100, y: 50);
        CanvasItem a = await f.AddCardAsync(from.Id, "Electron", "Electron spin", x: 10, y: 10);
        CanvasItem b = await f.AddCardAsync(from.Id, "Photon", "Photon energy", x: 300, y: 10);
        CanvasItem stay = await f.AddCardAsync(from.Id, "Lunch", "Sandwich");
        CanvasConnection internalLine = await f.ConnectAsync(from.Id, a.Id, b.Id);
        await f.ConnectAsync(from.Id, stay.Id, a.Id);

        CardGraphResult result = await f.Rewriter.TransferAsync(new CardTransferRequest([a.Id, b.Id], to.Id, Copy: false));

        CanvasItem movedA = (await f.Items.GetByIdAsync(a.Id))!;
        Assert.Equal(to.Id, movedA.BoardId);
        Assert.True(movedA.Bounds.X > 100); // placed right of the target's content
        CanvasConnection moved = Assert.Single(await f.Connections.GetByBoardIdAsync(to.Id));
        Assert.Equal(internalLine.Id, moved.Id);
        Assert.Empty(await f.Connections.GetByBoardIdAsync(from.Id));
        Assert.Contains(result.Notes, n => n.Contains("1 line", StringComparison.Ordinal));

        await f.History.UndoAsync();
        Assert.Equal(from.Id, (await f.Items.GetByIdAsync(a.Id))!.BoardId);
        Assert.Equal(2, (await f.Connections.GetByBoardIdAsync(from.Id)).Count);
        Assert.Empty(await f.Connections.GetByBoardIdAsync(to.Id));
    }

    [Fact]
    public async Task Transfer_Copy_CreatesNewCard_AndCopiesTheVaultFile()
    {
        using var f = new CardGraphFixture();
        Board from = await f.AddBoardAsync("A");
        Board to = await f.AddBoardAsync("B");
        string rel = await f.Vault.SaveBytesAsync(from.Id, ".png", [1, 2, 3]);
        CanvasItem image = CanvasItem.Create(from.Id, CanvasItemType.Image, "Pic", CanvasRect.Create(0, 0, 200, 200), StorageMode.VaultManaged, f.Clock.UtcNow, filePath: rel, originalFileName: "pic.png");
        await f.Items.SaveAsync(image);

        CardGraphResult result = await f.Rewriter.TransferAsync(new CardTransferRequest([image.Id], to.Id, Copy: true));

        Guid copyId = Assert.Single(result.CreatedItemIds);
        CanvasItem copy = (await f.Items.GetByIdAsync(copyId))!;
        Assert.NotEqual(image.Id, copyId);
        Assert.Equal(to.Id, copy.BoardId);
        Assert.NotEqual(rel, copy.FilePath);
        Assert.True(f.Vault.FileExists(copy.FilePath!));
        Assert.Equal(rel, (await f.Items.GetByIdAsync(image.Id))!.FilePath);
    }

    [Fact]
    public async Task Apply_SkipsUnchangedCards_AndRecordsOneStep()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("P");
        CanvasItem a = await f.AddCardAsync(pad.Id, "A", "a");
        CanvasItem moved = CanvasItemCopy.With(a, bounds: CanvasRect.Create(500, 500, a.Bounds.Width, a.Bounds.Height));
        CanvasItem same = CanvasItemCopy.Clone(a);

        CardGraphResult unchanged = await f.Rewriter.ApplyAsync(CardGraphEdit.Of("noop", [same]));
        Assert.True(unchanged.Change.IsEmpty);
        Assert.False(f.History.CanUndo);

        await f.Rewriter.ApplyAsync(CardGraphEdit.Of("move", [moved]));
        Assert.Equal("move", f.History.UndoDescription);
        await f.History.UndoAsync();
        Assert.Equal(0, (await f.Items.GetByIdAsync(a.Id))!.Bounds.X);
    }
}
