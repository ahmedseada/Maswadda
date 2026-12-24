using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Tags English and Arabic cards with a REAL small chat model and reports how many match the expected tag. Opt-in: set
/// MASWADDA_LIVE_MODEL_DIR to a folder holding the model (MASWADDA_LIVE_MODEL_TIER=Standard for one above the Tiny size).
/// </summary>
[Trait("Category", "AiLive")]
public sealed class LiveCardTagTests(ITestOutputHelper output) : IDisposable
{
    private static readonly (CardSemanticCategory Expected, string Title, string Text)[] Cards =
    [
        (CardSemanticCategory.Task, "Call the supplier", "Phone Ahmed before Thursday and order 20 more chairs."),
        (CardSemanticCategory.Task, "Release notes", "Write the release notes and send them to the client by Monday."),
        (CardSemanticCategory.Decision, "Database", "We agreed to use PostgreSQL instead of MySQL for the new service."),
        (CardSemanticCategory.Decision, "Launch date", "The team chose 12 March as the launch date. This is final."),
        (CardSemanticCategory.Risk, "Vendor delay", "If the vendor ships late, we could miss the launch and lose the contract."),
        (CardSemanticCategory.Risk, "Single point of failure", "Only one person knows the payment code. If she leaves, we may not be able to fix outages."),
        (CardSemanticCategory.Idea, "Voice notes", "What if users could speak a note and see it appear on the board? It might be fun."),
        (CardSemanticCategory.Idea, "Dark garden theme", "Maybe we could offer a theme inspired by gardens at night."),
        (CardSemanticCategory.Reference, "HTTP status codes", "200 OK, 301 Moved Permanently, 404 Not Found, 500 Internal Server Error."),
        (CardSemanticCategory.Reference, "Office address", "Building 14, Nile Street, Cairo. Wi-Fi name: Office-5G. Reception: extension 100."),
        (CardSemanticCategory.Task, "الاتصال بالمورد", "اتصل بأحمد قبل يوم الخميس واطلب عشرين كرسيًا إضافيًا."),
        (CardSemanticCategory.Task, "التقرير الشهري", "اكتب التقرير الشهري وأرسله إلى المدير يوم الأحد."),
        (CardSemanticCategory.Decision, "قاعدة البيانات", "اتفقنا على استخدام PostgreSQL بدلًا من MySQL في الخدمة الجديدة."),
        (CardSemanticCategory.Decision, "موعد الإطلاق", "اختار الفريق يوم 12 مارس موعدًا نهائيًا للإطلاق."),
        (CardSemanticCategory.Risk, "تأخر المورد", "إذا تأخر المورد في التسليم فقد نخسر العقد ونتأخر عن موعد الإطلاق."),
        (CardSemanticCategory.Risk, "الاعتماد على شخص واحد", "شخص واحد فقط يعرف نظام الدفع، وإذا غادر قد لا نستطيع إصلاح الأعطال."),
        (CardSemanticCategory.Idea, "ملاحظات صوتية", "ماذا لو استطاع المستخدم أن يتكلم فتظهر الملاحظة على اللوحة؟"),
        (CardSemanticCategory.Idea, "سمة جديدة", "ربما نقدم سمة مستوحاة من الحدائق في الليل."),
        (CardSemanticCategory.Reference, "رموز حالة HTTP", "200 نجاح، 301 نقل دائم، 404 غير موجود، 500 خطأ في الخادم."),
        (CardSemanticCategory.Reference, "عنوان المكتب", "مبنى 14، شارع النيل، القاهرة. هاتف الاستقبال: 100.")
    ];

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaLiveTags_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task Cards_AreTaggedByTheRealModel_WhenConfigured()
    {
        string? modelsDir = Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            return;
        }

        _ = Enum.TryParse(Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_TIER"), out AiModelTier tier);
        Directory.CreateDirectory(_tempRoot);
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false); // only the folder given above
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            IdrakModelsDirectory = modelsDir,
            ModelTier = tier
        });
        ICardClassifierPort classifier = sp.GetRequiredService<ICardClassifierPort>();

        int matched = 0;
        foreach ((CardSemanticCategory expected, string title, string text) in Cards)
        {
            var clock = Stopwatch.StartNew();
            AiResult<CardClassificationResult> tag = await classifier.ClassifyCardAsync(title, text);
            Assert.True(tag.IsSuccess, tag.Message);
            Assert.DoesNotContain("no chat model", tag.Value!.Reason, StringComparison.Ordinal);
            bool match = tag.Value.Category == expected;
            matched += match ? 1 : 0;
            output.WriteLine($"{(match ? "ok   " : "WRONG")} {expected,-9} -> {tag.Value.Category,-9} {clock.ElapsedMilliseconds,6} ms  {title}  [{tag.Value.Reason}]");
        }

        output.WriteLine($"MATCHED {matched} of {Cards.Length}");
    }
}
