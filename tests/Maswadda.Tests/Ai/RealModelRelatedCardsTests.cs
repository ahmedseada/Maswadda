using System.Diagnostics;
using System.Globalization;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Opt-in: related cards and suggested links with the real local model (see <c>RealModelVoiceTests</c>), on made-up English
/// and Arabic cards. Cards with the same topic letter belong together; topic "-" belongs with nothing.
/// </summary>
[Trait("Category", "RealModels")]
[Collection("RealEmbedding")]
public sealed class RealModelRelatedCardsTests(ITestOutputHelper output) : IDisposable
{
    internal static readonly (char Topic, string Title, string Text)[] Cards =
    [
        ('a', "Supplier invoices", "Pay the March invoices from the two printing suppliers before the 15th."),
        ('a', "فواتير الموردين", "سداد فواتير شهر مارس لشركات الطباعة قبل منتصف الشهر."),
        ('a', "Late payment", "The paper vendor sent a reminder: their bill is overdue by ten days."),
        ('b', "Login bug", "Users are signed out at random after the session token expires. Fix the refresh call."),
        ('b', "مشكلة تسجيل الدخول", "المستخدم يخرج من التطبيق فجأة عند انتهاء صلاحية الجلسة."),
        ('b', "Auth review", "Check how the web client renews access tokens and stores the cookie."),
        ('c', "Alexandria trip", "Book the train and a hotel near the sea for the August holiday."),
        ('c', "رحلة الإسكندرية", "حجز القطار وفندق على البحر لإجازة أغسطس."),
        ('c', "Packing list", "Swimsuits, sunscreen, beach towels and the camera."),
        ('d', "Lentil soup", "Red lentils, onion, cumin and lemon. Simmer for 25 minutes, then blend."),
        ('d', "وصفة شوربة العدس", "عدس أحمر وبصل وكمون وليمون، يطهى نصف ساعة ثم يضرب في الخلاط."),
        ('e', "Backup plan", "Nightly PostgreSQL dump to the second server, keep 14 days, test the restore monthly."),
        ('e', "نسخ احتياطي لقاعدة البيانات", "نسخة يومية من قاعدة البيانات على خادم آخر مع تجربة الاستعادة كل شهر."),
        ('e', "Database restore drill", "Restore last night's dump on staging and compare the row counts."),
        ('f', "Knee exercises", "Physiotherapist: straight leg raises and slow squats, three sets every morning."),
        ('f', "تمارين الركبة", "تمارين العلاج الطبيعي للركبة كل صباح ثلاث مجموعات."),
        ('g', "Hiring", "Interview two junior backend developers on Tuesday; ask about SQL and testing."),
        ('g', "مقابلات التوظيف", "مقابلة مطورين مبتدئين يوم الثلاثاء وأسئلة عن قواعد البيانات والاختبارات."),
        ('h', "Kitchen repaint", "Two coats of washable white paint; cover the cabinets and buy masking tape."),
        ('h', "دهان المطبخ", "طلاء المطبخ باللون الأبيض وتغطية الخزائن قبل البدء."),
        ('-', "Birthday gift", "Yasmin likes puzzles and watercolours."),
        ('-', "Parking", "Level B2, spot 114."),
        ('-', "Quote", "Simplicity is the ultimate sophistication."),
        ('-', "عنوان الطبيب", "شارع النيل، الدور الثالث، بجوار الصيدلية."),
        ('-', "Bird watching", "Saw a hoopoe and two kingfishers by the canal."),
        ('-', "TODO", "Call back.")
    ];

    /// <summary>A second set, kept apart from choosing the cut-off: one work project, so even unrelated cards share its words, and longer cards.</summary>
    internal static readonly (char Topic, string Title, string Text)[] ProjectCards =
    [
        ('a', "Checkout crash", "The mobile checkout crashes when the coupon field is empty. Stack trace points at the price calculator. Reproduced on Android 14 and on the staging build from Monday."),
        ('a', "Coupon validation", "Empty or expired coupon codes must show a message and must not break the total. Add unit tests for the price calculator."),
        ('a', "عطل صفحة الدفع", "يتوقف التطبيق عند الدفع إذا كانت خانة كود الخصم فارغة."),
        ('b', "Release checklist", "Tag the version, build the installer, sign it, write release notes, publish on the store and tell the support team."),
        ('b', "خطوات الإصدار", "بناء المثبت وتوقيعه وكتابة ملاحظات الإصدار ثم النشر في المتجر وإبلاغ فريق الدعم."),
        ('b', "Version 3.2 notes", "What changed in this release: faster start, new export, fixes for the installer."),
        ('c', "Customer interviews", "Talked to six shop owners. Most want a daily sales summary on the phone and do not open the web dashboard."),
        ('c', "Daily sales summary", "Idea: send shop owners a short report of today's sales every evening as a notification."),
        ('c', "مقابلات أصحاب المتاجر", "يريد معظم أصحاب المتاجر ملخصا يوميا للمبيعات على الهاتف."),
        ('d', "Server costs", "The cloud bill rose by 30 percent in October because of the image storage and two forgotten test machines."),
        ('d', "تكلفة الخوادم", "ارتفعت فاتورة السحابة بسبب تخزين الصور وأجهزة اختبار منسية."),
        ('d', "Image storage clean-up", "Delete product pictures of closed shops and compress the rest to lower the storage bill."),
        ('-', "Sprint retrospective", "Meetings were too long; keep the stand-up under ten minutes and write decisions down."),
        ('-', "Office move", "The new desk plan is on the wall. Bring your monitor on Thursday."),
        ('-', "Brand colours", "Navy #1B2A49, sand #E8DCC4, accent coral. Logo needs a dark version."),
        ('-', "إجازة الفريق", "إجازات شهر ديسمبر: أحمد من ١٠ إلى ١٤ وسارة من ٢٢ إلى ٣١.")
    ];

    /// <summary>Time for a full workspace: 500 cards on 10 pads (made-up words), from an empty index and then from the kept one.</summary>
    [Fact]
    public async Task ManyCards_AreReadOnce_AndThenComparedAtOnce()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        await using ServiceProvider sp = await StartAsync(models);
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        string[] words = [.. Cards.Concat(ProjectCards).SelectMany(c => (c.Title + " " + c.Text).Split(' '))];
        var random = new Random(1);
        CanvasItem last = null!;
        Board pad = null!;
        for (int b = 0; b < 10; b++)
        {
            pad = await workspace.CreateBoardAsync($"Pad {b}");
            List<CanvasItem> items = [.. Enumerable.Range(0, 50).Select(i => Card(pad.Id, $"Card {b}-{i}", string.Join(' ', Enumerable.Range(0, 40).Select(_ => words[random.Next(words.Length)]))))];
            await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync(items);
            last = items[^1];
        }

        IRelatedCardsPort port = sp.GetRequiredService<IRelatedCardsPort>();
        var watch = Stopwatch.StartNew();
        RelatedCardsResult found = await port.FindForCardAsync(last.Id);
        Assert.True(found.State == RelatedCardsState.Compared, found.Message);
        long first = watch.ElapsedMilliseconds;
        watch.Restart();
        await port.FindForCardAsync(last.Id);
        long card = watch.ElapsedMilliseconds;
        watch.Restart();
        await port.FindPairsAsync(pad.Id);
        output.WriteLine($"500 cards on {Environment.ProcessorCount} threads: first list {first} ms with the model load, next list {card} ms, pairs of a pad of 50 {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Ctrl+P's own search in a fresh app: the first query already finds cards that hold none of its words.</summary>
    [Fact]
    public async Task QuickOpenSearch_FindsByMeaning_FromTheFirstQuery()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        await using ServiceProvider sp = await StartAsync(models);
        Board pad = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Pad");
        List<CanvasItem> items = [.. Cards.Select(c => Card(pad.Id, c.Title, c.Text))];
        await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync(items);
        List<SearchableCard> cards = [.. items.Select(i => new SearchableCard(i.Id, pad.Id, "Pad", i.Title!, i.TextContent!, "NOTE", i.ItemType, i.UpdatedAt, true))];
        var search = new HybridCardSearchProvider(sp.GetRequiredService<IHybridSearchPort>(), new KeywordCardSearchProvider(sp.GetRequiredService<ITextSearchMatcherPort>()));

        int right = 0;
        (string Query, char Topic)[] queries = [("cooking", 'd'), ("money we owe", 'a'), ("holiday by the beach", 'c'), ("وجبة طعام", 'd')];
        foreach ((string query, char topic) in queries)
        {
            var watch = Stopwatch.StartNew();
            IReadOnlyList<CardSearchHit> hits = await search.SearchAsync(query, cards, 12);
            bool found = hits.Count > 0 && Cards[items.FindIndex(i => i.Id == hits[0].Card.Id)].Topic == topic;
            right += found ? 1 : 0;
            output.WriteLine($"{query}: {watch.ElapsedMilliseconds} ms, {(found ? "right" : "WRONG")}: {string.Join(" | ", hits.Take(3).Select(h => h.Card.Title))}");
        }

        Assert.InRange(right, 3, queries.Length);
    }

    private static CanvasItem Card(Guid pad, string title, string text) =>
        CanvasItem.Create(pad, CanvasItemType.Text, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);

    private async Task<ServiceProvider> StartAsync(string models)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi();
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        return sp;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealRelated_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // The numbers are in docs/MASWADDA-AI-FEATURES.md (S3, O9): with the multilingual MiniLM (118M), set 1 gave 13 of 16 and 1 wrong, set 2 gave 8 of 12 and 2 wrong.
    [Theory]
    [InlineData(1, 13, 1)]
    [InlineData(2, 8, 2)]
    public async Task CardsOfOneTopic_AreRelated_AcrossLanguages(int set, int atLeast, int atMostWrong)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        (char Topic, string Title, string Text)[] cards = set == 1 ? Cards : ProjectCards;
        await using ServiceProvider sp = await StartAsync(models);
        Board pad = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Pad");
        List<CanvasItem> items = [.. cards.Select(c => Card(pad.Id, c.Title, c.Text))];
        CanvasItem secret = CanvasItem.Create(pad.Id, CanvasItemType.Secret, cards[0].Title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: cards[0].Text);
        ICanvasItemRepository repository = sp.GetRequiredService<ICanvasItemRepository>();
        await repository.SaveBatchAsync([.. items, secret]);
        Dictionary<Guid, (char Topic, string Title)> byId = items.Zip(cards).ToDictionary(p => p.First.Id, p => (p.Second.Topic, p.Second.Title));

        IRelatedCardsPort port = sp.GetRequiredService<IRelatedCardsPort>();
        var watch = Stopwatch.StartNew();
        Task<RelatedPairsResult> comparing = port.FindPairsAsync(pad.Id, 100);
        await Task.Delay(500);
        CanvasItem late = Card(pad.Id, cards[0].Title, cards[0].Text);
        await repository.SaveAsync(late);
        Assert.False(comparing.IsCompleted, "A card save must not wait until the cards are compared.");
        RelatedPairsResult result = await comparing;
        Assert.True(result.State == RelatedCardsState.Compared, result.Message);
        result = result with { Pairs = [.. result.Pairs.Where(p => byId.ContainsKey(p.FirstItemId) && byId.ContainsKey(p.SecondItemId))] };
        long first = watch.ElapsedMilliseconds;
        RelatedCardsResult lateResult = await port.FindForCardAsync(late.Id);
        Assert.Equal(items[0].Id, lateResult.Cards[0].ItemId);
        Assert.DoesNotContain(lateResult.Cards, c => c.ItemId == secret.Id);
        Assert.Equal(RelatedCardsState.NothingToCompare, (await port.FindForCardAsync(secret.Id)).State);
        await repository.DeleteBatchAsync([late.Id]);
        watch.Restart();
        RelatedCardsResult invoice = await port.FindForCardAsync(items[0].Id);
        long again = watch.ElapsedMilliseconds;

        bool Right(RelatedPair p) => byId[p.FirstItemId].Topic != '-' && byId[p.FirstItemId].Topic == byId[p.SecondItemId].Topic;
        foreach (RelatedPair p in result.Pairs)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{p.Score:0.00} {(Right(p) ? "right" : "WRONG")} {byId[p.FirstItemId].Title} | {byId[p.SecondItemId].Title}"));
        }

        int right = result.Pairs.Count(Right);
        int wrong = result.Pairs.Count - right;
        int expected = cards.Where(c => c.Topic != '-').GroupBy(c => c.Topic).Sum(g => g.Count() * (g.Count() - 1) / 2);
        output.WriteLine($"{right} of {expected} related pairs found, {wrong} wrong; first run {first} ms with the model load, next {again} ms");
        Assert.InRange(right, atLeast, expected);
        Assert.InRange(wrong, 0, atMostWrong);
        Assert.Equal(cards[0].Topic, byId[invoice.Cards[0].ItemId].Topic);
    }
}
