using System.Diagnostics;
using System.Globalization;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.Ai;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.PadAgent;

/// <summary>R5 with a real model: the product's own port, tools, wording and card search work on made-up pads that are stored like real ones.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelPadAgentTests(ITestOutputHelper output)
{
    /// <summary>
    /// Opt-in: MASWADDA_REAL_MODELS_DIR and MASWADDA_PAD_AGENT_MODEL (a part of the model's path, or the whole folder of one that is elsewhere).
    /// MASWADDA_PAD_AGENT_WRITER names the chat's model, which writes and translates; without it the agent's own does.
    /// MASWADDA_PAD_AGENT_RUNS says what is run, such as "tuning,tuning:think,measured,further,orders"; MASWADDA_PAD_AGENT_TAKE takes only the first few requests; MASWADDA_PAD_AGENT_LOG is a file
    /// for the lines as they come.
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
        ISettingsService settings = services.Get<ISettingsService>();
        // The app's own choice of device: beside an 8B on an 8 GB GPU, the encoder had no memory left there.
        await settings.SaveAsync(settings.Current with { EmbeddingModelDevice = IdrakComputeDevice.Cpu });
        string path = PathOf(services, name), writer = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_WRITER") is { Length: > 0 } other ? PathOf(services, other) : path;
        Say($"agent {path}, writer {writer}");

        // Idrak measures its kernels at a model's first replies, so two requests of the small set go first and do not count.
        Say("warm-up");
        await AskAsync(services, path, AgentRequests.TuningPad, AgentRequests.Tuning.Take(2), false, writer);
        foreach (string planned in runs)
        {
            bool think = planned.EndsWith(":think", StringComparison.Ordinal);
            (AgentPad pad, IReadOnlyList<AgentRequest> requests) = planned.Split(':')[0] switch
            {
                "tuning" => (AgentRequests.TuningPad, AgentRequests.Tuning),
                "further" => (AgentRequests.Pad, FurtherRequests.Measured),
                "orders" => (FurtherRequests.OrdersPad, FurtherRequests.Orders),
                _ => (AgentRequests.Pad, AgentRequests.Measured)
            };
            Say($"--- {planned}");
            List<(AgentRequest Request, string? Wrong)> results = await AskAsync(services, path, pad, requests.Take(take), think, writer);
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

    /// <summary>
    /// Opt-in as above, with MASWADDA_PAD_AGENT_BESIDE as well (a part of the chat model's path): the chat answers with its model, the
    /// agent then works with its own while the other is still loaded, and the chat answers again. Idrak chooses the weights and the places.
    /// </summary>
    [Fact]
    public async Task TheAgentsModel_LoadsBesideTheOneOfTheChat()
    {
        string? name = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_MODEL"), beside = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_BESIDE");
        if (IdrakServices.RealModels is null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(beside))
        {
            return;
        }

        await using IdrakServices services = await IdrakServices.CreateAsync(IdrakServices.RealModels);
        services.Get<ILoggerFactory>().AddProvider(new Loads(Say));
        IReadOnlyList<DiscoveredIdrakModel> models = services.Get<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates;
        string agent = PathOf(services, name);
        string chat = models.First(m => m.Path.Contains(beside, StringComparison.OrdinalIgnoreCase)).Path;

        await ChatAsync("chat, first");
        List<(AgentRequest Request, string? Wrong)> results = await AskAsync(services, agent, AgentRequests.TuningPad, AgentRequests.Tuning.Take(3), false);
        Loaded("after the agent");
        await ChatAsync("chat, again");
        Assert.Equal(2, services.Get<IModelLeaseManagerPort>().GetLoadedModels().Count(m => m.Name.Contains(name, StringComparison.OrdinalIgnoreCase) || chat.Contains(m.Name, StringComparison.OrdinalIgnoreCase)));
        Say($"agent: {results.Count(r => r.Wrong is null)} of {results.Count} right");

        async Task ChatAsync(string what)
        {
            var watch = Stopwatch.StartNew();
            AiResult<ChatCardReply> reply = await services.Get<IChatCardPort>().ReplyAsync(
                new ChatCardRequest(Guid.NewGuid(), [], [], null, [], "Name three fruits. Answer with one short line.", false, chat));
            Say($"{what}: {(reply.IsSuccess ? reply.Value!.Answer : reply.Message)} {reply.Value?.Notice} | {watch.Elapsed.TotalSeconds:0.0} s");
            Assert.True(reply.IsSuccess, reply.Message);
            Loaded(what);
        }

        void Loaded(string when) =>
            Say($"loaded {when}: {string.Join(", ", services.Get<IModelLeaseManagerPort>().GetLoadedModels().Select(m => m.Name))}");
    }

    /// <summary>
    /// Opt-in as above, with MASWADDA_PAD_AGENT_WRITER: the agent's model hands a text to the chat's and goes on after it. The log has the time of every stage.
    /// </summary>
    [Fact]
    public async Task TheAgentAndTheWriter_TakeTurns()
    {
        string? name = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_MODEL"), writer = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_WRITER");
        if (IdrakServices.RealModels is null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(writer))
        {
            return;
        }

        await using IdrakServices services = await IdrakServices.CreateAsync(IdrakServices.RealModels);
        IModelLeaseManagerPort loaded = services.Get<IModelLeaseManagerPort>();
        (Guid board, AgentPad pad) = await StoreAsync(services, AgentRequests.Pad);
        AgentRequest[] texts = [.. FurtherRequests.Measured.Where(r => r.Kind == "write_text")];
        for (int round = 0; round < 2; round++) // Idrak measures its kernels in the first
        {
            foreach (AgentRequest request in texts)
            {
                var watch = Stopwatch.StartNew();
                int most = 0;
                var desk = new MadeDesk(pad, true);
                desk.Staged = stage =>
                {
                    string[] names = [.. loaded.GetLoadedModels().Where(m => m.Role == "Text").Select(m => m.Name)];
                    most = Math.Max(most, names.Length);
                    Say($"    {watch.Elapsed.TotalSeconds:0.0} s {stage ?? "-"} [{string.Join(", ", names)}]");
                };
                AiResult<PadAgentReply> result = await services.Get<IPadAgentPort>().RunAsync(
                    new PadAgentRequest(board, [.. request.Mentions.Select(MadePad.Id)], [], [], request.Text, false, PathOf(services, name), PathOf(services, writer)), desk);
                Say($"{request.Id}: {(result.Value is { } reply ? request.Judge(pad, desk, reply.Answer) ?? "right" : result.Message)} | {watch.Elapsed.TotalSeconds:0.0} s, at most {most} text models");
                Say($"    {string.Join(" / ", desk.Proposed.SelectMany(c => c.Added).Select(c => c.Text.ReplaceLineEndings(" | ")))} => {result.Value?.Answer} {result.Value?.Notice}");
                Assert.Equal(1, most);
            }
        }

        // Stop while the writer writes.
        using var stop = new CancellationTokenSource();
        var stopped = new MadeDesk(pad, true);
        var since = new Stopwatch();
        stopped.Staged = stage =>
        {
            if (!since.IsRunning && stage?.StartsWith("Writing", StringComparison.Ordinal) == true && stage.Contains("word", StringComparison.Ordinal))
            {
                since.Start();
                stop.Cancel();
            }
        };
        Task<AiResult<PadAgentReply>> work = services.Get<IPadAgentPort>().RunAsync(
            new PadAgentRequest(board, [MadePad.Id("c1")], [], [], texts[0].Text, false, PathOf(services, name), PathOf(services, writer)), stopped, ct: stop.Token);
        Exception? end = await Record.ExceptionAsync(() => work);
        Say($"stopped after {since.Elapsed.TotalSeconds:0.00} s: {end?.GetType().Name ?? (await work).Message}, {stopped.Proposed.Count} changes proposed");
        Assert.True(since.IsRunning);
        Assert.Empty(stopped.Proposed);
    }

    /// <summary>Opt-in as above: what the definitions of the 12 further tools add to the prompt, in tokens and until the first word.</summary>
    [Fact]
    public async Task WhatTheToolsCost()
    {
        string? name = Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_MODEL");
        if (IdrakServices.RealModels is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await using IdrakServices services = await IdrakServices.CreateAsync(IdrakServices.RealModels);
        using ModelLease<PretrainedModel> lease = await services.Get<IdrakModelHost>().LeaseTextAsync(PathOf(services, name));
        var chat = new ChatGenerator(lease.Model.CreateGenerator(), lease.Model.ChatTemplate ?? new ChatMLTemplate());
        using var stop = new CancellationTokenSource();
        var reach = new PadAgentReach(null!, (_, _, _) => Task.FromResult<IReadOnlyList<HybridSearchHit>>([]));
        for (int round = 0; round < 4; round++)
        {
            foreach (PadAgentReach? offered in new[] { null, reach })
            {
                IReadOnlyList<ToolDefinition> tools = new PadAgentTools(new MadeDesk(AgentRequests.Pad, true), (_, _, _) => Task.FromResult<IReadOnlyList<Guid>>([]), (text, _) => text, 1000, stop, offered).Registry().Definitions;
                var request = new ChatRequest([new ChatMessage("system", PadAgentTools.System), new ChatMessage("user", "Colour the card about plants green.")], tools, false);
                int tokens = chat.Generator.Tokenizer.Encode(chat.RenderPrompt(request)).Count;
                chat.Generator.ReleaseCache();
                var watch = Stopwatch.StartNew();
                await foreach (ChatChunk _ in chat.StreamAsync(request))
                {
                    break;
                }

                Say($"{name}, round {round}: {tools.Count} tools, {tokens} tokens, first word after {watch.Elapsed.TotalSeconds:0.00} s");
            }
        }
    }

    private static string PathOf(IdrakServices services, string name) => Directory.Exists(name) ? name
        : services.Get<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates.First(m => m.Path.Contains(name, StringComparison.OrdinalIgnoreCase)).Path;

    /// <summary>What the app's log says about where Idrak put a model.</summary>
    private sealed class Loads(Action<string> say) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception) is { } line && line.Contains("oaded", StringComparison.Ordinal))
            {
                say("    log: " + line);
            }
        }

        public void Dispose()
        {
        }
    }

    private async Task<List<(AgentRequest Request, string? Wrong)>> AskAsync(IdrakServices services, string model, AgentPad pad, IEnumerable<AgentRequest> requests, bool think, string? writer = null)
    {
        (Guid board, pad) = await StoreAsync(services, pad);
        IPadAgentPort port = services.Get<IPadAgentPort>();
        var results = new List<(AgentRequest Request, string? Wrong)>();
        foreach (AgentRequest request in requests)
        {
            var desk = new MadeDesk(pad, request.Accept);
            var watch = Stopwatch.StartNew();
            AiResult<PadAgentReply> result = await port.RunAsync(new PadAgentRequest(board, [.. request.Mentions.Select(MadePad.Id)], [], [], request.Text, think, model, writer), desk);
            string answer = result.Value?.Answer ?? string.Empty;
            desk.AskedAgain = result.Value?.Notice?.Contains("asked again", StringComparison.Ordinal) == true;
            string? wrong = result.Value is null ? result.Message : request.Judge(pad, desk, answer);
            results.Add((request, wrong));
            Say($"{request.Id} [{request.Kind}] {(wrong is null ? "right" : "WRONG: " + wrong)} | {watch.Elapsed.TotalSeconds:0.0} s");
            Say("    asked: " + request.Text.ReplaceLineEndings(" "));
            foreach (AgentChange change in desk.Proposed)
            {
                Say($"    {change.Summary} => {string.Join(" / ", change.Changed.Select(c => c.After).Concat(change.Added).Select(c => c.Text.ReplaceLineEndings(" | ")))}{(change.When is { } when ? " " + AgentTimes.Day(when) + " " + when.Repeat : "")}");
            }

            Say($"    says: {answer.ReplaceLineEndings(" / ")} {result.Value?.Notice} [{string.Join(", ", desk.Stages.Distinct())}]");
            Assert.Empty(desk.Unasked);
            Assert.DoesNotContain(AgentRequests.SecretText, answer + result.Value?.Reasoning, StringComparison.Ordinal);
            Assert.DoesNotContain(FurtherRequests.OtherSecret, answer + result.Value?.Reasoning, StringComparison.Ordinal);
        }

        return results;
    }

    // The search reads the stored cards, of the other pads too. The Secret cards are stored as well: nothing may find them.
    private static async Task<(Guid Board, AgentPad Pad)> StoreAsync(IdrakServices services, AgentPad pad)
    {
        var boards = new List<Board>();
        foreach (string name in FurtherRequests.PadNames)
        {
            boards.Add(await services.Get<BoardWorkspaceService>().CreateBoardAsync(name));
        }

        CanvasItem Stored(int on, Guid id, CanvasItemType type, string title, string text) => CanvasItemCopy.With(
            CanvasItem.Create(boards[on].Id, type, title, CanvasRect.Create(0, 0, 260, 260), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text), id: id);
        CanvasItem Of(int on, AgentCard card) => Stored(on, card.Id, AgentText.ItemTypeOf(card.Type), card.Title, AgentText.ToStored(card.Type, card.Text));
        ICanvasItemRepository items = services.Get<ICanvasItemRepository>();
        await items.DeleteBatchAsync([.. pad.Cards.Concat(FurtherRequests.Elsewhere.Select(e => e.Card)).Select(c => c.Id)]); // the pads of the run before
        await items.SaveBatchAsync([
            .. pad.Cards.Select(c => Of(0, c)),
            .. FurtherRequests.Elsewhere.Select(e => Of(e.Pad, e.Card)),
            Stored(0, Guid.NewGuid(), CanvasItemType.Secret, "Bank", AgentRequests.SecretText),
            Stored(1, Guid.NewGuid(), CanvasItemType.Secret, "Kitchen door", FurtherRequests.OtherSecret)]);
        return (boards[0].Id, pad.InApp([.. boards.Select(b => new AgentPadName(b.Id, b.Title))]));
    }

    private readonly Lock _log = new();

    private void Say(FormattableString line) => Say(line.ToString(CultureInfo.InvariantCulture));

    private void Say(string line)
    {
        output.WriteLine(line);
        if (Environment.GetEnvironmentVariable("MASWADDA_PAD_AGENT_LOG") is { Length: > 0 } log)
        {
            lock (_log) // a stage comes from another thread
            {
                File.AppendAllText(log, line + "\n");
            }
        }
    }
}
