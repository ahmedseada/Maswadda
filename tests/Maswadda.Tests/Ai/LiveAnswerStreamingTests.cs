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
/// The time to the first words against the time to the whole answer with a REAL chat model, and no reasoning in the
/// preview. Opt-in: set MASWADDA_LIVE_MODEL_DIR to a folder holding the model.
/// </summary>
[Trait("Category", "AiLive")]
public sealed class LiveAnswerStreamingTests(ITestOutputHelper output) : IDisposable
{
    private const string English =
        "The release is planned for Thursday. The installer is ready, but two testers found that the update stops when the disk is full. "
        + "Sara will fix it on Tuesday and Omar will test it on a clean machine. If the fix is late we move the release to Sunday and tell the client.";

    private const string Arabic = "ناقشنا اليوم خطة إطلاق التطبيق الجديد، واتفقنا على أن يكون الإطلاق يوم الخميس بعد انتهاء الاختبارات.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaStream_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task TheFirstWords_ComeBeforeTheWholeAnswer_WhenConfigured()
    {
        string? modelsDir = Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            return;
        }

        Directory.CreateDirectory(_root);
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false); // only the folder given above
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = modelsDir });
        var text = sp.GetRequiredService<IAiTextAssistant>();
        var cards = sp.GetRequiredService<ICardLanguagePort>();
        var threads = sp.GetRequiredService<ISpatialConversationPort>();

        await text.SummarizeAsync(["Load the model first."]);
        await MeasureAsync("summarize", p => text.SummarizeAsync([English], p));
        await MeasureAsync("translate ar-en", p => cards.TranslateAsync(Arabic, TranslationTargetLanguage.English, p));
        await MeasureAsync("rewrite", p => cards.RewriteWithPresetAsync(English, CardRewritePreset.ExecutiveBullets, p));
        foreach (bool think in new[] { false, true })
        {
            string? reasoning = null;
            List<string> shown = await MeasureAsync($"thread reply, reasoning {(think ? "on" : "off")}", async p =>
            {
                AiResult<BranchedReplyResult> reply = await threads.GenerateBranchedReplyAsync([], "What is a good way to test an installer? Answer in three sentences.", think, p);
                reasoning = reply.Value?.ReasoningTrace;
                return reply.IsSuccess ? AiResult<string>.Ok(reply.Value!.Answer) : AiResult<string>.Fail(reply.Message!);
            });
            if (reasoning is { Length: > 40 })
            {
                output.WriteLine($"  reasoning: {reasoning.Length} characters, kept out of the preview");
                Assert.DoesNotContain(shown, s => s.Contains(reasoning[..40], StringComparison.Ordinal));
            }
        }
    }

    private async Task<List<string>> MeasureAsync(string name, Func<IProgress<string>, Task<AiResult<string>>> run)
    {
        var seen = new Seen();
        AiResult<string> result = await run(seen);
        long total = seen.Clock.ElapsedMilliseconds;
        Assert.True(result.IsSuccess, result.Message);
        output.WriteLine($"{name}: first words {seen.First} ms, whole answer {total} ms, {seen.Texts.Count} updates, {seen.Texts.Count(t => t.Length == 0)} restarts");
        if (seen.Texts.Count > 0)
        {
            Assert.InRange(seen.First, 0, total);
        }

        return seen.Texts;
    }

    private sealed class Seen : IProgress<string>
    {
        public Stopwatch Clock { get; } = Stopwatch.StartNew();

        public long First { get; private set; } = -1;

        public List<string> Texts { get; } = [];

        public void Report(string value)
        {
            if (First < 0 && value.Length > 0)
            {
                First = Clock.ElapsedMilliseconds;
            }

            Texts.Add(value);
        }
    }
}
