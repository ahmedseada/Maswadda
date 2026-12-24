using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>R3: the chat beside the pad. The replies are scripted, except in the opt-in test at the end.</summary>
[Trait("Category", "Ai")]
public sealed class PadChatTests(ITestOutputHelper output) : IDisposable
{
    private const int Context = 1024;

    private static readonly GenerationOptions Options = new() { NumCtx = Context };

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaPadChat_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task TheModelGets_TheCards_TheConversation_AndTheNewMessage()
    {
        using PretrainedModel tiny = Tiny();
        FakeChatModel model = FakeChatModel.Script(FakeChatModel.Answer("On 12 May.", "The card says so."));
        var seen = new List<string>();
        IdrakPadChatService.FittedChat fitted = IdrakPadChatService.Fit(
            Chat(tiny), "Be brief.", new PadChatRequest(["Hosting: Frankfurt"], [new("user", "Where?"), new("assistant", "Frankfurt.")], " When? ", true), Context);

        ConversationReply reply = await IdrakPadChatService.AskAsync(model, fitted, true, Options, new Preview(seen.Add), default);

        ChatRequest request = Assert.Single(model.Requests);
        Assert.Equal(["system", "user", "assistant", "user"], request.Messages.Select(m => m.Role));
        Assert.Contains("Hosting: Frankfurt", request.Messages[0].Content, StringComparison.Ordinal);
        Assert.Equal("When?", request.Messages[^1].Content);
        PadChatReply answer = IdrakPadChatService.ToReply(reply, fitted.Notice).Value!;
        Assert.Equal(new PadChatReply("On 12 May.", "The card says so.", null), answer);
        Assert.Equal("On 12 May.", seen[^1]);
        Assert.DoesNotContain(seen, t => t.Contains("The card says so", StringComparison.Ordinal));
    }

    [Fact]
    public void CardsThatDoNotFit_AreCut_AndTheUserIsTold()
    {
        using PretrainedModel tiny = Tiny();
        ChatGenerator chat = Chat(tiny);

        IdrakPadChatService.FittedChat fitted = IdrakPadChatService.Fit(
            chat, "Be brief.", new PadChatRequest([new string('a', 3000)], [], "When?", false), Context);

        Assert.Contains("cards are longer", fitted.Notice, StringComparison.Ordinal);
        Assert.StartsWith("Be brief.", fitted.Messages[0].Content, StringComparison.Ordinal);
        Assert.InRange(fitted.Messages[0].Content.Count(c => c == 'a'), 400, 520);
        Assert.Equal("When?", fitted.Prompt);
        Assert.True(Tokens(chat, fitted) + fitted.ReplyTokens <= Context);
    }

    [Fact]
    public void ALongConversation_LosesItsOldestQuestionsWithTheirAnswers_NeverTheCards()
    {
        using PretrainedModel tiny = Tiny();
        ChatGenerator chat = Chat(tiny);
        List<ConversationTurnInput> history = [.. Enumerable.Range(0, 10).SelectMany(i => new[]
        {
            new ConversationTurnInput("user", $"question {i} {new string('q', 60)}"), new ConversationTurnInput("assistant", $"answer {i} {new string('r', 60)}")
        })];

        IdrakPadChatService.FittedChat fitted = IdrakPadChatService.Fit(chat, "Be brief.", new PadChatRequest(["the card"], history, "When?", false), Context);

        Assert.Contains("oldest messages", fitted.Notice, StringComparison.Ordinal);
        Assert.Contains("the card", fitted.Messages[0].Content, StringComparison.Ordinal);
        Assert.Equal("user", fitted.Messages[1].Role);
        Assert.StartsWith("answer 9", fitted.Messages[^1].Content, StringComparison.Ordinal);
        Assert.InRange(fitted.Messages.Count, 3, 19);
        Assert.True(Tokens(chat, fitted) + fitted.ReplyTokens <= Context);
        Assert.Null(IdrakPadChatService.Fit(chat, "Be brief.", new PadChatRequest(["the card"], history[^2..], "When?", false), Context).Notice);
    }

    [Theory]
    [InlineData("", null, "empty reply")]
    [InlineData("", "I wonder", "only reasoned")]
    [InlineData("<think>I wonder</think>", null, "only reasoned")]
    public void AReplyWithoutAnAnswer_IsAFailure(string content, string? thinking, string message)
    {
        AiResult<PadChatReply> result = IdrakPadChatService.ToReply(new ConversationReply(FakeChatModel.Answer(content, thinking), "stop", null, [], 0, false), null);

        Assert.False(result.IsSuccess);
        Assert.Contains(message, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplyThatRanOutOfRoom_SaysSo() => Assert.Contains("stops early",
        IdrakPadChatService.ToReply(new ConversationReply(FakeChatModel.Answer("One, two"), "length", null, [], 0, false), null).Value!.Notice, StringComparison.Ordinal);

    [Fact]
    public async Task Cancel_EndsTheReply()
    {
        using PretrainedModel tiny = Tiny();
        using var cancel = new CancellationTokenSource();
        ChatGenerator chat = Chat(tiny);
        IdrakPadChatService.FittedChat fitted = IdrakPadChatService.Fit(chat, "Be brief.", new PadChatRequest([], [], "Hi", false), Context);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            IdrakPadChatService.AskAsync(chat, fitted, false, Options with { NumPredict = 200, Temperature = 0 }, new Preview(_ => cancel.Cancel()), cancel.Token));
    }

    [Fact]
    public async Task WithoutAModel_ItSaysHowToFixIt()
    {
        await using ServiceProvider sp = await StartAsync(null);

        AiResult<PadChatReply> result = await sp.GetRequiredService<IPadChatPort>().ReplyAsync(new PadChatRequest([], [], "Hi", false));

        Assert.Equal(AiCapabilityStatus.NotConfigured, result.Status);
        Assert.Contains("Chat beside the pad", result.Message, StringComparison.Ordinal);
    }

    /// <summary>Opt-in: a made-up conversation in both languages; the second and third questions need the ones before.</summary>
    [Theory]
    [InlineData("Qwen3-0.6B", false)]
    [InlineData("Qwen3-1.7B", false)]
    [InlineData("Qwen3-1.7B", true)]
    [Trait("Category", "RealModels")]
    public async Task RealModel_TalksAboutTheCards(string modelName, bool think)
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
        IPadChatPort port = sp.GetRequiredService<IPadChatPort>();
        string[] cards =
        [
            "Hosting meeting\nWe compared three providers. Decision: the shop moves to the server in Frankfurt on 12 May. Sara tests the backup first.",
            "رحلة الإسكندرية\nسنسافر إلى الإسكندرية يوم 3 أغسطس بالقطار، والفندق محجوز لأربع ليال باسم أحمد."
        ];
        (string Question, string[] Expected)[] questions =
        [
            ("Where does the shop move, in one sentence?", ["Frankfurt"]),
            ("And when?", ["12 May", "May 12"]),
            ("Who has to do something before that?", ["Sara"]),
            ("متى نسافر إلى الإسكندرية؟", ["3", "٣"])
        ];
        var history = new List<ConversationTurnInput>();
        int right = 0;
        foreach ((string question, string[] expected) in questions)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? first = null;
            AiResult<PadChatReply> result = await port.ReplyAsync(new PadChatRequest(cards, history, question, think), new Preview(_ => first ??= watch.Elapsed));
            string answer = result.Value?.Answer ?? $"FAILED: {result.Message}";
            right += result.IsSuccess && expected.Any(e => answer.Contains(e, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
            output.WriteLine($"{question} [first words {first?.TotalSeconds:0.0} s, all {watch.Elapsed.TotalSeconds:0.0} s] => {answer.ReplaceLineEndings(" / ")} | reasoning: {result.Value?.Reasoning?.Length ?? 0} characters | {result.Value?.Notice}");
            if (result.IsSuccess)
            {
                history.AddRange([new("user", question), new("assistant", answer)]);
            }
        }

        AiResult<PadChatReply> tooMuch = await port.ReplyAsync(new PadChatRequest([cards[0], string.Concat(Enumerable.Repeat("The garden needs water on Monday. ", 900))], [], questions[0].Question, think));
        output.WriteLine($"Too many cards => {tooMuch.Value?.Answer.ReplaceLineEndings(" / ") ?? tooMuch.Message} | {tooMuch.Value?.Notice}");
        output.WriteLine($"{modelName}, thinking {think}: {right} of 4 answers hold the fact");
        Assert.True(right >= 2, $"{right} of 4");
        Assert.Contains("cards are longer", tooMuch.Value?.Notice ?? string.Empty, StringComparison.Ordinal);
    }

    private static ChatGenerator Chat(PretrainedModel model) => new(model.CreateGenerator(), new ChatMLTemplate());

    private static int Tokens(ChatGenerator chat, IdrakPadChatService.FittedChat fitted) =>
        chat.Generator.Tokenizer.Encode(chat.RenderPrompt(new ChatRequest([.. fitted.Messages, new ChatMessage("user", fitted.Prompt)], Think: false))).Count;

    // A model with drawn weights and one token per character: enough to count and to cancel.
    private PretrainedModel Tiny() => PretrainedModel.Create(
        Path.Combine(_root, "tiny"),
        new DecoderSpec
        {
            Vocabulary = 100, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = Context,
            Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true
        },
        "Qwen3ForCausalLM",
        new ModelFiles { Tokenizer = RepeatStopTests.WriteTokenizer(_root) },
        new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 15 });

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

    private sealed class Preview(Action<string> onReport) : IProgress<string>
    {
        public void Report(string value) => onReport(value);
    }
}
