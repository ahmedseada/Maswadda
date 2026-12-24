using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.CanvasIntelligence;

public sealed class SimilarityTests
{
    [Fact]
    public void Cosine_HandlesIdenticalOrthogonalAndMismatchedVectors()
    {
        Assert.Equal(1.0, SimilarityMath.Cosine([1f, 2f, 3f], [2f, 4f, 6f]), 6);
        Assert.Equal(0.0, SimilarityMath.Cosine([1f, 0f], [0f, 1f]), 6);
        Assert.Equal(0.0, SimilarityMath.Cosine([1f, 0f], [1f, 0f, 0f]));
        Assert.Equal(0.0, SimilarityMath.Cosine([0f, 0f], [1f, 0f]));
        float[] long1 = [.. Enumerable.Range(0, 37).Select(i => (float)i)];
        Assert.Equal(1.0, SimilarityMath.Cosine(long1, long1), 6); // SIMD path plus tail
    }

    [Fact]
    public void TopK_AndCentroid_AreOrderedAndNormalised()
    {
        float[][] candidates = [[0f, 1f], [1f, 0f], [0.9f, 0.1f]];
        IReadOnlyList<ScoredIndex> top = new IdrakVectorSearch().Search([1f, 0f], candidates, 2);
        Assert.Equal(new[] { 1, 2 }, top.Select(t => t.Index));

        float[] centroid = SimilarityMath.Centroid([[2f, 0f], [0f, 2f]]);
        Assert.Equal(1.0, Math.Sqrt(centroid.Sum(v => v * v)), 5);
        Assert.Equal(centroid[0], centroid[1], 5);
    }

    [Fact]
    public void TextFeatures_TokenizeAndShingles()
    {
        Assert.Equal(new[] { "quantum", "physics", "notes" }, TextFeatures.Tokenize("The Quantum physics notes!"));
        Assert.Equal(new[] { "مرحبا", "بالعالم" }, TextFeatures.Tokenize("مَرْحَبًا في بالعالم"));
        Assert.Equal(1.0, TextFeatures.Jaccard(TextFeatures.Shingles("buy milk and eggs"), TextFeatures.Shingles("Buy milk, and eggs")));
        Assert.Equal(0.0, TextFeatures.Jaccard(TextFeatures.Shingles("buy milk"), TextFeatures.Shingles("quantum field")));
    }
}

public sealed class CardPlainTextTests
{
    [Fact]
    public void PlainText_StripsListSyntax_ReducesJson_AndNeverReadsSecrets()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid board = Guid.NewGuid();
        CanvasRect r = CanvasRect.Create(0, 0, 100, 60);
        var provider = DefaultCardPlainTextProvider.Instance;

        Assert.Equal("Todo\nmilk\neggs", provider.GetPlainText(CanvasItem.Create(board, CanvasItemType.TaskList, "Todo", r, StorageMode.Inline, now, textContent: "[ ] milk\n[x] eggs")));
        Assert.Equal("Tree\nRoot\nChild", provider.GetPlainText(CanvasItem.Create(board, CanvasItemType.TreeView, "Tree", r, StorageMode.Inline, now, textContent: "Root\n  Child")));
        Assert.Equal("Table\nName\nAda", provider.GetPlainText(CanvasItem.Create(board, CanvasItemType.Table, "Table", r, StorageMode.Inline, now, textContent: """{"columns":["Name"],"rows":[["Ada"]],"id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"}""")));
        Assert.Null(provider.GetPlainText(CanvasItem.Create(board, CanvasItemType.Secret, "Bank", r, StorageMode.Inline, now, textContent: "pin 1234")));
        Assert.Equal("Pad: Physics", provider.GetPlainText(CanvasItem.Create(board, CanvasItemType.BoardPortal, "Pad: Physics", r, StorageMode.Inline, now, textContent: Guid.NewGuid().ToString("D"))));
    }
}

public sealed class DuplicateFinderTests
{
    [Theory]
    [InlineData(0.95, 0.10, true)]
    [InlineData(0.86, 0.35, true)]
    [InlineData(0.86, 0.10, false)]
    [InlineData(0.40, 0.65, true)]
    [InlineData(0.70, 0.25, false)]
    public void IsNearDuplicate_AppliesTheThresholds(double cosine, double overlap, bool expected)
    {
        Assert.Equal(expected, DuplicateFinderService.IsNearDuplicate(cosine, overlap, DuplicateThresholds.Default, out double score));
        Assert.InRange(score, 0, 1);
    }

    [Fact]
    public async Task Find_PairsCopiedNotes_IgnoringShortNonIdenticalCards()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Work");
        await f.AddCardAsync(pad.Id, "Release plan", "Ship the beta to ten testers in March and collect feedback weekly");
        await f.AddCardAsync(pad.Id, "Release plan (copy)", "Ship the beta to ten testers in March and collect feedback every week");
        await f.AddCardAsync(pad.Id, "Groceries", "flour sugar butter eggs");
        await f.AddCardAsync(pad.Id, "TODO", "x");
        await f.AddCardAsync(pad.Id, "TODO 2", "y");
        var service = new DuplicateFinderService(f.Boards, f.Items, f.Index(new FakeEmbeddingPort(TopicVectors.Embed)), f.Rewriter);

        DuplicateReport report = await service.FindAsync(pad.Id, DuplicateScope.ThisPad);

        DuplicatePair pair = Assert.Single(report.Pairs);
        Assert.StartsWith("Release plan", pair.Left.Title, StringComparison.Ordinal);
        Assert.True(pair.CanMerge);
        Assert.False(f.History.CanUndo); // finding never changes anything
    }

    [Fact]
    public async Task Find_WithoutTheModel_SaysWhy_InsteadOfComparingWords()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Work");
        await f.AddCardAsync(pad.Id, "Plan", "Ship the beta to ten testers in March");
        await f.AddCardAsync(pad.Id, "Plan (copy)", "Ship the beta to ten testers in March");
        var service = new DuplicateFinderService(f.Boards, f.Items, f.Index(new UnavailableEmbeddingPort("AI features are off.")), f.Rewriter);

        CardGraphException refusal = await Assert.ThrowsAsync<CardGraphException>(() => service.FindAsync(pad.Id, DuplicateScope.ThisPad));
        Assert.Contains("AI features are off", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Find_AcrossPads_OnlyPairsTouchingTheCurrentPad_AndMergeIsUndoable()
    {
        using var f = new CardGraphFixture();
        Board home = await f.AddBoardAsync("Home");
        Board a = await f.AddBoardAsync("A");
        Board b = await f.AddBoardAsync("B");
        CanvasItem mine = await f.AddCardAsync(home.Id, "Physics", "quantum electron photon energy levels");
        await f.AddCardAsync(a.Id, "Physics A", "quantum electron photon energy levels");
        await f.AddCardAsync(a.Id, "Recipe", "flour sugar oven bake bread loaf");
        await f.AddCardAsync(b.Id, "Recipe copy", "flour sugar oven bake bread loaf");
        var port = new FakeEmbeddingPort(TopicVectors.Embed);
        var service = new DuplicateFinderService(f.Boards, f.Items, f.Index(port), f.Rewriter);

        DuplicateReport local = await service.FindAsync(home.Id, DuplicateScope.ThisPad);
        DuplicateReport wide = await service.FindAsync(home.Id, DuplicateScope.ThisPadAndOtherPads);

        Assert.Empty(local.Pairs);
        DuplicatePair pair = Assert.Single(wide.Pairs); // the A↔B recipe pair is out of scope
        Assert.True(pair.IsCrossPad);
        Assert.Contains(mine.Id, new[] { pair.Left.ItemId, pair.Right.ItemId });

        bool keepLeft = pair.Left.ItemId == mine.Id;
        await service.MergeAsync(pair, keepLeft);
        Assert.Single(await f.Items.GetByBoardIdAsync(a.Id)); // the copy left pad A (no lines, so no portal)
        await f.History.UndoAsync();
        Assert.Equal(2, (await f.Items.GetByBoardIdAsync(a.Id)).Count);
    }
}

public sealed class AutoFileTests
{
    [Fact]
    public void Rank_PrefersThePadWhoseContentIsClosest_AndExplainsWithClosestCards()
    {
        Guid x = Guid.NewGuid(), y = Guid.NewGuid(), c1 = Guid.NewGuid(), c2 = Guid.NewGuid(), c3 = Guid.NewGuid();
        AutoFileCandidate physics = new(x, "Physics", [1f, 0f, 0f], [(c1, "Electrons", [0.9f, 0.1f, 0f]), (c2, "Photons", [1f, 0f, 0f])]);
        AutoFileCandidate kitchen = new(y, "Kitchen", [0f, 1f, 0f], [(c3, "Bread", [0f, 1f, 0f])]);

        IReadOnlyList<AutoFileSuggestion> ranked = AutoFileService.Rank(new IdrakVectorSearch(), [1f, 0.05f, 0f], [kitchen, physics], 5);

        Assert.Equal("Physics", ranked[0].BoardTitle);
        Assert.Equal(new[] { c2, c1 }, ranked[0].ClosestCards.Select(c => c.ItemId));
        Assert.True(ranked[0].Score > 0.9);
        Assert.True(ranked.Count == 1 || ranked[1].Score < ranked[0].Score);
    }

    [Fact]
    public void Rank_UsesThePadNameWhenThePadIsEmpty()
    {
        AutoFileCandidate empty = new(Guid.NewGuid(), "Travel", [0f, 0f, 1f], []);
        AutoFileSuggestion only = Assert.Single(AutoFileService.Rank(new IdrakVectorSearch(), [0f, 0.1f, 1f], [empty], 3));
        Assert.Empty(only.ClosestCards);
        Assert.True(only.Score > 0.9);
    }

    [Fact]
    public async Task SuggestAndMove_EndToEnd_ExcludesOwnPad_SkipsSecrets_AndUndoes()
    {
        using var f = new CardGraphFixture();
        Board inbox = await f.AddBoardAsync("Inbox");
        Board physics = await f.AddBoardAsync("Physics");
        Board kitchen = await f.AddBoardAsync("Kitchen");
        await f.AddCardAsync(physics.Id, "Quantum", "quantum electron photon");
        await f.AddCardAsync(kitchen.Id, "Bread", "flour sugar oven bake");
        CanvasItem card = await f.AddCardAsync(inbox.Id, "Lecture", "electron energy and photon emission");
        CanvasItem secret = await f.AddCardAsync(inbox.Id, "Wifi", "physics quantum password", CanvasItemType.Secret);
        var port = new FakeEmbeddingPort(TopicVectors.Embed);
        var service = new AutoFileService(f.Boards, f.Items, f.Index(port), f.Rewriter, new IdrakVectorSearch());

        AutoFileResult result = await service.SuggestForItemAsync(card.Id);
        AutoFileResult secretResult = await service.SuggestForItemAsync(secret.Id);

        Assert.Equal("Physics", result.Suggestions[0].BoardTitle);
        Assert.DoesNotContain(result.Suggestions, s => s.BoardId == inbox.Id);
        Assert.Equal("Quantum", result.Suggestions[0].ClosestCards[0].Title);
        Assert.Empty(secretResult.Suggestions);
        Assert.NotNull(secretResult.Message);
        Assert.DoesNotContain(port.SeenTexts, t => t.Contains("password", StringComparison.Ordinal));

        await service.FileAsync(card.Id, physics.Id, copy: false);
        Assert.Equal(physics.Id, (await f.Items.GetByIdAsync(card.Id))!.BoardId);
        await f.History.UndoAsync();
        Assert.Equal(inbox.Id, (await f.Items.GetByIdAsync(card.Id))!.BoardId);
    }
}

public sealed class CardEmbeddingIndexTests
{
    [Fact]
    public async Task EmbeddingIndex_RefusesWithTheReason_AndCachesVectors()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("P");
        CanvasItem a = await f.AddCardAsync(pad.Id, "A", "quantum electron");
        CanvasItem b = await f.AddCardAsync(pad.Id, "B", "flour sugar");

        CardGraphException unwired = await Assert.ThrowsAsync<CardGraphException>(() => f.Index().EmbedAsync([a, b]));
        Assert.Contains("not part of this build", unwired.Message, StringComparison.Ordinal);

        CardGraphException unavailable = await Assert.ThrowsAsync<CardGraphException>(
            () => f.Index(new UnavailableEmbeddingPort("no embedding model was found in C:\\models.")).EmbedAsync([a, b]));
        Assert.Contains("no embedding model was found", unavailable.Message, StringComparison.Ordinal);

        var port = new FakeEmbeddingPort(TopicVectors.Embed);
        CardEmbeddingIndex index = f.Index(port);
        await index.EmbedAsync([a, b]);
        await index.EmbedAsync([a, b]);
        Assert.Equal(1, port.Calls); // the second pass came from the cache
        Assert.Equal(2, index.CachedVectorCount);
    }
}
