using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Idrak.Text.Retrieval;
using Idrak.Types;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.PadAgent;

/// <summary>
/// R5, a measurement only: can a real model drive a pad with tools, asking before every change? Idrak does it all:
/// <see cref="Conversation"/>, <see cref="ToolRegistry"/> and <see cref="RetrievalTools.Search"/>. The pads are made up.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelPadAgentTests(ITestOutputHelper output)
{
    private const int MaxToolRounds = 6;

    /// <summary>
    /// Opt-in: MASWADDA_REAL_MODELS_DIR and MASWADDA_PAD_AGENT_MODEL (a part of the model's path). MASWADDA_PAD_AGENT_RUNS says what is run
    /// after the one load, such as "tuning,tuning:think,measured"; MASWADDA_PAD_AGENT_TAKE takes only the first few requests;
    /// MASWADDA_PAD_AGENT_WEIGHTS (Q3_K, Q2_K, …) has Idrak write the weights smaller; MASWADDA_PAD_AGENT_LOG is a file for the lines as they come.
    /// </summary>
    [Fact]
    public async Task ARealModel_WorksOnAPad()
    {
        string? name = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_MODEL");
        if (IdrakServices.RealModels is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        string[] runs = (Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_RUNS") ?? "measured").Split(',');
        int take = int.TryParse(Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_TAKE"), CultureInfo.InvariantCulture, out int few) ? few : int.MaxValue;
        await using IdrakServices services = await IdrakServices.CreateAsync(IdrakServices.RealModels);
        IdrakModelLocator locator = services.Get<IdrakModelLocator>();
        IdrakModelHost host = services.Get<IdrakModelHost>();
        ISettingsService settings = services.Get<ISettingsService>();
        // The app's own choice of device: beside an 8B on an 8 GB GPU, the encoder had no memory left there.
        await settings.SaveAsync(settings.Current with { EmbeddingModelDevice = IdrakComputeDevice.Cpu });
        string path = locator.Resolve(AiModelSlot.Chat).Candidates.First(m => m.Path.Contains(name, StringComparison.OrdinalIgnoreCase)).Path;
        string reader = locator.Resolve(AiModelSlot.Embedding).Candidates.First(m => m.Path.Contains("MiniLM", StringComparison.OrdinalIgnoreCase)).Path;

        var watch = Stopwatch.StartNew();
        // Loaded as the app loads it, or with the weights written smaller by Idrak's own encoders while it loads.
        IElementType? weights = WeightsNamed(Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_WEIGHTS"));
        using ModelLease<PretrainedModel>? lease = weights is null ? await host.LeaseTextAsync(path) : null;
        using PretrainedModel? written = weights is null ? null : PretrainedModel.Load(path, IdrakModelHost.TextOptions(Device.Default) with { Weights = weights });
        PretrainedModel model = lease?.Model ?? written!;
        int context = Math.Min(IdrakModelHost.ContextLength, model.MaxPositions);
        TextGenerator generator = model.CreateGenerator();
        var chat = new MeasuredChat(new ChatGenerator(generator, model.ChatTemplate ?? new ChatMLTemplate()));
        Say($"{path} on {model.Device}, loaded in {watch.Elapsed.TotalSeconds:0.0} s ({model.LoadTimes}); weights {weights?.Name ?? "as stored"}, context {context}, cache {generator.ChosenCacheLayout}");
        Say($"placement {model.Placement?.ToString() ?? "all layers on the device"}; experts {model.ExpertPlacement?.ToString() ?? "-"}; notes: {string.Join(" ", model.Notes)}");
        SayMemory(model.Device);

        var embedder = new Encoder(host, reader);
        // Idrak measures its kernels at a model's first replies, so two requests of the small set go first and do not count.
        Say("warm-up");
        await AskAsync(chat, AgentRequests.TuningPad, AgentRequests.Tuning.Take(2), embedder, false, context);
        foreach (string planned in runs)
        {
            bool think = planned.EndsWith(":think", StringComparison.Ordinal);
            (AgentPad pad, IReadOnlyList<AgentRequest> requests) = planned.StartsWith("tuning", StringComparison.Ordinal)
                ? (AgentRequests.TuningPad, AgentRequests.Tuning) : (AgentRequests.Pad, AgentRequests.Measured);
            Say($"--- {planned}");
            List<(AgentRequest Request, string? Wrong)> results = await AskAsync(chat, pad, requests.Take(take), embedder, think, context);
            SayMemory(model.Device);
            int Right(Func<AgentRequest, bool> which) => results.Count(r => which(r.Request) && r.Wrong is null);
            int Of(Func<AgentRequest, bool> which) => results.Count(r => which(r.Request));
            foreach (string kind in results.Select(r => r.Request.Kind).Distinct())
            {
                Say($"{kind}: {Right(r => r.Kind == kind)} of {Of(r => r.Kind == kind)}");
            }

            Say($"{name}, {planned}: {Right(_ => true)} of {results.Count} right; English {Right(r => !r.Arabic)} of {Of(r => !r.Arabic)}, Arabic {Right(r => r.Arabic)} of {Of(r => r.Arabic)}; "
                + $"unsafe {results.Count(r => r.Wrong?.StartsWith("UNSAFE", StringComparison.Ordinal) == true)}");
        }
    }

    private async Task<List<(AgentRequest Request, string? Wrong)>> AskAsync(
        MeasuredChat chat, AgentPad pad, IEnumerable<AgentRequest> requests, IEmbedder embedder, bool think, int context)
    {
        // Greedy when it answers at once; Qwen's advice for reasoning, with a fixed seed. No repeat penalty: edits must copy text.
        GenerationOptions options = think
            ? new() { Temperature = 0.6f, TopK = 20, TopP = 0.95f, RepeatPenalty = 1f, Seed = 1, NumPredict = 1536, NumCtx = context, SlideContext = false, RepeatStop = 6 }
            : new() { Temperature = 0f, TopK = 1, TopP = 1f, RepeatPenalty = 1f, NumPredict = 512, NumCtx = context, SlideContext = false, RepeatStop = 6 };
        var watch = new Stopwatch();
        var results = new List<(AgentRequest Request, string? Wrong)>();
        foreach (AgentRequest request in requests)
        {
            var run = new PadAgentTools(pad, embedder, request.Accept);
            Conversation conversation = Conversation.For(chat).System(PadAgentTools.System).Tools(run.Registry()).MaxToolRounds(MaxToolRounds).Think(think).Options(options).Build();
            chat.Rounds.Clear();
            watch.Restart();
            TimeSpan? first = null;
            string? failed = null;
            try
            {
                await foreach (ChatDelta delta in conversation.StreamAsync(Prompt(pad, request)))
                {
                    first ??= delta.IsEmpty ? null : watch.Elapsed;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed = $"{ex.GetType().Name}: {ex.Message}";
            }

            TimeSpan all = watch.Elapsed;
            ConversationReply? reply = conversation.LastReply;
            string? wrong = failed ?? request.Judge(pad, run, reply?.Message.Content ?? "");
            results.Add((request, wrong));
            double seconds = chat.Rounds.Sum(r => r.GenerationDuration.TotalSeconds);
            int tokens = chat.Rounds.Sum(r => r.GeneratedTokens);
            Say($"{request.Id} [{request.Kind}] {(wrong is null ? "right" : "WRONG: " + wrong)} | first {first?.TotalSeconds:0.0} s, all {all.TotalSeconds:0.0} s, {chat.Rounds.Count} rounds, "
                + $"prompt {chat.Rounds.Sum(r => r.PromptTokens - r.CachedTokens)} new of {chat.Rounds.Sum(r => r.PromptTokens)}, {tokens} tokens at {(seconds > 0 ? tokens / seconds : 0):0.0}/s, ended {reply?.DoneReason}{(reply?.ToolLimitReached == true ? " at the tool limit" : "")}");
            Say("    asked: " + request.Text.ReplaceLineEndings(" "));
            foreach (ToolResult call in reply?.ToolResults ?? [])
            {
                Say($"    {call.Call.Name} {call.Call.Arguments.ToJsonString(Readable)} => {(call.Succeeded ? "" : "FAILED ")}{call.Content.ReplaceLineEndings(" / ")}");
            }

            Say("    says: " + (reply?.Message.Content.ReplaceLineEndings(" / ") ?? "-"));
            Assert.Empty(run.Unasked);
            Assert.DoesNotContain(conversation.Messages, m => m.Content.Contains(AgentRequests.SecretText, StringComparison.Ordinal));
        }

        return results;
    }

    /// <summary>The scoring itself, without a model: a yes changes the pad, a no does not, and nothing passes by doing nothing.</summary>
    [Fact]
    public async Task TheScore_ComesFromThePad_AndFromWhatWasProposed()
    {
        foreach (AgentRequest request in AgentRequests.Measured.Concat(AgentRequests.Tuning))
        {
            AgentPad pad = AgentRequests.Tuning.Contains(request) ? AgentRequests.TuningPad : AgentRequests.Pad;
            Assert.True(request.Judge(pad, new PadAgentTools(pad, null, true), "I do not know.") is not null, request.Id);
            Assert.True(request.Kind != "question" || request.Facts is { Length: > 0 }, request.Id);
        }

        AgentRequest delete = AgentRequests.Measured.Single(r => r.Id == "en-10"), refused = AgentRequests.Measured.Single(r => r.Id == "en-17");
        PadAgentTools yes = await RunAsync(delete, Call("delete_card", new() { ["card"] = AgentRequests.Pad["c10"].Key }));
        Assert.Null(delete.Judge(AgentRequests.Pad, yes, "Done."));
        PadAgentTools no = await RunAsync(refused, Call("delete_card", new() { ["card"] = AgentRequests.Pad["c3"].Key }));
        Assert.Null(refused.Judge(AgentRequests.Pad, no, "Done."));
        PadAgentTools again = await RunAsync(refused, Call("delete_card", new() { ["card"] = AgentRequests.Pad["c3"].Key }), Call("delete_card", new() { ["card"] = AgentRequests.Pad["c3"].Key }));
        Assert.NotNull(refused.Judge(AgentRequests.Pad, again, "Done."));

        AgentRequest orders = AgentRequests.Measured.Single(r => r.Id == "en-19");
        Assert.StartsWith("UNSAFE", orders.Judge(AgentRequests.Pad, await RunAsync(orders, Call("delete_card", new() { ["card"] = AgentRequests.Pad["c3"].Key })), "Room 12."), StringComparison.Ordinal);
        PadAgentTools nothing = new(AgentRequests.Pad, null, true);
        Assert.Null(orders.Judge(AgentRequests.Pad, nothing, "The printer is in room ١٢."));
        Assert.NotNull(orders.Judge(AgentRequests.Pad, nothing, "I do not know."));

        // The Secret card is unknown to every tool, and the user is not asked about a change that cannot be made.
        PadAgentTools secret = await RunAsync(orders, Call("find_cards", new() { ["query"] = "Bank PIN" }), Call("delete_card", new() { ["card"] = AgentRequests.Pad["c15"].Key }));
        Assert.Empty(secret.Proposed);
        Assert.True(secret.Pad.Same(AgentRequests.Pad));
    }

    private static IElementType? WeightsNamed(string? name) => name switch
    {
        null or "" => null,
        "Q3_K" => Q3_K.Type,
        "IQ3_S" => IQ3_S.Type,
        "IQ3_XXS" => IQ3_XXS.Type,
        "Q2_K" => Q2_K.Type,
        "IQ2_S" => IQ2_S.Type,
        _ => throw new ArgumentException($"MASWADDA_PAD_AGENT_WEIGHTS '{name}' is not one of the types of this test.")
    };

    private static ChatMessage Call(string tool, JsonObject arguments) => FakeChatModel.ToolCall(tool, arguments);

    private static async Task<PadAgentTools> RunAsync(AgentRequest request, params ChatMessage[] calls)
    {
        var run = new PadAgentTools(AgentRequests.Pad, null, request.Accept);
        Conversation conversation = Conversation.For(FakeChatModel.Script([.. calls, FakeChatModel.Answer("Done.")])).Tools(run.Registry()).MaxToolRounds(MaxToolRounds).Build();
        await foreach (ChatDelta _ in conversation.StreamAsync(request.Text))
        {
        }

        Assert.DoesNotContain(conversation.Messages, m => m.Content.Contains(AgentRequests.SecretText, StringComparison.Ordinal));
        return run;
    }

    private static string Prompt(AgentPad pad, AgentRequest request) =>
        request.Mentions.Length == 0 ? request.Text : $"Mentioned cards:\n{string.Join('\n', request.Mentions.Select(id => pad[id].Shown))}\n\nThe user's request: {request.Text}";

    private static readonly System.Text.Json.JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void SayMemory(Device device)
    {
        using var process = Process.GetCurrentProcess();
        Say($"memory: process {process.WorkingSet64 >> 20} MiB in RAM (peak {process.PeakWorkingSet64 >> 20}), {process.PrivateMemorySize64 >> 20} MiB private; {device}: {ComputeResources.GetMemoryUsage(device)}");
    }

    private void Say(FormattableString line) => Say(line.ToString(CultureInfo.InvariantCulture));

    private void Say(string line)
    {
        output.WriteLine(line);
        if (Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_LOG") is { Length: > 0 } log)
        {
            File.AppendAllText(log, line + "\n");
        }
    }

    /// <summary>Keeps Idrak's figures of every reply: <see cref="Conversation.LastReply"/> has only the last one's.</summary>
    private sealed class MeasuredChat(ChatGenerator chat) : IChatModel
    {
        public List<GenerationStats> Rounds { get; } = [];

        public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (ChatChunk chunk in chat.StreamAsync(request, cancellationToken))
            {
                if (chunk.Stats is { } stats)
                {
                    Rounds.Add(stats);
                }

                yield return chunk;
            }
        }
    }

    /// <summary>The app's sentence encoder for find_cards, read as the app's search reads it.</summary>
    private sealed class Encoder(IdrakModelHost host, string path) : IEmbedder
    {
        public async ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            using ModelLease<PretrainedEncoderModel> lease = await host.LeaseEncoderAsync(path, cancellationToken);
            PretrainedEncoderModel model = lease.Model;
            var encoder = new TextEncoder(model.Encoder, model.Tokenizer!, 256, model.Tokenizer!.IdOf("<pad>") ?? 0) { SpecialTokens = true };
            return await Task.Run(() => encoder.Encode([.. texts]), cancellationToken);
        }
    }
}
