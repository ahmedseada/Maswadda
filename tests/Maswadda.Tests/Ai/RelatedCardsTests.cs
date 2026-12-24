using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>The cards closest to a card, a text or each other, over the search index's vectors.</summary>
[Trait("Category", "Ai")]
public sealed class RelatedCardsTests
{
    private static readonly Guid PadA = Guid.NewGuid();
    private static readonly Guid PadB = Guid.NewGuid();

    private static readonly SearchDocument Trip = Doc("Trip", "Holiday trip to Alexandria in August", PadA);
    private static readonly SearchDocument Travel = Doc("Travel", "Vacation travel ideas for the summer", PadB);
    private static readonly SearchDocument Tour = Doc("Tour", "A short trip and another vacation", PadA);
    private static readonly SearchDocument Food = Doc("Groceries", "Grocery list: milk, eggs, bread", PadA);

    private static SearchDocument Doc(string title, string text, Guid pad, CanvasItemType type = CanvasItemType.Text) =>
        new(Guid.NewGuid(), pad, type, title, text);

    private static HybridSearchIndex Index(params SearchDocument[] cards)
    {
        var index = new HybridSearchIndex();
        foreach (SearchDocument card in cards)
        {
            index.Upsert(card);
        }

        return index;
    }

    [Fact]
    public async Task ACard_GetsTheClosestCardsOfAllPads_WithoutItselfOrUnrelatedOnes()
    {
        IReadOnlyList<RelatedCard> related = await Index(Trip, Travel, Tour, Food).RelatedAsync(Trip.ItemId, 5, null, new TopicEmbedder(), "topics", default);

        Assert.Equal(new HashSet<Guid> { Travel.ItemId, Tour.ItemId }, related.Select(r => r.ItemId).ToHashSet());
        Assert.True(related[0].Score >= related[1].Score);
        RelatedCard travel = related.Single(r => r.ItemId == Travel.ItemId);
        Assert.Equal((PadB, "Travel"), (travel.BoardId, travel.Title));
        Assert.Contains("Vacation", travel.Snippet);
    }

    [Fact]
    public async Task ATextWithAPadLimit_GetsOnlyThatPadsCards_AndTopIsKept()
    {
        HybridSearchIndex index = Index(Trip, Travel, Tour, Food);

        Assert.Equal(Travel.ItemId, Assert.Single(await index.RelatedAsync("where to go on vacation", 5, PadB, new TopicEmbedder(), "topics", default)).ItemId);
        Assert.Single(await index.RelatedAsync("where to go on vacation", 1, null, new TopicEmbedder(), "topics", default));
        Assert.Empty(await index.RelatedAsync("quantum entanglement", 5, null, new TopicEmbedder(), "topics", default));
    }

    [Fact]
    public async Task Pairs_AreGivenOnce_InsideThePad_WithoutFramesAndPadLinks()
    {
        HybridSearchIndex index = Index(Trip, Travel, Tour, Food,
            Doc("Holiday trip", "Holiday trip", PadA, CanvasItemType.Frame), Doc("Holiday trip", "Holiday trip", PadA, CanvasItemType.BoardPortal));

        RelatedPair pair = Assert.Single(await index.RelatedPairsAsync(PadA, 20, new TopicEmbedder(), "topics", default));

        Assert.Equal(new HashSet<Guid> { Trip.ItemId, Tour.ItemId }, new HashSet<Guid> { pair.FirstItemId, pair.SecondItemId });
    }

    [Fact]
    public async Task OnlyNewText_IsEmbedded_TheIndexedCardsAreNot()
    {
        HybridSearchIndex index = Index(Trip, Travel, Tour, Food);
        var embedder = new TopicEmbedder();
        await index.SearchAsync("vacation", 5, null, embedder, "topics", null, default);
        int before = embedder.TextsEmbedded;

        await index.RelatedAsync(Trip.ItemId, 5, null, embedder, "topics", default);
        await index.RelatedPairsAsync(PadA, 5, embedder, "topics", default);

        Assert.Equal(before, embedder.TextsEmbedded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithSearchByMeaningOff_OrNoAiModule_TheResultSaysWhy(bool aiModule)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaRelated_{Guid.NewGuid():N}");
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") });
        if (aiModule)
        {
            services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        }

        await using ServiceProvider sp = services.BuildServiceProvider();

        RelatedCardsResult result = await sp.GetRequiredService<IRelatedCardsPort>().FindForTextAsync("vacation");

        Assert.Equal(RelatedCardsState.Unavailable, result.State);
        Assert.Empty(result.Cards);
        Assert.Contains("Related cards", result.Message);
    }
}
