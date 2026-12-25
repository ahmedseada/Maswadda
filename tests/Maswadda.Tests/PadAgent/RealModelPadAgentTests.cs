using System.Diagnostics;
using System.Globalization;
using Maswadda.Ai.Idrak;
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
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.PadAgent;

/// <summary>R5 with a real model: the product's own port, tools, wording and card search work on made-up pads that are stored like real ones.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelPadAgentTests(ITestOutputHelper output)
{
    /// <summary>
    /// Opt-in: MASWADDA_REAL_MODELS_DIR and MASWADDA_PAD_AGENT_MODEL (a part of the model's path). MASWADDA_PAD_AGENT_RUNS says what is run,
    /// such as "tuning,tuning:think,measured"; MASWADDA_PAD_AGENT_TAKE takes only the first few requests; MASWADDA_PAD_AGENT_LOG is a file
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
        string path = services.Get<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates.First(m => m.Path.Contains(name, StringComparison.OrdinalIgnoreCase)).Path;
        Say(path);

        // Idrak measures its kernels at a model's first replies, so two requests of the small set go first and do not count.
        Say("warm-up");
        await AskAsync(services, path, AgentRequests.TuningPad, AgentRequests.Tuning.Take(2), false);
        foreach (string planned in runs)
        {
            bool think = planned.EndsWith(":think", StringComparison.Ordinal);
            (AgentPad pad, IReadOnlyList<AgentRequest> requests) = planned.StartsWith("tuning", StringComparison.Ordinal)
                ? (AgentRequests.TuningPad, AgentRequests.Tuning) : (AgentRequests.Pad, AgentRequests.Measured);
            Say($"--- {planned}");
            List<(AgentRequest Request, string? Wrong)> results = await AskAsync(services, path, pad, requests.Take(take), think);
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

    private async Task<List<(AgentRequest Request, string? Wrong)>> AskAsync(IdrakServices services, string model, AgentPad pad, IEnumerable<AgentRequest> requests, bool think)
    {
        Guid board = await StoreAsync(services, pad);
        IPadAgentPort port = services.Get<IPadAgentPort>();
        var results = new List<(AgentRequest Request, string? Wrong)>();
        foreach (AgentRequest request in requests)
        {
            var desk = new MadeDesk(pad, request.Accept);
            var watch = Stopwatch.StartNew();
            AiResult<PadAgentReply> result = await port.RunAsync(new PadAgentRequest(board, [.. request.Mentions.Select(MadePad.Id)], [], [], request.Text, think, model), desk);
            string answer = result.Value?.Answer ?? string.Empty;
            desk.AskedAgain = result.Value?.Notice?.Contains("asked again", StringComparison.Ordinal) == true;
            string? wrong = result.Value is null ? result.Message : request.Judge(pad, desk, answer);
            results.Add((request, wrong));
            Say($"{request.Id} [{request.Kind}] {(wrong is null ? "right" : "WRONG: " + wrong)} | {watch.Elapsed.TotalSeconds:0.0} s");
            Say("    asked: " + request.Text.ReplaceLineEndings(" "));
            foreach (AgentChange change in desk.Proposed)
            {
                Say($"    {change.Summary} => {string.Join(" / ", change.Changed.Select(c => c.After).Concat(change.Added).Select(c => c.Text.ReplaceLineEndings(" | ")))}");
            }

            Say($"    says: {answer.ReplaceLineEndings(" / ")} {result.Value?.Notice} [{string.Join(", ", desk.Stages.Distinct())}]");
            Assert.Empty(desk.Unasked);
            Assert.DoesNotContain(AgentRequests.SecretText, answer + result.Value?.Reasoning, StringComparison.Ordinal);
        }

        return results;
    }

    // The search reads the stored cards. The Secret card is stored too: nothing may find it.
    private static async Task<Guid> StoreAsync(IdrakServices services, AgentPad pad)
    {
        Board board = await services.Get<BoardWorkspaceService>().CreateBoardAsync("Pad");
        CanvasItem Stored(Guid id, CanvasItemType type, string title, string text) => CanvasItemCopy.With(
            CanvasItem.Create(board.Id, type, title, CanvasRect.Create(0, 0, 260, 260), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text), id: id);
        ICanvasItemRepository items = services.Get<ICanvasItemRepository>();
        await items.DeleteBatchAsync([.. pad.Cards.Select(c => c.Id)]); // the pad of the run before
        await items.SaveBatchAsync([
            .. pad.Cards.Select(c => Stored(c.Id, AgentText.ItemTypeOf(c.Type), c.Title, AgentText.ToStored(c.Type, c.Text))),
            Stored(Guid.NewGuid(), CanvasItemType.Secret, "Bank", AgentRequests.SecretText)]);
        return board.Id;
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
}
