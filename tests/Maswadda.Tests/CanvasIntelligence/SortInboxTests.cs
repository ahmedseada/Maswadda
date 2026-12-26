using System.Globalization;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.CanvasIntelligence;
using Maswadda.App.ViewModels;
using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Ai;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CanvasIntelligence;

/// <summary>O13: every card of the Inbox gets a pad and a tick; the ticked cards move as one step.</summary>
[Collection("RealEmbedding")]
public sealed class SortInboxTests(ITestOutputHelper output)
{
    [Fact]
    public async Task EveryCard_GetsItsBestPad_AndOnlyClearMatchesAreTicked()
    {
        using var f = new CardGraphFixture();
        (Board inbox, Board physics, Board kitchen) = await PadsAsync(f);
        CanvasItem lecture = await f.AddCardAsync(inbox.Id, "Lecture", "electron energy and photon", y: 0);
        CanvasItem cake = await f.AddCardAsync(inbox.Id, "Cake", "sugar flour oven", y: 200);
        CanvasItem trip = await f.AddCardAsync(inbox.Id, "Flight", "passport and hotel", y: 400);
        CanvasItem secret = await f.AddCardAsync(inbox.Id, "Wifi", "quantum password", CanvasItemType.Secret, y: 600);
        await f.AddCardAsync(inbox.Id, "Group", null, CanvasItemType.BoardPortal, y: 800);
        var port = new FakeEmbeddingPort(TopicVectors.Embed);

        InboxSortResult result = await Service(f, port).SuggestForPadAsync(inbox.Id);

        Assert.Equal([lecture.Id, cake.Id, trip.Id, secret.Id], result.Cards.Select(c => c.ItemId));
        Assert.Equal((physics.Id, true), (result.Cards[0].Suggestion!.BoardId, result.Cards[0].IsClear));
        Assert.Equal((kitchen.Id, true), (result.Cards[1].Suggestion!.BoardId, result.Cards[1].IsClear));
        Assert.False(result.Cards[2].IsClear);
        Assert.Null(result.Cards[3].Suggestion);
        Assert.Contains("never read", result.Cards[3].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(port.SeenTexts, t => t.Contains("password", StringComparison.Ordinal));
        Assert.Equal(["Kitchen", "Physics"], result.Pads.Select(p => p.Title));
        Assert.All(await f.Items.GetByBoardIdAsync(inbox.Id), i => Assert.Equal(inbox.Id, i.BoardId)); // only looked at
    }

    [Fact]
    public async Task Cards_MoveToSeveralPads_InOneUndoStep_WithTheirLines()
    {
        using var f = new CardGraphFixture();
        (Board inbox, Board physics, Board kitchen) = await PadsAsync(f);
        CanvasItem a = await f.AddCardAsync(inbox.Id, "A", "electron");
        CanvasItem b = await f.AddCardAsync(inbox.Id, "B", "photon", x: 300);
        CanvasItem c = await f.AddCardAsync(inbox.Id, "C", "flour", y: 300);
        CanvasItem stays = await f.AddCardAsync(inbox.Id, "D", "later", y: 600);
        await f.ConnectAsync(inbox.Id, a.Id, b.Id, "kept");
        await f.ConnectAsync(inbox.Id, b.Id, c.Id, "between two pads");
        await f.ConnectAsync(inbox.Id, c.Id, stays.Id, "left behind");
        AutoFileService service = Service(f, new FakeEmbeddingPort(TopicVectors.Embed));

        CardGraphResult result = await service.FileManyAsync([new(a.Id, physics.Id), new(b.Id, physics.Id), new(c.Id, kitchen.Id)]);

        Assert.Equal([physics.Id, physics.Id, kitchen.Id, inbox.Id], await PadsOfAsync(f, a, b, c, stays));
        Assert.Equal("kept", Assert.Single(await f.Connections.GetByBoardIdAsync(physics.Id)).Label);
        Assert.Empty(await f.Connections.GetByBoardIdAsync(inbox.Id));
        Assert.Contains("2 line(s)", Assert.Single(result.Notes), StringComparison.Ordinal);

        await f.History.UndoAsync();
        Assert.False(f.History.CanUndo);
        Assert.Equal([inbox.Id, inbox.Id, inbox.Id, inbox.Id], await PadsOfAsync(f, a, b, c, stays));
        Assert.Equal(3, (await f.Connections.GetByBoardIdAsync(inbox.Id)).Count);
    }

    [Fact]
    public async Task WithoutTheModel_TheReasonIsShown_AndNothingIsListed()
    {
        using var f = new CardGraphFixture();
        (Board inbox, _, _) = await PadsAsync(f);
        await f.AddCardAsync(inbox.Id, "A", "electron");
        AutoFileService service = Service(f, new UnavailableEmbeddingPort("no embedding model was found."));

        CardGraphException refusal = await Assert.ThrowsAsync<CardGraphException>(() => service.SuggestForPadAsync(inbox.Id));

        Assert.Contains("no embedding model was found", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Panel_IsOfferedOnlyOnAnInbox_LetsThePadBeChanged_AndMovesTheTickedCards()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board physics = await h.CreatePadAsync("Physics");
        await h.CreatePadAsync("Kitchen");
        Board inbox = await h.CreatePadAsync(" inbox ");
        await OpenAsync(h, physics);
        await h.Board.CreateTextNoteWithContentAsync(0, 0, "Quantum", "quantum electron photon");
        using CanvasIntelligenceViewModel vm = Drawer(h, new FakeEmbeddingPort(TopicVectors.Embed));
        Assert.False(vm.IsInboxOpen);
        Assert.False(vm.SortInboxCommand.CanExecute(null));

        await OpenAsync(h, inbox);
        CanvasItemViewModel lecture = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Lecture", "electron energy"))!;
        CanvasItemViewModel trip = (await h.Board.CreateTextNoteWithContentAsync(0, 300, "Trip", "hotel flight"))!;
        CanvasItemViewModel later = (await h.Board.CreateTextNoteWithContentAsync(0, 600, "Later", "passport"))!;
        Assert.True(vm.SortInboxCommand.CanExecute(null));
        await vm.SortInboxAsync();

        Assert.True(vm.IsSortInboxTab);
        Assert.Equal([true, false, false], vm.SortInbox.Cards.Select(c => c.IsTicked));
        Assert.Equal("Move 1 card", vm.SortInbox.MoveLabel);
        InboxCardViewModel unsure = vm.SortInbox.Cards[1];
        PadChoice other = unsure.Pads.First(p => p != unsure.SelectedPad);
        unsure.SelectedPad = other;
        Assert.True(vm.SortInbox.Cards[1].IsTicked);
        Assert.Equal(3, (await h.Items.GetByBoardIdAsync(inbox.Id)).Count); // nothing moved yet
        h.History.ForgetPad(inbox.Id);

        await ((AsyncRelayCommand)vm.SortInbox.MoveCommand).ExecuteAsync(null);

        Assert.Equal(later.Id, Assert.Single(await h.Items.GetByBoardIdAsync(inbox.Id)).Id);
        Assert.Contains(await h.Items.GetByBoardIdAsync(physics.Id), i => i.Id == lecture.Id);
        Assert.Contains(await h.Items.GetByBoardIdAsync(other.Id), i => i.Id == trip.Id);
        Assert.Equal("Later", Assert.Single(vm.SortInbox.Cards).Title);
        await h.Board.UndoAsync();
        Assert.Equal(3, (await h.Items.GetByBoardIdAsync(inbox.Id)).Count);

        await OpenAsync(h, physics);
        Assert.Empty(vm.SortInbox.Cards);
        Assert.False(vm.IsInboxOpen);
    }

    /// <summary>
    /// Opt-in: the last card of each topic (and the cards of no topic) in an Inbox, the other cards on named pads, with the
    /// real multilingual MiniLM. A clear match must be the right pad.
    /// </summary>
    [Theory]
    [Trait("Category", "RealModels")]
    [InlineData(1, "a:Finance|b:App login|c:Holidays|d:Recipes|e:Database|f:Health|g:Hiring|h:Home")]
    [InlineData(2, "a:Checkout|b:Releases|c:Customers|d:Costs")]
    public async Task RealModel_SortsAMadeUpInbox(int set, string pads)
    {
        if (IdrakServices.RealModels is not { } models)
        {
            return;
        }

        await using IdrakServices idrak = await IdrakServices.CreateAsync(models);
        using var f = new CardGraphFixture();
        Board inbox = await f.AddBoardAsync("Inbox");
        var topics = new Dictionary<char, Board>();
        foreach (string pad in pads.Split('|'))
        {
            topics[pad[0]] = await f.AddBoardAsync(pad[2..]);
        }

        (char Topic, string Title, string Text)[] cards = set == 1 ? RealModelRelatedCardsTests.Cards : RealModelRelatedCardsTests.ProjectCards;
        var expected = new Dictionary<Guid, Guid?>();
        foreach (var group in cards.GroupBy(c => c.Topic))
        {
            (char Topic, string Title, string Text)[] all = [.. group];
            foreach ((char topic, string title, string text) in Loose(all))
            {
                CanvasItem item = await f.AddCardAsync(inbox.Id, title, text, y: expected.Count * 200);
                expected[item.Id] = topics.TryGetValue(topic, out Board? board) ? board.Id : null;
            }

            foreach ((char topic, string title, string text) in all.Except(Loose(all)))
            {
                await f.AddCardAsync(topics[topic].Id, title, text);
            }
        }

        InboxSortResult result = await new AutoFileService(f.Boards, f.Items, f.Index(idrak.Get<ITextEmbeddingPort>()), f.Rewriter, idrak.Get<IVectorSearchPort>())
            .SuggestForPadAsync(inbox.Id);

        foreach (InboxCard card in result.Cards)
        {
            bool right = expected[card.ItemId] == card.Suggestion?.BoardId;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{(card.IsClear ? "ticked  " : "unticked")} {(expected[card.ItemId] is null ? "no pad" : right ? "right" : "WRONG")} {card.Suggestion?.Score:0.00} {card.Title} -> {card.Suggestion?.BoardTitle}"));
        }

        int belongs = expected.Values.Count(v => v is not null);
        int rightTicks = result.Cards.Count(c => c.IsClear && c.Suggestion!.BoardId == expected[c.ItemId]);
        int wrongTicks = result.Cards.Count(c => c.IsClear) - rightTicks;
        output.WriteLine($"{rightTicks} of {belongs} cards ticked with the right pad, {wrongTicks} ticked wrongly, {result.Cards.Count} cards");
        Assert.True(rightTicks >= belongs / 2, $"{rightTicks} of {belongs}");
        Assert.True(wrongTicks <= 1, $"{wrongTicks} wrong ticks");

        static (char, string, string)[] Loose((char Topic, string Title, string Text)[] all) => all[0].Topic == '-' ? all : [all[^1]];
    }

    private static async Task<(Board Inbox, Board Physics, Board Kitchen)> PadsAsync(CardGraphFixture f)
    {
        Board inbox = await f.AddBoardAsync("Inbox");
        Board physics = await f.AddBoardAsync("Physics");
        Board kitchen = await f.AddBoardAsync("Kitchen");
        await f.AddCardAsync(physics.Id, "Quantum", "quantum electron photon");
        await f.AddCardAsync(kitchen.Id, "Bread", "flour sugar oven bake");
        return (inbox, physics, kitchen);
    }

    private static AutoFileService Service(CardGraphFixture f, ITextEmbeddingPort port) =>
        new(f.Boards, f.Items, f.Index(port), f.Rewriter, new IdrakVectorSearch());

    private static async Task<Guid[]> PadsOfAsync(CardGraphFixture f, params CanvasItem[] items)
    {
        var pads = new List<Guid>();
        foreach (CanvasItem item in items)
        {
            pads.Add((await f.Items.GetByIdAsync(item.Id))!.BoardId);
        }

        return [.. pads];
    }

    private static async Task OpenAsync(PadWorkspaceHarness h, Board pad) => h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);

    private static CanvasIntelligenceViewModel Drawer(PadWorkspaceHarness h, ITextEmbeddingPort port)
    {
        var index = new CardEmbeddingIndex(DefaultCardPlainTextProvider.Instance, port);
        var rewriter = new CardGraphRewriter(h.Items, h.Connections, h.Vault, h.Clock, h.History, DefaultCardPlainTextProvider.Instance);
        return new CanvasIntelligenceViewModel(
            h.Board,
            h.Workspace,
            new DuplicateFinderService(h.Boards, h.Items, index, rewriter, new IdrakVectorSearch()),
            new AutoFileService(h.Boards, h.Items, index, rewriter, new IdrakVectorSearch()),
            h.History,
            h.Main.Notifications,
            h.Bus,
            h.Settings,
            NullLogger<CanvasIntelligenceViewModel>.Instance);
    }
}
