using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>Every text the user reads comes in pieces, and ends as the same text as without a preview.</summary>
[Trait("Category", "Ai")]
public sealed class LiveTextTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaLive_").FullName;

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
    public void Reasoning_IsShownBeforeTheAnswer_AndNothingWhenTheTemplateOpenedIt()
    {
        var seen = new Seen();
        var hidden = new Seen();
        var plain = new List<string>();
        ChatDelta[] pieces = [new(string.Empty, "Let me", []), new(string.Empty, " see.", []), new("On", string.Empty, []), new(" 12 May.", string.Empty, [])];
        LiveAnswer[] answers = [new(seen), new(hidden, isHidden: true), new(new TextOnly(plain))];
        foreach (ChatDelta piece in pieces)
        {
            foreach (LiveAnswer answer in answers)
            {
                answer.Add(piece);
            }
        }

        Assert.Equal(["(Let me)", "(Let me see.)", "On", "On 12 May."], seen.All);
        Assert.Empty(hidden.All);
        Assert.Equal(["On", "On 12 May."], plain);
    }

    [Fact]
    public void OfAnAnswerNobodyCanRead_OnlyTheReasoningIsShown()
    {
        var seen = new Seen();
        ReasoningPreview preview = ReasoningPreview.Of(seen)!;
        preview.ReportReasoning("Which cards?");
        preview.Report("{\"steps\":");

        Assert.Equal(["(Which cards?)"], seen.All);
        Assert.Null(ReasoningPreview.Of(new TextOnly([])));
    }

    /// <summary>With a tiny model of drawn weights: what it writes means nothing, but it comes through the real path.</summary>
    [Fact]
    public async Task EveryTextFeature_ReportsItsPieces()
    {
        await using ServiceProvider sp = await StartAsync();
        var text = sp.GetRequiredService<IAiTextAssistant>();
        var language = sp.GetRequiredService<ICardLanguagePort>();
        var bullets = sp.GetRequiredService<IBulletSuggestionPort>();
        var cited = sp.GetRequiredService<ICitedAnswerPort>();
        (string Name, Func<IProgress<string>?, Task<string?>> Run)[] features =
        [
            ("rewrite", async p => (await text.RewriteAsync("Hello there", "Shorter", p)).Value),
            ("free text", async p => (await text.GenerateAsync(new AiTextRequest("Hello") { MaxTokens = 40, Preview = p })).Value),
            ("title", async p => (await language.CondenseTitleAsync("Hello there", 6, p)).Value),
            ("bullets", async p => (await bullets.SuggestBulletsAsync("Hello there", 6, p)).Value is { } list ? string.Join('|', list) : null),
            ("cited answer", async p => (await cited.AnswerAsync("Where?", [new AnswerSource("Note", "In Paris")], p)).Value),
        ];

        foreach ((string name, Func<IProgress<string>?, Task<string?>> run) in features)
        {
            // The features draw their words, so this model may end a reply after one letter: then it is asked again.
            int most = 0;
            for (int asked = 0; asked < 20 && most < 2; asked++)
            {
                var seen = new Seen();
                await run(seen);
                most = Math.Max(most, seen.All.Count);
            }

            Assert.True(most > 1, $"{name}: {most} pieces");
        }
    }

    [Fact]
    public async Task ACompletion_ReportsItsPieces_AndIsTheTextIdrakGives()
    {
        using PretrainedModel model = Tiny();
        var options = new GenerationOptions { Temperature = 0, TopK = 1, NumPredict = 40, NumCtx = 512 };
        var seen = new Seen();

        (string streamed, GenerationStats stats) = await IdrakFim.GenerateOnceAsync(model, "int a", options, default, seen);
        var (whole, _, wholeStats) = await model.CreateGenerator().GenerateAsync("int a", options);

        Assert.Equal((whole, wholeStats.GeneratedTokens), (streamed, stats.GeneratedTokens));
        Assert.True(seen.All.Count > 1);
        Assert.Equal(ModelOutputCleaner.CleanFim(streamed), seen.All[^1]);
    }

    private PretrainedModel Tiny() => PretrainedModel.Create(
        Path.Combine(_root, "models", "tiny"),
        new DecoderSpec
        {
            Vocabulary = 100, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = 2048,
            Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true
        },
        "Qwen3ForCausalLM",
        new ModelFiles { Tokenizer = RepeatStopTests.WriteTokenizer(_root) },
        new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 15 });

    private async Task<ServiceProvider> StartAsync()
    {
        Tiny().Dispose();
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        AppSettings settings = AppSettings.Default with { EnableAiFeatures = true, AiDevice = "cpu", IdrakModelsDirectory = Path.Combine(_root, "models") };
        await sp.GetRequiredService<ISettingsService>().SaveAsync(ModelSlotBindings.With(settings, ModelSlotBindings.Chat, Path.Combine(_root, "models", "tiny")));
        return sp;
    }

    // The reasoning is written in brackets.
    private sealed class Seen : IAnswerPreview
    {
        public List<string> All { get; } = [];

        public void Report(string value) => All.Add(value);

        public void ReportReasoning(string value) => All.Add($"({value})");
    }

    private sealed class TextOnly(List<string> seen) : IProgress<string>
    {
        public void Report(string value) => seen.Add(value);
    }
}
