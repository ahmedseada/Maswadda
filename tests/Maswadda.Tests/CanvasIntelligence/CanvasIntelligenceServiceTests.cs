using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.CanvasIntelligence;

public sealed class SimilarityAndClusteringTests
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
    public void Cluster_SeparatesTwoTopics_WithAutomaticK()
    {
        float[][] vectors =
        [
            [1f, 0f, 0f], [0.9f, 0.1f, 0f], [0.95f, 0.05f, 0.02f],
            [0f, 1f, 0f], [0.1f, 0.9f, 0f], [0.05f, 0.95f, 0.03f]
        ];

        ClusteringResult result = VectorClustering.Cluster(vectors);

        Assert.Equal(2, result.ClusterCount);
        Assert.Equal(result.Assignments[0], result.Assignments[1]);
        Assert.Equal(result.Assignments[0], result.Assignments[2]);
        Assert.Equal(result.Assignments[3], result.Assignments[4]);
        Assert.NotEqual(result.Assignments[0], result.Assignments[3]);
        Assert.True(result.Silhouette > 0.5);
    }

    [Fact]
    public void Cluster_FindsThreeTopics_AndOrdersClustersBySize()
    {
        float[][] vectors =
        [
            [1f, 0f, 0f], [0.9f, 0.1f, 0f], [0.95f, 0f, 0.1f], [0.92f, 0.05f, 0.05f],
            [0f, 1f, 0f], [0.1f, 0.9f, 0f], [0f, 0.95f, 0.1f],
            [0f, 0f, 1f], [0.05f, 0.1f, 0.9f]
        ];

        ClusteringResult result = VectorClustering.Cluster(vectors);

        Assert.Equal(3, result.ClusterCount);
        Assert.All(result.Assignments.Take(4), a => Assert.Equal(0, a)); // largest group is cluster 0
        Assert.Equal(1, result.Assignments[4]);
        Assert.Equal(2, result.Assignments[8]);
    }

    [Fact]
    public void Cluster_SmallSets_UseTheLinkThreshold_AndFixedKIsHonoured()
    {
        Assert.Equal(1, VectorClustering.Cluster([[1f, 0f], [0.95f, 0.05f]]).ClusterCount);
        Assert.Equal(2, VectorClustering.Cluster([[1f, 0f], [0f, 1f]]).ClusterCount);
        Assert.Equal(1, VectorClustering.Cluster([[1f, 0f]]).ClusterCount);
        Assert.Equal(0, VectorClustering.Cluster([]).ClusterCount);

        float[][] six = [[1f, 0f], [0.9f, 0.1f], [0.8f, 0.2f], [0.2f, 0.8f], [0.1f, 0.9f], [0f, 1f]];
        Assert.Equal(3, VectorClustering.Cluster(six, fixedClusterCount: 3).ClusterCount);
    }

    [Fact]
    public void TextFeatures_TokenizeShinglesAndKeywords()
    {
        Assert.Equal(new[] { "quantum", "physics", "notes" }, TextFeatures.Tokenize("The Quantum physics notes!"));
        Assert.Equal(new[] { "مرحبا", "بالعالم" }, TextFeatures.Tokenize("مَرْحَبًا في بالعالم"));
        Assert.Equal(1.0, TextFeatures.Jaccard(TextFeatures.Shingles("buy milk and eggs"), TextFeatures.Shingles("Buy milk, and eggs")));
        Assert.Equal(0.0, TextFeatures.Jaccard(TextFeatures.Shingles("buy milk"), TextFeatures.Shingles("quantum field")));

        IReadOnlyList<string> keywords = TextFeatures.TopKeywords(
            ["quantum electron spin", "quantum photon"],
            ["quantum electron spin", "quantum photon", "flour sugar oven", "bake bread oven"],
            2);
        Assert.Equal("quantum", keywords[0]);

        Assert.True(SimilarityMath.Cosine(TextFeatures.KeywordVector("quantum electron"), TextFeatures.KeywordVector("electron quantum spin")) > 0.5);
        Assert.True(SimilarityMath.Cosine(TextFeatures.KeywordVector("quantum electron"), TextFeatures.KeywordVector("flour sugar")) < 0.1);
    }

    [Fact]
    public void OrganizerLayout_GroupsNeverOverlap()
    {
        var groups = new List<IReadOnlyList<(Guid, CanvasRect)>>();
        for (int g = 0; g < 5; g++)
        {
            groups.Add([.. Enumerable.Range(0, g + 2).Select(i => (Guid.NewGuid(), CanvasRect.Create(i * 50, g * 30, 200 + (i * 10), 100 + (g * 5))))]);
        }

        OrganizerLayoutResult layout = OrganizerLayout.Arrange(groups, 100, 100);

        List<CanvasRect> cards = [.. layout.Positions.Values];
        for (int i = 0; i < cards.Count; i++)
        {
            for (int j = i + 1; j < cards.Count; j++)
            {
                Assert.False(cards[i].Intersects(cards[j]), "cards overlap");
            }
        }

        for (int i = 0; i < layout.Frames.Count; i++)
        {
            for (int j = i + 1; j < layout.Frames.Count; j++)
            {
                Assert.False(layout.Frames[i].Intersects(layout.Frames[j]), "groups overlap");
            }
        }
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
    [InlineData(0.95, 0.10, SimilarityMode.Semantic, true)]
    [InlineData(0.86, 0.35, SimilarityMode.Semantic, true)]
    [InlineData(0.86, 0.10, SimilarityMode.Semantic, false)]
    [InlineData(0.40, 0.65, SimilarityMode.Semantic, true)]
    [InlineData(0.70, 0.25, SimilarityMode.Semantic, false)]
    [InlineData(0.90, 0.20, SimilarityMode.Keyword, false)]
    [InlineData(0.30, 0.55, SimilarityMode.Keyword, true)]
    [InlineData(0.85, 0.32, SimilarityMode.Keyword, true)]
    public void IsNearDuplicate_AppliesTheThresholds(double cosine, double overlap, SimilarityMode mode, bool expected)
    {
        Assert.Equal(expected, DuplicateFinderService.IsNearDuplicate(cosine, overlap, mode, DuplicateThresholds.Default, out double score));
        Assert.InRange(score, 0, 1);
    }

    [Fact]
    public async Task Find_InKeywordMode_ReportsWhy_AndPairsCopiedNotes_IgnoringShortNonIdenticalCards()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Work");
        await f.AddCardAsync(pad.Id, "Release plan", "Ship the beta to ten testers in March and collect feedback weekly");
        await f.AddCardAsync(pad.Id, "Release plan (copy)", "Ship the beta to ten testers in March and collect feedback every week");
        await f.AddCardAsync(pad.Id, "Groceries", "flour sugar butter eggs");
        await f.AddCardAsync(pad.Id, "TODO", "x");
        await f.AddCardAsync(pad.Id, "TODO 2", "y");
        var service = new DuplicateFinderService(f.Boards, f.Items, f.Index(new UnavailableEmbeddingPort("AI features are off.")), f.Rewriter);

        DuplicateReport report = await service.FindAsync(pad.Id, DuplicateScope.ThisPad);

        Assert.Equal(SimilarityMode.Keyword, report.Mode);
        Assert.Contains("AI features are off", report.StatusMessage, StringComparison.Ordinal);
        DuplicatePair pair = Assert.Single(report.Pairs);
        Assert.StartsWith("Release plan", pair.Left.Title, StringComparison.Ordinal);
        Assert.True(pair.CanMerge);
        Assert.False(f.History.CanUndo); // finding never changes anything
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
        Assert.Equal(SimilarityMode.Semantic, wide.Mode);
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

        Assert.Equal(SimilarityMode.Semantic, result.Mode);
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

public sealed class OrganizerAndNoModelTests
{
    [Fact]
    public async Task EmbeddingIndex_FallsBackToKeywords_WithTheReason_AndCachesSemanticVectors()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("P");
        CanvasItem a = await f.AddCardAsync(pad.Id, "A", "quantum electron");
        CanvasItem b = await f.AddCardAsync(pad.Id, "B", "flour sugar");

        CardVectorSet unwired = await f.Index().EmbedAsync([a, b]);
        Assert.Equal(SimilarityMode.Keyword, unwired.Mode);
        Assert.Contains("no embedding model is wired", unwired.StatusMessage, StringComparison.Ordinal);

        CardVectorSet unavailable = await f.Index(new UnavailableEmbeddingPort("no embedding model was found in C:\\models.")).EmbedAsync([a, b]);
        Assert.Equal(SimilarityMode.Keyword, unavailable.Mode);
        Assert.Contains("no embedding model was found", unavailable.StatusMessage, StringComparison.Ordinal);

        var port = new FakeEmbeddingPort(TopicVectors.Embed);
        CardEmbeddingIndex index = f.Index(port);
        CardVectorSet first = await index.EmbedAsync([a, b]);
        CardVectorSet second = await index.EmbedAsync([a, b]);
        Assert.Equal(SimilarityMode.Semantic, first.Mode);
        Assert.Equal(SimilarityMode.Semantic, second.Mode);
        Assert.Equal(1, port.Calls); // the second pass came from the cache
        Assert.Equal(2, index.CachedVectorCount);
    }

    [Fact]
    public async Task Organizer_ProposesWithoutMoving_ApplyMoves_UndoRestores_AndSecretsAreNeverRead()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Mixed");
        var cards = new List<CanvasItem>
        {
            await f.AddCardAsync(pad.Id, "Quantum", "quantum electron photon", x: 0, y: 0),
            await f.AddCardAsync(pad.Id, "Cake", "recipe flour sugar oven", x: 260, y: 0),
            await f.AddCardAsync(pad.Id, "Photons", "photon energy quantum", x: 520, y: 0),
            await f.AddCardAsync(pad.Id, "Bread", "bake flour oven recipe", x: 0, y: 200),
            await f.AddCardAsync(pad.Id, "Electrons", "electron physics energy", x: 260, y: 200),
            await f.AddCardAsync(pad.Id, "Cookies", "sugar bake oven", x: 520, y: 200)
        };
        CanvasItem secret = await f.AddCardAsync(pad.Id, "Vault", "quantum recipe secret words", CanvasItemType.Secret, x: 800, y: 0);
        var port = new FakeEmbeddingPort(TopicVectors.Embed);
        var organizer = new SpatialOrganizerService(f.Items, f.Index(port), f.Rewriter, f.Clock);

        OrganizerPlan plan = await organizer.ProposeAsync(pad.Id);

        Assert.Equal(SimilarityMode.Semantic, plan.Mode);
        Assert.Equal(3, plan.Groups.Count); // physics, baking, and "Not read" for the secret card
        Assert.True(plan.Groups[^1].IsUnread);
        Assert.Contains(secret.Id, plan.Groups[^1].ItemIds);
        Assert.DoesNotContain(port.SeenTexts, t => t.Contains("secret words", StringComparison.Ordinal));
        HashSet<Guid> physicsGroup = plan.Groups.First(g => g.ItemIds.Contains(cards[0].Id)).ItemIds.ToHashSet();
        Assert.Contains(cards[2].Id, physicsGroup);
        Assert.Contains(cards[4].Id, physicsGroup);
        Assert.DoesNotContain(cards[1].Id, physicsGroup);
        Assert.False(f.History.CanUndo); // preview only
        Assert.Equal(260, (await f.Items.GetByIdAsync(cards[1].Id))!.Bounds.X);

        CardGraphResult applied = await organizer.ApplyAsync(plan, addHeadings: true);
        Assert.Equal(3, applied.CreatedItemIds.Count); // one heading per group
        OrganizerPlacement cake = plan.Placements.Single(p => p.ItemId == cards[1].Id);
        Assert.Equal(cake.To.X, (await f.Items.GetByIdAsync(cards[1].Id))!.Bounds.X);

        await f.History.UndoAsync();
        Assert.Equal(260, (await f.Items.GetByIdAsync(cards[1].Id))!.Bounds.X);
        Assert.Equal(7, (await f.Items.GetByBoardIdAsync(pad.Id)).Count);
    }

    [Fact]
    public async Task Organizer_WithoutAnyModel_StillGroupsBySharedWords_AndKeepsKeywordLabels()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Keyword");
        await f.AddCardAsync(pad.Id, "Q1", "quantum electron photon spin");
        await f.AddCardAsync(pad.Id, "Q2", "quantum electron photon energy");
        await f.AddCardAsync(pad.Id, "Q3", "quantum photon electron levels");
        await f.AddCardAsync(pad.Id, "R1", "flour sugar oven recipe");
        await f.AddCardAsync(pad.Id, "R2", "flour sugar oven bread");
        await f.AddCardAsync(pad.Id, "R3", "flour oven sugar cookies");
        var organizer = new SpatialOrganizerService(
            f.Items,
            f.Index(new UnavailableEmbeddingPort("AI features are off.")),
            f.Rewriter,
            f.Clock,
            new FakeLanguagePort(_ => AiResult<string>.NotConfigured()));

        OrganizerPlan plan = await organizer.ProposeAsync(pad.Id);
        (OrganizerPlan named, string? message) = await organizer.NameGroupsWithModelAsync(plan, new Dictionary<Guid, string>());

        Assert.Equal(SimilarityMode.Keyword, plan.Mode);
        Assert.Contains("AI features are off", plan.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(2, plan.Groups.Count);
        Assert.All(plan.Groups, g => Assert.Equal(3, g.ItemIds.Count));
        Assert.NotNull(message);
        Assert.StartsWith("Group names use keywords", message, StringComparison.Ordinal);
        Assert.All(named.Groups, g => Assert.False(g.LabelFromModel));
        Assert.Contains(plan.Groups, g => g.Label.Contains("Quantum", StringComparison.Ordinal) || g.Label.Contains("Electron", StringComparison.Ordinal) || g.Label.Contains("Photon", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Organizer_NamesGroupsWithTheChatModel_WhenItCanRun()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Named");
        for (int i = 0; i < 3; i++)
        {
            await f.AddCardAsync(pad.Id, $"P{i}", "quantum electron photon");
            await f.AddCardAsync(pad.Id, $"R{i}", "recipe flour sugar oven");
        }

        var organizer = new SpatialOrganizerService(f.Items, f.Index(new FakeEmbeddingPort(TopicVectors.Embed)), f.Rewriter, f.Clock,
            new FakeLanguagePort(prompt => AiResult<string>.Ok(prompt.Contains("quantum", StringComparison.Ordinal) ? "\"Quantum Physics\"" : "Baking")));

        OrganizerPlan plan = await organizer.ProposeAsync(pad.Id);
        (OrganizerPlan named, string? message) = await organizer.NameGroupsWithModelAsync(plan, new Dictionary<Guid, string>());

        Assert.Null(message);
        Assert.Contains(named.Groups, g => g.Label == "Quantum Physics" && g.LabelFromModel);
        Assert.Contains(named.Groups, g => g.Label == "Baking");
    }

    [Theory]
    [InlineData("\"quantum physics\"", "Quantum Physics")]
    [InlineData("Title: Baking basics", "Baking Basics")]
    [InlineData("flourbutterbake", null)]
    [InlineData("flour butter bake", null)]
    [InlineData("الطاقة الكامنة", "الطاقة الكامنة")]
    [InlineData("  ", null)]
    public void CleanModelTitle_TidiesOrRejectsChatOutput(string raw, string? expected)
    {
        Assert.Equal(expected, SpatialOrganizerService.CleanModelTitle(raw, ["flour", "butter", "bake"]));
    }

    [Fact]
    public async Task TableOfContents_IsAFoldableTreeOfGroupsAndCards_AndUndoable()
    {
        using var f = new CardGraphFixture();
        Board pad = await f.AddBoardAsync("Toc");
        for (int i = 0; i < 3; i++)
        {
            await f.AddCardAsync(pad.Id, $"Physics {i}", "quantum electron photon", x: i * 260);
            await f.AddCardAsync(pad.Id, $"Baking {i}", "recipe flour sugar oven", x: i * 260, y: 200);
        }

        var organizer = new SpatialOrganizerService(f.Items, f.Index(new FakeEmbeddingPort(TopicVectors.Embed)), f.Rewriter, f.Clock);
        OrganizerPlan plan = await organizer.ProposeAsync(pad.Id);

        CardGraphResult result = await organizer.CreateTableOfContentsAsync(plan);

        CanvasItem toc = (await f.Items.GetByIdAsync(result.PrimaryItemId!.Value))!;
        Assert.Equal(CanvasItemType.TreeView, toc.ItemType);
        string[] lines = toc.TextContent!.Split('\n');
        Assert.Equal(8, lines.Length); // 2 groups + 6 cards
        Assert.Equal(2, lines.Count(l => !l.StartsWith("  ", StringComparison.Ordinal)));
        Assert.Contains("  Physics 0", lines);
        Assert.True(toc.Bounds.Right < 0); // left of the content

        await f.History.UndoAsync();
        Assert.Null(await f.Items.GetByIdAsync(toc.Id));
    }
}
