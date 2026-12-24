using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Text.Retrieval;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ai;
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
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>S2: a question over every pad. The model is scripted, except in the opt-in test at the end.</summary>
[Trait("Category", "Ai")]
public sealed class AskPadsTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaAskPads_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("What did we decide about hosting?", "Hosting")]
    [InlineData("ماذا قررنا في الاستضافة؟", "الاستضافة")]
    public async Task OnlyCardsAboutTheQuestion_AreFound_NotEveryCardWithAQuestionWord(string question, string title)
    {
        var index = new HybridSearchIndex();
        index.Upsert(Doc("Hosting", "The team decided: hosting stays on the second server."));
        index.Upsert(Doc("الاستضافة", "قررنا الاستضافة على الخادم الثاني"));
        index.Upsert(Doc("Party", "What we did about the cake"));
        index.Upsert(Doc("حفلة", "ماذا نشتري في الحفلة"));

        HybridSearchResult found = await index.SearchAsync(question, 6, null, null, null, null, default, everyPassage: true);

        Assert.Equal(title, Assert.Single(found.Hits).Title);
        Assert.Contains(title, found.Hits[0].Passage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongCard_GivesEveryPassageThatFits()
    {
        string filler = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"filler{i}"));
        var index = new HybridSearchIndex();
        index.Upsert(Doc("Minutes", $"Hosting costs 40 a month. {filler} Hosting moves in May."));

        Assert.Single((await index.SearchAsync("hosting", 6, null, null, null, null, default)).Hits);
        IReadOnlyList<HybridSearchHit> passages = (await index.SearchAsync("hosting", 6, null, null, null, null, default, everyPassage: true)).Hits;

        Assert.Equal(2, passages.Count);
        Assert.Contains(passages, p => p.Passage.Contains("40 a month", StringComparison.Ordinal));
        Assert.Contains(passages, p => p.Passage.Contains("in May", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("It stays on the second server [2].", new[] { 2 })]
    [InlineData("It stays on the second server.", new int[0])]
    public async Task TheAnswersNumbers_LeadToTheCards(string reply, int[] cited)
    {
        HybridSearchResult found = Found("Price", "Hosting");
        RagAnswer answer = await IdrakCitedAnswerService.AskAsync(
            new ScriptedModel(reply), "Where?", [.. found.Hits.Select(h => new AnswerSource(h.Title, h.Passage))], default);

        PadsAnswer pads = IdrakAskPadsService.ToAnswer(answer, found).Value!;

        Assert.Equal(reply, pads.Text);
        Assert.Equal(cited, pads.Cited.Select(c => c.Number));
        Assert.Equal(found.Hits.Select(h => h.ItemId), pads.Read.Select(c => c.ItemId));
        Assert.All(pads.Cited, c => Assert.Equal(found.Hits[c.Number - 1].ItemId, c.ItemId));
        Assert.Equal("words only", pads.Notice);
    }

    [Fact]
    public async Task AnEmptyReply_IsAFailure()
    {
        HybridSearchResult found = Found("Hosting");
        RagAnswer answer = await IdrakCitedAnswerService.AskAsync(new ScriptedModel(" "), "Where?", [new AnswerSource("Hosting", "x")], default);

        AiResult<PadsAnswer> result = IdrakAskPadsService.ToAnswer(answer, found);

        Assert.False(result.IsSuccess);
        Assert.Contains("empty", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAModel_ItSaysHowToFixIt()
    {
        await using ServiceProvider sp = await StartAsync(null);

        AiResult<PadsAnswer> result = await sp.GetRequiredService<IAskPadsPort>().AskAsync("What about hosting?");

        Assert.Equal(AiCapabilityStatus.NotConfigured, result.Status);
        Assert.Contains("Ask my pads", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenNoCardFits_TheModelIsNotLoaded_AndTheKeywordSearchIsNamed()
    {
        // A folder that looks like a chat model but cannot be loaded: any use of it would fail.
        string model = Path.Combine(_root, "models", "Broken-0.6B");
        Directory.CreateDirectory(model);
        await File.WriteAllTextAsync(Path.Combine(model, "config.json"),
            """{"architectures":["Qwen3ForCausalLM"],"model_type":"qwen3","num_hidden_layers":2,"num_attention_heads":4,"num_key_value_heads":2,"hidden_size":64,"head_dim":16,"intermediate_size":128,"vocab_size":256,"max_position_embeddings":1024}""");
        await File.WriteAllBytesAsync(Path.Combine(model, "model.safetensors"), new byte[4096]);
        await using ServiceProvider sp = await StartAsync(Path.Combine(_root, "models"));
        await AddPadAsync(sp, "Home", ("Groceries", "Milk, eggs and bread"));
        IAskPadsPort port = sp.GetRequiredService<IAskPadsPort>();

        AiResult<PadsAnswer> nothing = await port.AskAsync("What did we decide about hosting?");
        AiResult<PadsAnswer> match = await port.AskAsync("How much milk?");

        Assert.True(nothing.IsSuccess, nothing.Message);
        Assert.Null(nothing.Value!.Text);
        Assert.Empty(nothing.Value.Read);
        Assert.Contains("keyword search only", nothing.Value.Notice, StringComparison.OrdinalIgnoreCase);
        Assert.False(match.IsSuccess); // this one did need the model
    }

    /// <summary>Opt-in: made-up cards on two pads, asked in both languages, with the search model and the chat models installed.</summary>
    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [Trait("Category", "RealModels")]
    public async Task RealModel_AnswersFromThePads(string modelName)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        await using ServiceProvider sp = await StartAsync(models);
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        DiscoveredIdrakModel? model = sp.GetRequiredService<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates
            .FirstOrDefault(m => m.Path.Contains(modelName, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{modelName} is not installed.");
            return;
        }

        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(AiModelSlot.Chat), model.Path));
        await AddPadAsync(sp, "Website",
            ("Hosting meeting", "We compared three providers. Decision: the shop moves to the server in Frankfurt on 12 May, because it is close to our customers."),
            ("Budget", "The yearly budget for servers is 900 euro. Sara approves anything above it."),
            ("Logo", "The new logo is navy and sand. A dark version is still missing."));
        await AddPadAsync(sp, "السفر",
            ("رحلة الإسكندرية", "سنسافر إلى الإسكندرية يوم 3 أغسطس بالقطار، والفندق محجوز لأربع ليال باسم أحمد."),
            ("قائمة الحقائب", "ملابس البحر وواقي الشمس والكاميرا."));
        IAskPadsPort port = sp.GetRequiredService<IAskPadsPort>();

        (string Question, string? Card, string[] Expected)[] questions =
        [
            ("What did we decide about hosting?", "Hosting meeting", ["Frankfurt"]),
            ("Who approves spending above the server budget?", "Budget", ["Sara"]),
            ("متى نسافر إلى الإسكندرية؟", "رحلة الإسكندرية", ["3", "٣"]),
            ("How long is the hotel in Alexandria booked for?", "رحلة الإسكندرية", ["four", "4"]),
            ("What is the wifi password?", null, [])
        ];
        int right = 0, cited = 0;
        foreach ((string question, string? card, string[] expected) in questions)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            AiResult<PadsAnswer> result = await port.AskAsync(question);
            Assert.True(result.IsSuccess, result.Message);
            PadsAnswer answer = result.Value!;
            right += card is not null && expected.Any(e => answer.Text?.Contains(e, StringComparison.OrdinalIgnoreCase) == true) ? 1 : 0;
            cited += card is not null && answer.Cited.Any(c => c.Title == card) ? 1 : 0;
            output.WriteLine($"{question} [{watch.Elapsed.TotalSeconds:0.0} s] => {answer.Text?.ReplaceLineEndings(" / ") ?? "(nothing fits, model not asked)"}"
                + $" | cited: {string.Join(", ", answer.Cited.Select(c => c.Title))} | read: {string.Join(", ", answer.Read.Select(c => c.Title))} | {answer.Notice}");
        }

        output.WriteLine($"{modelName}: {right} of 4 answers hold the fact, {cited} of 4 name the right card");
        Assert.True(right >= 2, $"{right} of 4");
    }

    private static SearchDocument Doc(string title, string text) => new(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Text, title, text);

    private static HybridSearchResult Found(params string[] titles) => new(
        [.. titles.Select((t, i) => new HybridSearchHit(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Text, t, t, 1, i + 1, null) { Passage = $"About {t}" })],
        HybridSearchMode.KeywordOnly, "words only");

    private async Task<ServiceProvider> StartAsync(string? models)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models ?? Path.Combine(_root, "none") });
        return sp;
    }

    private static async Task AddPadAsync(ServiceProvider sp, string pad, params (string Title, string Text)[] cards)
    {
        Board board = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync(pad);
        await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([.. cards.Select(c =>
            CanvasItem.Create(board.Id, CanvasItemType.Text, c.Title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: c.Text))]);
    }

    private sealed class ScriptedModel(string reply) : IChatModel
    {
        public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatChunk(new ChatDelta(reply, string.Empty, []), Done: true, "stop", new ChatMessage("assistant", reply));
        }
    }
}
