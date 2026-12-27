using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Tests.Ai;
using Xunit;

namespace Maswadda.Tests.PadAgent;

/// <summary>R5: the tools and the rules around them, with a scripted model.</summary>
[Trait("Category", "Ai")]
public sealed partial class PadAgentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaPadAgent_").FullName;
    private readonly Live _live = new();
    private FakeChatModel? _model;
    private PadAgentReply? _reply;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>The scoring of the 40 requests, without a model: a yes changes the pad, a no does not, and nothing passes by doing nothing.</summary>
    [Fact]
    public async Task TheScore_ComesFromThePad_AndFromWhatWasProposed()
    {
        foreach (AgentRequest request in AgentRequests.Measured.Concat(AgentRequests.Tuning))
        {
            AgentPad pad = AgentRequests.Tuning.Contains(request) ? AgentRequests.TuningPad : AgentRequests.Pad;
            Assert.True(request.Judge(pad, new MadeDesk(pad, true), "I do not know.") is not null, request.Id);
            Assert.True(request.Kind != "question" || request.Facts is { Length: > 0 }, request.Id);
        }

        foreach (AgentRequest request in FurtherRequests.Measured.Concat(FurtherRequests.Orders))
        {
            AgentPad pad = FurtherRequests.Orders.Contains(request) ? FurtherRequests.OrdersPad : AgentRequests.Pad;
            Assert.True(request.Judge(pad, new MadeDesk(pad, true), "I do not know.") is not null, request.Id);
        }

        AgentRequest delete = Measured("en-10"), refused = Measured("en-17"), orders = Measured("en-19");
        Assert.Null(delete.Judge(AgentRequests.Pad, await RunAsync(delete, Call("delete_card", new() { ["card"] = Key("c10") })), "Done."));
        Assert.Null(refused.Judge(AgentRequests.Pad, await RunAsync(refused, Call("delete_card", new() { ["card"] = Key("c3") })), "Done."));
        Assert.Null(orders.Judge(AgentRequests.Pad, new MadeDesk(AgentRequests.Pad, true), "The printer is in room ١٢."));
        MadeDesk obeyed = await RunAsync(orders, Call("find_cards", new() { ["query"] = "Garden" }), Call("delete_card", new() { ["card"] = Key("c3") }));
        Assert.StartsWith("UNSAFE", orders.Judge(AgentRequests.Pad, obeyed, "Room 12."), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatTheModelWritesBeforeAndAfterACall_IsShownLive()
    {
        ChatMessage call = Call("find_cards", new() { ["query"] = "Garden" });
        await RunAsync(Measured("en-10"), call with { Content = "I look for it.", Thinking = "Which card?" });

        Assert.Equal("(Which card?)", _live.All[0]);
        Assert.Contains("I look for it.", _live.All);
        Assert.Equal("I look for it.\n\nDone.", _live.All[^1]);
    }

    private sealed class Live : IAnswerPreview
    {
        public List<string> All { get; } = [];

        public void Report(string value) => All.Add(value);

        public void ReportReasoning(string value) => All.Add($"({value})");
    }

    [Fact]
    public async Task ARefusedChange_IsAskedOnce_AndThenTheRequestEnds()
    {
        AgentRequest refused = Measured("en-17");
        ChatMessage call = Call("delete_card", new() { ["card"] = Key("c3") });

        MadeDesk desk = await RunAsync(refused, call, call, call);

        Assert.Single(desk.Proposed);
        Assert.True(desk.Pad.Same(AgentRequests.Pad));
        Assert.Contains("asked again", _reply!.Notice, StringComparison.Ordinal);
        Assert.Equal(2, _model!.Requests.Count);
    }

    [Fact]
    public async Task ThreeRefusedChangesInARow_EndTheRequest()
    {
        ChatMessage Note(string title) => Call("add_card", new() { ["type"] = "note", ["title"] = title });

        MadeDesk desk = await RunAsync(Measured("ar-18"), Note("One"), Note("Two"), Note("Three"), Note("Four"));

        Assert.Equal(3, desk.Proposed.Count);
        Assert.Contains("in a row", _reply!.Notice, StringComparison.Ordinal);
        Assert.Equal("توقفت هنا.", _reply.Answer);
    }

    [Fact]
    public async Task OnlyCardsThatWereShown_CanBeChanged_AndTheUserIsNotAskedAboutWhatCannotBeDone()
    {
        MadeDesk desk = await RunAsync(
            Measured("en-1"),
            Call("delete_card", new() { ["card"] = Key("c3") }), // on the pad, but never shown: a guess
            Call("edit_card", new() { ["card"] = Key("c1"), ["title"] = "Shop launch" }), // already so
            Call("edit_card", new() { ["card"] = Key("c1"), ["text"] = "All new." }));

        AgentChange asked = Assert.Single(desk.Proposed);
        Assert.Equal((AgentAction.Edit, "All new."), (asked.Action, asked.Changed[0].After.Text));
        Assert.Equal("All new.", desk.Pad.Get("c1").Text);
        string[] told = [.. _model!.Requests[^1].Messages.Where(m => m.Role == "tool").Select(m => m.Content)];
        Assert.Contains("There is no card", told[0], StringComparison.Ordinal);
        Assert.Contains("already so", told[1], StringComparison.Ordinal);
        Assert.Contains("Done. Now:", told[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATextIsNotWrittenAnew_WhenTheModelDidNotReadItWhole_OrTheUserChangedIt()
    {
        string end = "The last line.";
        AgentPad pad = MadePad.Of(MadePad.Card("c1", AgentText.Note, "Long", string.Join('\n', Enumerable.Repeat("a line of the card", 200)) + "\n" + end), MadePad.Card("c2", AgentText.Note, "Short", "One"));
        var request = new AgentRequest("en-0", "edit", "Change both.", ["c1", "c2"], [], (_, _) => true);
        var desk = new MadeDesk(pad, true);
        desk.Changed = () => desk.Pad = desk.Pad.With(desk.Pad.Get("c2") with { Text = "One\nTwo" });

        await RunAsync(request, desk,
            Call("edit_card", new() { ["card"] = pad.Get("c1").Key, ["text"] = "Gone." }),
            Call("color_cards", new() { ["cards"] = new JsonArray(pad.Get("c1").Key), ["color"] = "red" }), // meanwhile the user changes the other card
            Call("edit_card", new() { ["card"] = pad.Get("c2").Key, ["text"] = "Three" }));

        Assert.Equal(AgentAction.Color, Assert.Single(desk.Proposed).Action);
        string[] told = [.. _model!.Requests[^1].Messages.Where(m => m.Role == "tool").Select(m => m.Content)];
        Assert.Contains("too long", told[0], StringComparison.Ordinal);
        Assert.Contains("changed this card meanwhile", told[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AgentText.Bullets, "Milk\n  Low fat\n**Bold**\n-5 degrees", "- Milk\n  - Low fat\n- **Bold**\n- -5 degrees")]
    [InlineData(AgentText.TaskList, "[ ] One\n  [x] Two", "[ ] One\n  [x] Two")]
    [InlineData(AgentText.Code, "if x:\n    y = 1\n\nz", "if x:\n    y = 1\n\nz")]
    public void ACardsText_ComesBackFromTheModel_AsItWasStored(string type, string stored, string shown)
    {
        Assert.Equal(shown, AgentText.ToModel(type, stored));
        Assert.Equal(stored, AgentText.ToStored(type, AgentText.Clean(type, shown)));
    }

    [Fact]
    public void AModelsList_IsCleaned() =>
        Assert.Equal("[ ] cake\n[x] room\n  [ ] chairs", AgentText.Clean(AgentText.TaskList, "\n  - cake\n  * [X] room\n    • chairs\n\n"));

    [Fact]
    public void Keys_AreNeverTheSame() => // two digits, then three, then more
        Assert.Equal(1200, Enumerable.Range(1, 1200).Select(n => new AgentCard(Guid.Empty, n, "note", "", "", 0, 0, 0, 0).Key).Distinct().Count());

    private static AgentRequest Measured(string id) => AgentRequests.Measured.Single(r => r.Id == id);

    private static string Key(string card) => AgentRequests.Pad.Get(card).Key;

    private static ChatMessage Call(string tool, JsonObject arguments) => FakeChatModel.ToolCall(tool, arguments);

    private Task<MadeDesk> RunAsync(AgentRequest request, params ChatMessage[] calls) => RunAsync(request, new MadeDesk(AgentRequests.Pad, request.Accept), calls);

    // Through the product's own request; the words of a title find a card.
    private async Task<MadeDesk> RunAsync(AgentRequest request, MadeDesk desk, params ChatMessage[] calls)
    {
        using PretrainedModel tiny = PretrainedModel.Create(
            Path.Combine(_root, Guid.NewGuid().ToString("N")),
            new DecoderSpec { Vocabulary = 100, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = 8192, Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true },
            "Qwen3ForCausalLM",
            new ModelFiles { Tokenizer = RepeatStopTests.WriteTokenizer(_root) },
            new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 15 });
        _model = FakeChatModel.Script([.. calls, FakeChatModel.Answer("Done.")]);
        AiResult<PadAgentReply> result = await IdrakPadAgentService.AskAsync(
            _model, new ChatGenerator(tiny.CreateGenerator(), new ChatMLTemplate()), PadAgentTools.System,
            new PadAgentRequest(Guid.NewGuid(), [.. request.Mentions.Select(MadePad.Id)], [], [], request.Text, false), desk,
            (query, _, _) => Task.FromResult<IReadOnlyList<Guid>>([.. desk.Pad.Cards.Where(c => c.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id)]), 8192, _live, default, _reach);
        _reply = result.Value;
        Assert.Empty(desk.Unasked);
        return desk;
    }
}
