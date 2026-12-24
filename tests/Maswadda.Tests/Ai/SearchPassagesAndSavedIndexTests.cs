using Idrak.Text.Retrieval;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>Cards split into passages, and the index file kept between runs.</summary>
[Trait("Category", "Ai")]
public sealed class SearchPassagesAndSavedIndexTests : IDisposable
{
    private static readonly Guid Pad = Guid.NewGuid();
    private static readonly string Filler = string.Join(' ', Enumerable.Range(0, 1500).Select(i => $"filler{i}"));

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaSearchIndex_{Guid.NewGuid():N}");

    private string IndexPath => Path.Combine(_root, "Data", "search-index.idx");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static SearchDocument Doc(string title, string text, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), Pad, CanvasItemType.Text, title, text);

    private HybridSearchIndex Index(int words = 60, params SearchDocument[] cards)
    {
        var index = new HybridSearchIndex(new SearchIndexFile(IndexPath, NullLogger.Instance), words, words / 5);
        foreach (SearchDocument card in cards)
        {
            index.Upsert(card);
        }

        return index;
    }

    private static Task<HybridSearchResult> Find(HybridSearchIndex index, string query, TopicEmbedder embedder, string model = "topics") =>
        index.SearchAsync(query, 5, null, embedder, model, null, default);

    private string SavedText()
    {
        using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(IndexPath);
        using Stream passages = zip.GetEntry("passages.idx")!.Open();
        return string.Join('\n', RetrievalIndex.Load(passages, encoder: null).Chunks.Select(c => c.Text));
    }

    [Fact]
    public async Task TextAtTheEndOfALongCard_IsFoundByMeaningAndByWord_AndTheCardIsReturnedOnce()
    {
        SearchDocument longCard = Doc("Minutes", $"{Filler} Holiday trip to Alexandria in August {Filler} Holiday trip again");
        HybridSearchIndex index = Index(60, longCard, Doc("Groceries", "Grocery list: milk, eggs, bread"));

        HybridSearchHit byMeaning = Assert.Single((await Find(index, "vacation", new TopicEmbedder())).Hits, h => h.ItemId == longCard.ItemId);
        HybridSearchHit byWord = Assert.Single((await index.SearchAsync("Alexandria", 5, null, null, null, null, default)).Hits);

        Assert.Null(byMeaning.KeywordRank);
        Assert.Contains("Holiday", (await index.SearchAsync("holiday", 5, null, null, null, null, default)).Hits[0].Snippet);
        Assert.Equal(longCard.ItemId, byWord.ItemId);
        Assert.Contains("Alexandria", byWord.Snippet);
    }

    [Fact]
    public async Task SavedIndex_ReloadsWithoutEmbeddingAgain_AndGivesTheSameHits()
    {
        SearchDocument[] cards = [Doc("Trip", "Holiday trip to Alexandria in August"), Doc("Minutes", Filler), Doc("Groceries", "Grocery list: milk, eggs, bread")];
        HybridSearchIndex first = Index(60, cards);
        HybridSearchResult before = await Find(first, "vacation", new TopicEmbedder());
        first.Save();

        var embedder = new TopicEmbedder();
        HybridSearchResult after = await Find(Index(60, cards), "vacation", embedder);

        Assert.Equal(1, embedder.TextsEmbedded);                               // the query alone
        Assert.Equal(before.Hits, after.Hits);
        Assert.DoesNotContain("vacation", SavedText());
    }

    [Fact]
    public async Task ChangedCard_IsEmbeddedAgain_AndADeletedOneDisappearsFromResultsAndFile()
    {
        SearchDocument trip = Doc("Trip", "Holiday trip to Alexandria in August");
        SearchDocument plan = Doc("Plan", "Kubernetes cluster upgrade notes");
        SearchDocument list = Doc("Groceries", "Grocery list: milk, eggs, bread");
        HybridSearchIndex first = Index(60, trip, plan, list);
        await Find(first, "milk", new TopicEmbedder());
        first.Save();

        var embedder = new TopicEmbedder();
        HybridSearchIndex second = Index(60, plan with { Text = "Postgres migration plan" }, list);
        HybridSearchResult changed = await Find(second, "Postgres", embedder);
        HybridSearchResult deleted = await Find(second, "Alexandria", embedder);
        second.Save();

        Assert.Equal(plan.ItemId, changed.Hits[0].ItemId);
        Assert.Equal(3, embedder.TextsEmbedded);                               // the changed card and the two queries
        Assert.DoesNotContain(deleted.Hits, h => h.ItemId == trip.ItemId);
        Assert.Contains("Postgres", SavedText());
        Assert.DoesNotContain("Kubernetes", SavedText());
        Assert.DoesNotContain("Alexandria", SavedText());
    }

    [Fact]
    public async Task AnotherModelOrPassageSize_IsEmbeddedAgain()
    {
        SearchDocument[] cards = [Doc("Minutes", Filler)];
        HybridSearchIndex first = Index(60, cards);
        await Find(first, "filler1", new TopicEmbedder());
        int passages = first.CachedVectors - 1;                                // without the query
        first.Save();

        var otherModel = new TopicEmbedder();
        await Find(Index(60, cards), "filler1", otherModel, "another model");
        var otherSize = new TopicEmbedder();
        HybridSearchIndex shorter = Index(30, cards);
        await Find(shorter, "filler1", otherSize);

        Assert.Equal(passages + 1, otherModel.TextsEmbedded);
        Assert.True(otherSize.TextsEmbedded > passages);
    }

    [Theory]
    [InlineData("not an index")]
    [InlineData(null)]
    public async Task DamagedFile_IsRebuilt(string? content)
    {
        SearchDocument trip = Doc("Trip", "Holiday trip to Alexandria in August");
        HybridSearchIndex first = Index(60, trip);
        await Find(first, "vacation", new TopicEmbedder());
        first.Save();
        byte[] whole = await File.ReadAllBytesAsync(IndexPath);
        await File.WriteAllBytesAsync(IndexPath, content is null ? whole[..(whole.Length / 2)] : System.Text.Encoding.UTF8.GetBytes(content));

        var embedder = new TopicEmbedder();
        HybridSearchIndex second = Index(60, trip);
        HybridSearchResult result = await Find(second, "vacation", embedder);
        second.Save();

        Assert.Equal(trip.ItemId, Assert.Single(result.Hits).ItemId);
        Assert.Equal(2, embedder.TextsEmbedded);
        Assert.Contains("Alexandria", SavedText());
    }

    [Fact]
    public async Task Service_KeepsDeletedAndSecretCardsOutOfTheFile()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using (ServiceProvider sp = services.BuildServiceProvider())
        {
            await sp.InitializeMaswaddaStorageAsync();
            Board board = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Pad");
            ICanvasItemRepository items = sp.GetRequiredService<ICanvasItemRepository>();
            CanvasItem Card(CanvasItemType type, string title, string text) =>
                CanvasItem.Create(board.Id, type, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);
            CanvasItem kept = Card(CanvasItemType.Text, "Ops", "Kubernetes upgrade");
            CanvasItem gone = Card(CanvasItemType.Text, "Trip", "Alexandria in August");
            CanvasItem secret = Card(CanvasItemType.Secret, "Bank", "pin 4321");
            await items.SaveBatchAsync([kept, gone, secret]);

            // An earlier run saved all three, the third before it became a Secret.
            HybridSearchIndex earlier = Index(60, Doc("Ops", "Ops\nKubernetes upgrade", kept.Id), Doc("Trip", "Trip\nAlexandria in August", gone.Id), Doc("Bank", "Bank\npin 4321", secret.Id));
            await Find(earlier, "upgrade", new TopicEmbedder());
            earlier.Save();
            Assert.Contains("4321", SavedText());

            IHybridSearchPort search = sp.GetRequiredService<IHybridSearchPort>();
            await search.SearchAsync("kubernetes");
            await items.DeleteBatchAsync([gone.Id]);
        }

        Assert.Equal("Ops Kubernetes upgrade", SavedText());
    }
}

/// <summary>Opt-in: search by meaning with the real local model (see <c>RealModelVoiceTests</c>).</summary>
[Trait("Category", "RealModels")]
[Collection("RealEmbedding")] // one at a time: two copies of the model at once can run out of memory
public sealed class RealModelSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealSearch_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task EndOfALongCard_IsFoundByMeaning_InEnglishAndArabic_AndTheIndexIsKept()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        string english = string.Concat(Enumerable.Repeat("The quarterly budget meeting reviewed invoices, suppliers and office rent. ", 80));
        string arabic = string.Concat(Enumerable.Repeat("راجع اجتماع الميزانية الفصلية الفواتير والموردين وإيجار المكتب. ", 80));
        Guid cat = Guid.Empty;
        string index = Path.Combine(_root, "Data", "search-index.idx");
        for (int run = 0; run < 2; run++)
        {
            var services = new ServiceCollection();
            services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
            services.AddMaswaddaIdrakAi();
            await using ServiceProvider sp = services.BuildServiceProvider();
            await sp.InitializeMaswaddaStorageAsync();
            await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
            if (run == 0)
            {
                Board board = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Pad");
                CanvasItem Card(string title, string text) => CanvasItem.Create(board.Id, CanvasItemType.Text, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);
                CanvasItem ending = Card("Minutes", english + arabic + "The kitten fell asleep on the sofa. نامت القطة الصغيرة على الأريكة.");
                cat = ending.Id;
                await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([ending, Card("Budget", english), Card("ميزانية", arabic)]);
            }

            IHybridSearchPort search = sp.GetRequiredService<IHybridSearchPort>();
            foreach (string query in new[] { "sleeping feline", "حيوان أليف نائم" })
            {
                HybridSearchResult result = await search.SearchAsync(query);
                Assert.Equal(HybridSearchMode.Hybrid, result.Mode);
                Assert.Equal(cat, result.Hits[0].ItemId);
                Assert.Null(result.Hits[0].KeywordRank);
            }
        }

        Assert.True(File.Exists(index));
    }
}
