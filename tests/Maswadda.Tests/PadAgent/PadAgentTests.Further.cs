using System.Text.Json;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.CardGraph;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Ai;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.PadAgent;

/// <summary>The 12 actions beyond the cards of the pad, with a scripted model and a made-up writer.</summary>
public sealed partial class PadAgentTests
{
    private static readonly AgentPadName[] Pads = [.. FurtherRequests.PadNames.Select((name, i) => new AgentPadName(new Guid(1000 + i, 0, 0, new byte[8]), name))];
    private readonly MadeWriter _writer = new();
    private PadAgentReach? _reach;

    private static AgentPad InApp => AgentRequests.Pad.InApp(Pads);

    /// <summary>The trained model learned these definitions: not a letter may differ, nor their order.</summary>
    [Fact]
    public void TheDefinitions_AreTheOnesTheTrainedModelLearned()
    {
        using var stop = new CancellationTokenSource();
        var tools = new PadAgentTools(new MadeDesk(InApp, true), (_, _, _) => Task.FromResult<IReadOnlyList<Guid>>([]), (text, _) => text, 1000, stop, Reach());
        JsonArray learned = (JsonArray)JsonNode.Parse(File.ReadAllText(RepoPaths.File("tools/function-model/new-tools.json")))!;
        string[] offered = [.. tools.Registry().Definitions.Skip(9).Select(d => Line(d.Name, d.Description, d.Parameters))];
        Assert.Equal(learned.Select(t => Line((string)t!["name"]!, (string)t["description"]!, t["parameters"])), offered);

        // Without them the first nine are as they were.
        Assert.Equal(9, new PadAgentTools(new MadeDesk(InApp, true), (_, _, _) => Task.FromResult<IReadOnlyList<Guid>>([]), (text, _) => text, 1000, stop).Registry().Definitions.Count);

        static string Line(string name, string? description, JsonNode? parameters) => $"{name}|{description}|{parameters!.ToJsonString()}";
    }

    [Fact]
    public async Task ATextIsWrittenByTheWriter_WithTheCardsItIsAbout_AndShownBeforeTheYes()
    {
        MadeDesk desk = await AskAsync(true, ["c1"], Call("write_text", new() { ["request"] = "a mail to Sara", ["cards"] = new JsonArray(Key("c1")) }));
        AgentChange asked = Assert.Single(desk.Proposed);
        Assert.Equal((AgentAction.Write, "Written: a mail to Sara"), (asked.Action, asked.Added[0].Text));
        Assert.Contains("Budget: 1200 euros.", _writer.Cards, StringComparison.Ordinal);
        Assert.Equal(AgentRequests.Pad.Cards.Count + 1, desk.Pad.Cards.Count);
        Assert.DoesNotContain("Written:", Told()[0], StringComparison.Ordinal); // the text stays out of the agent's room
    }

    [Theory]
    [InlineData("translate", "c9", AgentAction.Translate, false)] // a note is translated where it is
    [InlineData("translate", "c4", AgentAction.Translate, true)] // a list is not replaced by a plain text
    [InlineData("summarize", "c1", AgentAction.Summarize, true)]
    [InlineData("explain", "c1", AgentAction.Explain, true)]
    public async Task OneCard_IsTranslatedSummarizedOrExplained(string action, string card, AgentAction expected, bool isNew)
    {
        MadeDesk desk = await AskAsync(true, [card], Call("ai_card", new() { ["card"] = Key(card), ["action"] = action }));
        AgentChange asked = Assert.Single(desk.Proposed);
        Assert.Equal((expected, MadePad.Id(card)), (asked.Action, asked.Source!.Id));
        AgentCard made = isNew ? Assert.Single(asked.Added) : Assert.Single(asked.Changed).After;
        Assert.Equal($"{expected}: {AgentRequests.Pad.Get(card).Text}", made.Text);
        Assert.Equal(isNew, desk.Pad.Linked(MadePad.Id(card), made.Id));
        Assert.Equal(isNew, desk.Pad.Get(card) == AgentRequests.Pad.Get(card));
    }

    [Fact]
    public async Task WhatWasNotWritten_IsToldToTheUser_AndNothingIsAsked()
    {
        _writer.Fails = "The model is gone.";
        MadeDesk desk = await AskAsync(true, ["c1"], Call("write_text", new() { ["request"] = "a mail" }), Call("ai_card", new() { ["card"] = Key("c1"), ["action"] = "summarize" }));
        Assert.Empty(desk.Proposed);
        Assert.Equal("The model is gone.", _reply!.Notice);
        Assert.All(Told(), t => Assert.Contains("not written", t, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Recipes", "Recipes")]
    [InlineData("recipes", "Recipes")]
    [InlineData("Kitchen", "Kitchen renovation")] // one pad only can be meant, and the question names it whole
    [InlineData("الصيف", "سفر الصيف")]
    [InlineData("Budget", null, "“Budget 2026”, “Budget 2027”")]
    [InlineData("Holiday", null, "“Recipes”")]
    [InlineData("Work", null)] // open already
    public async Task APad_IsOpenedOnlyWhenItIsClearWhich(string said, string? opened, string? notice = null)
    {
        MadeDesk desk = await AskAsync(true, [], Call("open_pad", new() { ["name"] = said }));
        Assert.Equal(opened is null ? [] : [opened], desk.Proposed.Select(c => c.Pad!.Title));
        if (notice is not null)
        {
            Assert.Contains(notice, _reply!.Notice, StringComparison.Ordinal);
            Assert.Contains("do not create", Told()[0], StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("tomorrow at 5", "Monday, 28 December 2026, 17:00")]
    [InlineData("غدًا الساعة 5", "Monday, 28 December 2026, 17:00")]
    [InlineData("tomorrow", "Monday, 28 December 2026, 09:00")]
    [InlineData("some day", null)]
    [InlineData("yesterday at 5", null)]
    public async Task AReminder_HasAnExactTime_OrIsAskedAbout(string said, string? at)
    {
        MadeDesk desk = await AskAsync(true, [], Call("add_reminder", new() { ["text"] = "Call the bank", ["when"] = said }));
        Assert.Equal(at is null ? [] : [at], desk.Proposed.Select(c => AgentTimes.Day(c.When!.Value with { HasTime = true })));
        if (at is null)
        {
            Assert.Contains(said, _reply!.Notice, StringComparison.Ordinal);
            Assert.Contains("ask the user", Told()[0], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnEvent_GoesIntoTheCalendarOfThePad_OrOnANewOne()
    {
        JsonObject Dentist() => new() { ["title"] = "Dentist", ["when"] = "14 January at 3:30 pm" };
        MadeDesk without = await AskAsync(true, [], Call("add_event", Dentist()));
        Assert.Equal("Thursday, 14 January 2027, 15:30: Dentist", Assert.Single(without.Proposed[0].Added).Text);

        AgentPad pad = InApp with { Cards = InApp.Cards.Add(MadePad.Card("c20", AgentTimes.Calendar, "Dates", "")) };
        var desk = new MadeDesk(pad, true);
        _reach = Reach();
        await RunAsync(Request([]), desk, Call("add_event", Dentist()));
        Assert.Equal((MadePad.Id("c20"), 0), (desk.Proposed[0].Source!.Id, desk.Proposed[0].Added.Count));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1e300)]
    [InlineData(1441)]
    public async Task ATimerThatCannotRun_IsNotAsked(double minutes) =>
        Assert.Empty((await AskAsync(true, [], Call("add_timer", new() { ["minutes"] = minutes }))).Proposed);

    [Fact]
    public async Task WhatIsAlreadySo_IsNotAsked_AndTheNameOfAPadThatExistsIsSaid()
    {
        MadeDesk desk = await AskAsync(true, ["c3"],
            Call("set_theme", new() { ["theme"] = "light" }), Call("rename_pad", new() { ["name"] = "Work" }),
            Call("fold_cards", new() { ["cards"] = new JsonArray(Key("c3")), ["folded"] = false }), Call("create_pad", new() { ["name"] = "recipes" }));
        Assert.Contains("already", Assert.Single(desk.Proposed).Warning, StringComparison.Ordinal);
        Assert.Equal(3, Told().Count(t => t.Contains("already so", StringComparison.Ordinal)));
    }

    /// <summary>An app window has only its pad: what needs the main window says so, and nothing is asked.</summary>
    [Fact]
    public async Task WithoutTheMainWindow_ThePadsAndTheLook_AreLeftAlone()
    {
        _reach = Reach();
        var desk = new MadeDesk(AgentRequests.Pad with { Now = InApp.Now }, true);
        await RunAsync(Request([]), desk, Call("create_pad", new() { ["name"] = "A" }), Call("open_pad", new() { ["name"] = "A" }), Call("search_pads", new() { ["query"] = "A" }),
            Call("set_theme", new() { ["theme"] = "dark" }), Call("export_pad", []));
        Assert.Empty(desk.Proposed);
        Assert.All(Told(), t => Assert.Contains("main window", t, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSearch_NamesThePad_AndNeverGivesAPrivateCard()
    {
        HybridSearchHit Hit(int pad, string card, CanvasItemType type, string text) => new(Pads[pad].Id, MadePad.Id(card), type, "Title " + card, text, 1, 1, 1) { Passage = text };
        _reach = new PadAgentReach(_writer, (_, _, _) => Task.FromResult<IReadOnlyList<HybridSearchHit>>([
            .. Enum.GetValues<CanvasItemType>().Where(PrivateCards.Has).Select((t, i) => Hit(1, $"c{200 + i}", t, "hidden words")),
            Hit(0, "c77", CanvasItemType.Text, "hidden words"), // on this pad, but not among the cards the agent may read
            Hit(1, "c101", CanvasItemType.Text, "The white tiles cost 340 euros."),
            Hit(0, "c3", CanvasItemType.Text, "Water")]));
        var desk = new MadeDesk(InApp, true);
        await RunAsync(Request([]), desk, Call("search_pads", new() { ["query"] = "tiles" }), Call("color_cards", new() { ["cards"] = new JsonArray(Key("c3")), ["color"] = "red" }));

        Assert.Contains("on the pad “Kitchen renovation”", Told()[0], StringComparison.Ordinal);
        Assert.Contains("340", Told()[0], StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", Told()[0], StringComparison.Ordinal);
        Assert.Equal((Pads[1], MadePad.Id("c101"), "Title c101"), Assert.Single(_reply!.Elsewhere) is var found ? (found.Pad, found.Card, found.Title) : default);
        Assert.Equal(AgentAction.Color, Assert.Single(desk.Proposed).Action); // searching did not ask; the card found on this pad can be changed
    }

    [Fact]
    public void TheAgentReadsNoPrivateCard_OfAnyType() =>
        Assert.All(Enum.GetValues<CanvasItemType>().Where(PrivateCards.Has), t => Assert.False(AgentText.IsReadable(t), t.ToString()));

    [Fact]
    public void OnlyChangesOfThePad_AreCoveredByAcceptAll()
    {
        AgentAction[] asked = [.. Enum.GetValues<AgentAction>().Where(a => new AgentChange(a, InApp, InApp, []).AlwaysAsk)];
        Assert.Equal([AgentAction.Delete, AgentAction.CreatePad, AgentAction.OpenPad, AgentAction.RenamePad, AgentAction.Theme, AgentAction.Export], asked);
    }

    private PadAgentReach Reach() => new(_writer, (_, _, _) => Task.FromResult<IReadOnlyList<HybridSearchHit>>([]));

    private static AgentRequest Request(string[] mentions) => new("en-0", "further", "Do it.", mentions, [], (_, _) => true);

    private async Task<MadeDesk> AskAsync(bool accept, string[] mentions, params ChatMessage[] calls)
    {
        _reach ??= Reach();
        return await RunAsync(Request(mentions), new MadeDesk(InApp, accept), calls);
    }

    private string[] Told() => [.. _model!.Requests[^1].Messages.Where(m => m.Role == "tool").Select(m => m.Content)];

    private sealed class MadeWriter : IPadWriter
    {
        public string Cards { get; private set; } = string.Empty;

        public string? Fails { get; set; }

        public Task<AiResult<(string Text, bool Cut)>> WriteAsync(string request, string cards, CancellationToken ct)
        {
            Cards = cards;
            return Task.FromResult(Fails is null ? AiResult<(string, bool)>.Ok(("Written: " + request, false)) : AiResult<(string, bool)>.Fail(Fails));
        }

        public Task<AiResult<string>> ReadCardAsync(AgentAction action, string text, bool? arabic, CancellationToken ct) =>
            Task.FromResult(Fails is null ? AiResult<string>.Ok($"{action}: {text}") : AiResult<string>.Fail(Fails));
    }
}
