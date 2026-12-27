using Idrak.Abstraction;
using Idrak.Abstraction.Formats;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Models.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>M11 behind the panel: the choices, the plan of each format, loading, and copies. The model is a tiny one made here; no GGUF is converted.</summary>
[Trait("Category", "Ai")]
public sealed class ChatModelSettingsServiceTests : IAsyncLifetime
{
    private static readonly ChatModelTarget Chat = new(null, IsAgent: false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaModelSettings_{Guid.NewGuid():N}");
    private ServiceProvider _services = null!;
    private IdrakModelHost _host = null!;
    private ISettingsService _settings = null!;
    private IdrakChatModelSettingsService _port = null!;

    private string Tiny => Path.Combine(_root, "models", "tiny");

    private ChatLoadSettings Saved => ChatModelChoices.Of(_settings.Current, Tiny).Load;

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => (o.SearchIdrakCaches, o.DownloadCacheFolder) = (false, Path.Combine(_root, "downloads")));
        _services = services.BuildServiceProvider();
        await _services.InitializeMaswaddaStorageAsync();
        _settings = _services.GetRequiredService<ISettingsService>();
        MakeTiny();
        AppSettings settings = AppSettings.Default with { EnableAiFeatures = true, AiDevice = "cpu", IdrakModelsDirectory = Path.Combine(_root, "models") };
        await _settings.SaveAsync(ModelSlotBindings.With(settings, ModelSlotBindings.Chat, Tiny));
        _host = _services.GetRequiredService<IdrakModelHost>();
        _port = Assert.IsType<IdrakChatModelSettingsService>(_services.GetRequiredService<IChatModelSettingsPort>());
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    // ---------------------------------------------------------------- nothing chosen

    [Fact]
    public async Task NothingChosen_LoadsAndAsksAsBefore()
    {
        Assert.Null(_settings.Current.ChatModelChoices);
        using ModelLease<PretrainedModel> before = await _host.LeaseTextAsync(Tiny);
        using ModelLease<PretrainedModel> now = await _host.LeaseTextAsync(Tiny, chosen: ChatModelChoices.Of(_settings.Current, Tiny).Load);
        Assert.Same(before.Model, now.Model);
        Assert.Equal(string.Empty, Assert.Single(_host.CopiesOf(Tiny)).Variant);

        GenerationOptions chat = IdrakPadChatService.ReplyOptions(4096, 700), agent = IdrakPadAgentService.ReplyOptions(false, 4096), thinking = IdrakPadAgentService.ReplyOptions(true, 4096);
        Assert.Equal((0.35f, 25, 0.92f, 700, 4096, 4), (chat.Temperature, chat.TopK, chat.TopP, chat.NumPredict, chat.NumCtx, chat.RepeatStop));
        Assert.Equal((0f, 1, 1f), (agent.Temperature, agent.TopK, agent.RepeatPenalty));
        Assert.Equal((0.6f, 20, 0.95f, 1), (thinking.Temperature, thinking.TopK, thinking.TopP, thinking.Seed));
        Assert.All(new[] { chat, agent, thinking }, o => Assert.Same(o, IdrakChatModelSettingsService.With(o, new ChatAnswerSettings())));
    }

    [Fact]
    public void TheChosenNumbers_GoOverTheDefaults_AndTheRestStays()
    {
        GenerationOptions chat = IdrakPadChatService.ReplyOptions(4096, 700);
        GenerationOptions with = IdrakChatModelSettingsService.With(chat, new ChatAnswerSettings { Temperature = 0, Seed = 7, LongestAnswer = 90 });
        Assert.Equal(chat with { Temperature = 0, Seed = 7, NumPredict = 90 }, with);
        Assert.Equal(90, IdrakChatModelSettingsService.With(IdrakPadAgentService.ReplyOptions(false, 4096), new ChatAnswerSettings { LongestAnswer = 90 }).NumPredict);
        Assert.Equal((0f, 1), (_port.Defaults(true, false).Temperature, _port.Defaults(true, false).TopK));
        Assert.Equal((0.35f, null), (_port.Defaults(false, true).Temperature, _port.Defaults(false, true).LongestAnswer));
    }

    // ---------------------------------------------------------------- the choices

    [Fact]
    public async Task ChoicesBelongToAModel_AreKeptOnDisk_AndDefaultsLeaveNothing()
    {
        var own = new ChatModelSettings { Load = new("q4_k", 8192, "split"), Answers = new() { Temperature = 0.5f }, AgentAnswers = new() { Seed = 3 } };
        await _settings.SaveAsync(ChatModelChoices.With(_settings.Current, @"D:\models\One", own));
        await _settings.SaveAsync(ChatModelChoices.With(_settings.Current, @"D:\models\Two", new() { Load = new("q8_0") }));
        AppSettings read = await _settings.LoadAsync();

        Assert.Equal(own, ChatModelChoices.Of(read, @"d:\models\one\"));
        Assert.Equal("q8_0", ChatModelChoices.Of(read, @"D:\models\Two").Load.Weights);
        Assert.True(ChatModelChoices.Of(read, @"D:\models\Three").IsDefault);
        Assert.True(ChatModelChoices.Of(read, null).IsDefault);
        Assert.True(ChatModelChoices.Of(read with { ChatModelChoices = "{ broken" }, @"D:\models\One").IsDefault);
        read = ChatModelChoices.With(ChatModelChoices.With(read, @"D:\models\One", new()), @"D:\models\Two", new());
        Assert.Null(read.ChatModelChoices);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("0,7", true)]
    [InlineData("٠٫٧", true)]
    [InlineData("", true)]
    [InlineData("-1", false)]
    [InlineData("NaN", false)]
    [InlineData("hot", false)]
    public void ATemperature_IsReadOrRefusedWithWords(string text, bool isRight)
    {
        Assert.Equal(isRight, ChatNumbers.Temperature(text, out float? value, out string? error));
        Assert.Equal(isRight, error is null);
        Assert.Equal(text switch { "0" => 0f, "0,7" or "٠٫٧" => 0.7f, _ => null }, value);
    }

    [Fact]
    public void TheOtherNumbers_HaveTheirLimits()
    {
        Assert.False(ChatNumbers.TopP("0", out _, out _));
        Assert.False(ChatNumbers.TopP("1.1", out _, out _));
        Assert.True(ChatNumbers.TopP("1", out _, out _));
        Assert.False(ChatNumbers.TopK("2.5", out _, out _));
        Assert.True(ChatNumbers.TopK("0", out _, out _));
        Assert.False(ChatNumbers.LongestAnswer("0", out _, out _));
        Assert.False(ChatNumbers.RepeatPenalty("0", out _, out _));
        Assert.True(ChatNumbers.Seed("-4", out int? seed, out _));
        Assert.Equal(-4, seed);
        Assert.False(ChatNumbers.Context("9000", 8192, out _, out string? error));
        Assert.Contains("8192", error, StringComparison.Ordinal);
        Assert.False(ChatNumbers.Context("511", 8192, out _, out _));
        Assert.True(ChatNumbers.Context("٤٠٩٦", 8192, out int? context, out _));
        Assert.Equal(4096, context);
    }

    // ---------------------------------------------------------------- the fit

    [Fact]
    public async Task EveryFormatOfIdrak_IsListed_LargestFirst_WithIdraksSizes()
    {
        ChatModelFit fit = (await _port.ReadAsync(Chat, null, null)).Value!;

        Assert.Equal([null, .. WeightMixes.Ladder.Reverse().Select(t => t.Name)], fit.Formats.Select(f => f.Weights));
        Assert.StartsWith("As stored (", fit.Formats[0].Name, StringComparison.Ordinal);
        long[] sizes = [.. fit.Formats.Where(f => f.Bytes > 0).Select(f => f.Bytes)];
        Assert.Equal(sizes.OrderDescending(), sizes);
        Assert.All(fit.Formats.Where(f => f.Weights is not null && f.Bytes > 0), f => Assert.Equal(f.Bytes >= fit.Formats[0].Bytes, f.GainsNothing));
        Assert.All(fit.Formats, f => Assert.False(string.IsNullOrWhiteSpace(f.Detail)));
        Assert.Equal(["q3_k", "q2_k"], fit.Formats.Where(f => f.IsMixed).Select(f => f.Weights));
        Assert.Equal((Tiny, 2048, 2048, false, false), (fit.ModelPath, fit.DefaultContext, fit.MostContext, fit.CanSaveCopy, fit.IsGpu));
        Assert.Empty(fit.Loaded);

        using ITensorStore stored = PretrainedModel.FormatOf(Tiny, IdrakFamilies.Text).Open(PretrainedModel.FormatOf(Tiny, IdrakFamilies.Text).Prepare(Tiny));
        WeightPlacementRequest idrak = AutoWeights.PlacementRequest(
            IdrakLoadPlanner.SpecOf(Tiny)!, 2048, Device.Cpu, null, WeightPlacements.DefaultDeviceLayers, AutoWeights.DefaultHeadroom, stored, WeightMixes.Ladder.Single(t => t.Name == "q8_0"));
        Assert.Equal(idrak.FixedBytes + (idrak.Layers * idrak.LayerBytes), fit.Formats.Single(f => f.Weights == "q8_0").Bytes);
    }

    [Fact]
    public async Task AModelThatIsGone_OrNotChosen_IsSaid()
    {
        Assert.False((await _port.ReadAsync(new(Path.Combine(_root, "gone"), false), null, null)).IsSuccess);
        await _settings.SaveAsync(_settings.Current with { IdrakModelsDirectory = Path.Combine(_root, "none"), AiSlotModels = null });
        _services.GetRequiredService<IdrakModelLocator>().Invalidate();
        AiResult<ChatModelFit> none = await _port.ReadAsync(Chat, null, null);
        Assert.False(none.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(none.Message));
    }

    // ---------------------------------------------------------------- using a format

    [Fact]
    public async Task Use_LoadsInTheFormat_SavesIt_AndTheNextReadShowsIt()
    {
        AiResult<string> used = await _port.UseAsync(Chat, Tiny, new("q8_0", 1024));

        Assert.True(used.IsSuccess, used.Message);
        Assert.Equal(new ChatLoadSettings("q8_0", 1024), Saved);
        using (ModelLease<PretrainedModel> lease = await _host.LeaseTextAsync(Tiny, chosen: Saved))
        {
            Assert.Contains(lease.Model.Network.Parameters().Concat(lease.Model.Network.Buffers()), t => t.Type.Name == "q8_0");
        }

        ChatModelFit fit = (await _port.ReadAsync(Chat, 1024, null)).Value!;
        Assert.Equal("q8_0", Assert.Single(fit.Formats, f => f.IsLoaded).Weights);
        Assert.Single(fit.Loaded);

        Assert.True((await _port.UseAsync(Chat, Tiny, new())).IsSuccess);
        Assert.Null(_settings.Current.ChatModelChoices);
        Assert.Equal(string.Empty, Assert.Single(_host.CopiesOf(Tiny)).Variant); // the copy in the other format is gone
    }

    [Fact]
    public async Task AFormatThatCannotLoad_KeepsTheWorkingChoice_AndSaysWhy()
    {
        Assert.True((await _port.UseAsync(Chat, Tiny, new("q8_0"))).IsSuccess);

        AiResult<string> failed = await _port.UseAsync(Chat, Tiny, new("no_such_format"));

        Assert.False(failed.IsSuccess);
        Assert.Contains("no_such_format", failed.Message, StringComparison.Ordinal);
        Assert.Equal("q8_0", Saved.Weights);
        using ModelLease<PretrainedModel> works = await _host.LeaseTextAsync(Tiny, chosen: Saved);
    }

    [Fact]
    public async Task ACancelledUse_KeepsTheChoice_AndLeavesNoModelBehind()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        try
        {
            Assert.False((await _port.UseAsync(Chat, Tiny, new("q8_0"), ct: stop.Token)).IsSuccess);
        }
        catch (OperationCanceledException)
        {
            // the same for the panel
        }

        Assert.True(Saved.IsDefault);
        Assert.True(SpinWait.SpinUntil(() => _host.CopiesOf(Tiny).Count == 0, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task WhileItAnswers_UseIsRefused_AndAnotherFeatureSharesTheCopy()
    {
        var chosen = new ChatLoadSettings("q8_0");
        using (ModelLease<PretrainedModel> chat = await _host.LeaseTextAsync(Tiny, chosen: chosen))
        {
            Assert.Contains("answering now", (await _port.UseAsync(Chat, Tiny, new())).Message, StringComparison.Ordinal);
            using ModelLease<PretrainedModel> feature = await _host.LeaseTextAsync(Tiny);
            Assert.Same(chat.Model, feature.Model);
        }

        using ModelLease<PretrainedModel> alone = await _host.LeaseTextAsync(Tiny); // nobody chats: Idrak's own way
        Assert.Equal(string.Empty, Assert.Single(_host.CopiesOf(Tiny)).Variant);
    }

    [Theory]
    [InlineData("card")]
    [InlineData("pad")]
    [InlineData("agent")]
    public async Task EveryChat_LoadsTheChosenFormat_AndNoSecondCopy(string place)
    {
        var chosen = new ChatLoadSettings("q8_0", 1024);
        await _settings.SaveAsync(ChatModelChoices.With(_settings.Current, Tiny, new() { Load = chosen }));

        // The words of a model that was never trained do not count here, only what was loaded for them.
        _ = place switch
        {
            "card" => (await _services.GetRequiredService<IChatCardPort>().ReplyAsync(new(Guid.NewGuid(), [], [], null, [], "Hi", false))).IsSuccess,
            "pad" => (await _services.GetRequiredService<IPadChatPort>().ReplyAsync(new([], [], "Hi", false))).IsSuccess,
            _ => (await _services.GetRequiredService<IPadAgentPort>().RunAsync(new(Guid.NewGuid(), [], [], [], "Hi", false), new PadAgent.MadeDesk(PadAgent.MadePad.Of(PadAgent.MadePad.Card("c1", "text", "Note", "Hello")), false))).IsSuccess
        };

        Assert.Equal(IdrakModelHost.Variant(chosen).ToUpperInvariant(), Assert.Single(_host.CopiesOf(Tiny)).Variant);
    }

    // ---------------------------------------------------------------- a copy

    [Fact]
    public async Task ACopy_IsWrittenUnderItsName_AndIsInTheListOfModels()
    {
        string source = Gguf();
        string? written = null;
        _port.Convert = (from, to, weights) =>
        {
            Assert.Equal((source, "q4_k"), (from, weights.Name));
            written = to;
            File.WriteAllText(to, "copy");
            return "done";
        };

        AiResult<string> saved = await _port.SaveCopyAsync(new(source, "q4_k", "نسخة small", null, 10));

        string file = Path.Combine(_root, "downloads", "copies", "نسخة small.gguf");
        Assert.Equal(file, saved.Value);
        Assert.Equal("copy", File.ReadAllText(file));
        Assert.NotEqual(file, written);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
        Assert.Contains(_services.GetRequiredService<IdrakModelLocator>().DiscoverInstalledModels(), m => ModelSlotBindings.SamePath(m.Path, file));

        AiResult<string> again = await _port.SaveCopyAsync(new(source, "q4_k", "نسخة small.gguf", null, 10));
        Assert.Contains("there already", again.Message, StringComparison.Ordinal);
        Assert.Equal("copy", File.ReadAllText(file));
    }

    [Fact]
    public async Task ACopy_ThatFails_LeavesNothing_AndOthersFilesStay()
    {
        string source = Gguf(), folder = Path.Combine(_root, "own");
        Directory.CreateDirectory(folder);
        string other = Path.Combine(folder, "small.gguf.part-1");
        File.WriteAllText(other, "not ours");
        _port.Convert = (_, to, _) =>
        {
            File.WriteAllText(to, "half");
            throw new InvalidOperationException("no tensor could be written");
        };

        AiResult<string> failed = await _port.SaveCopyAsync(new(source, "q4_k", "small", folder, 10));

        Assert.Contains("no tensor could be written", failed.Message, StringComparison.Ordinal);
        Assert.Equal([other], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task CancelLeavesAtOnce_TheFileGoesWhenIdrakIsDone_AndNoSecondCopyStartsMeanwhile()
    {
        string source = Gguf(), folder = Path.Combine(_root, "own");
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        _port.Convert = (_, to, _) =>
        {
            File.WriteAllText(to, "whole");
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return "done";
        };
        Task<AiResult<string>> saving = _port.SaveCopyAsync(new(source, "q4_k", "small", folder, 10), stop.Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30)));
        await stop.CancelAsync();

        Assert.Contains("cannot stop", (await saving).Message, StringComparison.Ordinal);
        Assert.Contains("still being written", (await _port.SaveCopyAsync(new(source, "q4_k", "second", folder, 10))).Message, StringComparison.Ordinal);
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(folder).Length == 0, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task ACopy_IsRefused_WithoutRoom_WithoutAName_AndForOtherModels()
    {
        string source = Gguf();
        _port.Convert = (_, _, _) => throw new InvalidOperationException("must not start");
        Assert.Contains("GGUF", (await _port.SaveCopyAsync(new(Tiny, "q4_k", "small", null, 10))).Message, StringComparison.Ordinal);
        Assert.Contains("name", (await _port.SaveCopyAsync(new(source, "q4_k", @"..\small", null, 10))).Message, StringComparison.Ordinal);
        Assert.Contains("name", (await _port.SaveCopyAsync(new(source, "q4_k", " ", null, 10))).Message, StringComparison.Ordinal);
        _port.FreeDisk = _ => 5L << 30;
        string? full = (await _port.SaveCopyAsync(new(source, "q4_k", "small", null, 6L << 30))).Message;
        Assert.Contains("6 GB", full, StringComparison.Ordinal);
        Assert.Contains("5 GB free", full, StringComparison.Ordinal);
    }

    private string Gguf()
    {
        string file = Path.Combine(_root, "source.gguf");
        File.WriteAllText(file, "GGUF");
        return file;
    }

    private void MakeTiny()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Tiny)!);
        string text = Path.Combine(_root, "text.txt");
        File.WriteAllText(text, "a tiny text to train a tiny tokenizer");
        IPretrainedTokenizer tokenizer = TokenizerTrainers.Of(TokenizerTrainers.Bpe).Train(
            [text], new TokenizerTrainingOptions { VocabularySize = 300, MinFrequency = 1, SpecialTokens = ["<|im_start|>", "<|im_end|>"], Workers = 1 });
        var spec = new DecoderSpec
        {
            Vocabulary = 300, Dim = 256, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 64, FfDim = 512, MaxPositions = 2048,
            Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true
        };
        PretrainedModel.Create(Tiny, spec, "Qwen3ForCausalLM", new ModelFiles { Tokenizer = tokenizer }, new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = Idrak.Text.JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 1 }).Dispose();
    }
}
