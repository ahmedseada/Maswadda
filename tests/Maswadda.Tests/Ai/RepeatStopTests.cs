using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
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
/// Idrak's loop stop (<see cref="GenerationOptions.RepeatStop"/>) in the chat path. No download: Idrak makes tiny models
/// with drawn weights, which often write one phrase over and over.
/// </summary>
[Trait("Category", "Ai")]
public sealed class RepeatStopTests(ITestOutputHelper output) : IDisposable
{
    private const string System = "Be brief.";
    private const string User = "Hi";
    private const int MaxTokens = 400;
    private const int Context = 1024;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaLoop_{Guid.NewGuid():N}");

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
    public async Task ALoopingReply_IsStoppedByIdrak_BeforeItsTokenLimit()
    {
        using PretrainedModel model = await FindModelAsync(loops: true);

        (_, GenerationStats? stopped, string? reason) = await ChatAsync(model, repeatStop: 4);
        (_, GenerationStats? whole, string? without) = await ChatAsync(model, repeatStop: 0);

        Assert.Equal("repetition", reason);
        Assert.NotEqual("repetition", without);
        Assert.True(stopped!.GeneratedTokens < whole!.GeneratedTokens, $"{stopped.GeneratedTokens} of {whole.GeneratedTokens} tokens");
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task TheGuardedPath_GeneratesAgain_OnlyWhenIdrakReportsALoop(bool loops, int generations)
    {
        using PretrainedModel model = await FindModelAsync(loops);
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        int recorded = 0;
        sp.GetRequiredService<IHardwareTelemetryPort>().SnapshotChanged += _ => recorded++;

        await new GuardedChat(sp.GetRequiredService<IdrakAiContext>()).ReplyAsync(model);

        Assert.Equal(generations, recorded);
    }

    /// <summary>Opt-in with a real model (MASWADDA_LIVE_MODEL_DIR = a chat model's folder): the repeated line the prompt asks for is stopped.</summary>
    [Fact]
    [Trait("Category", "AiLive")]
    public async Task ARealModelInALoop_IsStopped_WhenConfigured()
    {
        string? folder = Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        IdrakPluginBootstrapper.EnsureRegistered();
        using PretrainedModel model = PretrainedModel.Load(Directory.EnumerateFiles(folder, "config.json", SearchOption.AllDirectories).Select(Path.GetDirectoryName).First()!,
            IdrakModelHost.TextOptions(Device.Cpu, Context));
        foreach (int repeatStop in new[] { 0, 4 })
        {
            (string text, GenerationStats? stats, string? reason) = await IdrakChat.GenerateAsync(
                model, "You copy lines.", "Write the line \"I will not talk in class again.\" 100 times, one per line.", MaxTokens, 0f, Context, default,
                repeatPenalty: 1f, repeatStop: repeatStop);
            output.WriteLine($"LOOP stop {repeatStop}: {reason}, {stats?.GeneratedTokens} tokens, {text.Split('\n').Length} lines");
            Assert.Equal(repeatStop != 0, reason == "repetition");
        }
    }

    private static Task<(string Text, GenerationStats? Stats, string? DoneReason)> ChatAsync(PretrainedModel model, int repeatStop) =>
        IdrakChat.GenerateAsync(model, System, User, MaxTokens, 0f, Context, default, repeatStop: repeatStop);

    // The first tiny model (by seed) whose greedy reply loops, or does not.
    private async Task<PretrainedModel> FindModelAsync(bool loops)
    {
        IdrakPluginBootstrapper.EnsureRegistered();
        var spec = new DecoderSpec
        {
            Vocabulary = 100, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = Context,
            Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true
        };
        var files = new ModelFiles { Tokenizer = WriteTokenizer() };
        for (int seed = 15; seed < 100; seed++)
        {
            PretrainedModel model = PretrainedModel.Create(Path.Combine(_root, $"m{seed}"), spec, "Qwen3ForCausalLM", files,
                new CreateOptions { Device = Device.Cpu, Seed = seed, InitStd = seed % 3 == 0 ? null : 0.3f });
            if (((await ChatAsync(model, repeatStop: 4)).DoneReason == "repetition") == loops)
            {
                return model;
            }

            model.Dispose();
        }

        throw new InvalidOperationException("No tiny model behaved as the test needs.");
    }

    // One token per printable ASCII character, a new line, and the two chat markers.
    private IPretrainedTokenizer WriteTokenizer()
    {
        var vocabulary = new JsonObject { ["Ġ"] = 0, ["Ċ"] = 95 };
        for (char c = '!'; c <= '~'; c++)
        {
            vocabulary[c.ToString()] = c - ' ';
        }

        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "tokenizer.json"), new JsonObject
        {
            ["added_tokens"] = new JsonArray(
                new JsonObject { ["id"] = 96, ["content"] = "<|im_start|>", ["special"] = true },
                new JsonObject { ["id"] = 97, ["content"] = "<|im_end|>", ["special"] = true }),
            ["model"] = new JsonObject { ["type"] = "BPE", ["vocab"] = vocabulary, ["merges"] = new JsonArray() },
            ["pre_tokenizer"] = new JsonObject { ["type"] = "ByteLevel", ["add_prefix_space"] = false, ["use_regex"] = true },
            ["decoder"] = new JsonObject { ["type"] = "ByteLevel" }
        }.ToJsonString());
        return PretrainedTokenizers.Load(_root);
    }

    private sealed class GuardedChat(IdrakAiContext ai) : IdrakAiServiceBase(ai)
    {
        public Task<string> ReplyAsync(PretrainedModel model) =>
            GenerateGuardedAsync(model, "tiny", System, User, null, null, MaxTokens, 0f, CancellationToken.None, personaKind: null);
    }
}
