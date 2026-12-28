using Maswadda.App.RelatedCards;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

public sealed class LinkSuggestionsTests
{
    private static async Task<(PadWorkspaceHarness H, FakeRelatedCards Port, List<CanvasItemViewModel> Cards)> OpenPadAsync(int cards)
    {
        var port = new FakeRelatedCards();
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(relatedCards: port);
        Board pad = await h.CreatePadAsync("Pad");
        await h.CreatePadAsync("Other");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        var made = new List<CanvasItemViewModel>();
        for (int i = 0; i < cards; i++)
        {
            made.Add((await h.Board.CreateTextNoteWithContentAsync(i * 300, 0, $"Card {i}", $"Text {i}"))!);
        }

        return (h, port, made);
    }

    private static RelatedPairsResult Pairs(params (CanvasItemViewModel A, CanvasItemViewModel B)[] pairs) =>
        new([.. pairs.Select((p, i) => new RelatedPair(p.A.Id, p.B.Id, 0.9 - (i * 0.01)))], RelatedCardsState.Compared, null);

    [Fact]
    public async Task ASuggestion_IsSavedOnlyWhenKept_AndUndoTakesItBack()
    {
        (PadWorkspaceHarness h, FakeRelatedCards port, List<CanvasItemViewModel> cards) = await OpenPadAsync(3);
        await using PadWorkspaceHarness _ = h;
        LinkSuggestionsViewModel links = h.Board.LinkSuggestions!;
        port.Pairs = Pairs((cards[0], cards[1]), (cards[1], cards[2]));

        await links.SuggestAsync();

        Assert.Equal(2, links.Links.Count);
        Assert.Empty(h.Board.Connections);
        Assert.Empty((await h.ReloadConnectionsAsync(h.Board.ActiveBoard!.Id)));

        SuggestedLinkViewModel first = links.Links[0];
        await ((AsyncRelayCommand)first.KeepCommand).ExecuteAsync();
        await ((AsyncRelayCommand)first.KeepCommand).ExecuteAsync(); // a double click

        ConnectionViewModel kept = Assert.Single(h.Board.Connections);
        Assert.Equal((cards[0].Id, cards[1].Id), (kept.Source.Id, kept.Target.Id));
        Assert.Single(await h.ReloadConnectionsAsync(h.Board.ActiveBoard!.Id));
        Assert.Single(links.Links);

        await h.Board.UndoAsync();
        Assert.Empty(h.Board.Connections);
        Assert.Empty(await h.ReloadConnectionsAsync(h.Board.ActiveBoard!.Id));
    }

    [Fact]
    public void TheDotsAndButtons_AreDrawnOverTheCards()
    {
        string canvas = File.ReadAllText(RepoPaths.File("src/Maswadda.App/Controls/SpatialCanvasControl.xaml"));

        int cards = canvas.IndexOf("<ItemsControl ItemsSource=\"{Binding CardsView}\"", StringComparison.Ordinal);
        Assert.True(cards > 0);
        Assert.True(canvas.IndexOf("StrokeDashArray=\"0.1,3\"", StringComparison.Ordinal) > cards);
        Assert.True(canvas.IndexOf("Keep this link", StringComparison.Ordinal) > cards);
        Assert.InRange(canvas.IndexOf("Command=\"{Binding KeepCommand}\"", StringComparison.Ordinal), 0, cards); // the line itself: a click on a card stays the card's
    }

    [Fact]
    public async Task ConnectedAndDismissedPairs_AreNotSuggested_AndTheNumberIsLimited()
    {
        (PadWorkspaceHarness h, FakeRelatedCards port, List<CanvasItemViewModel> cards) = await OpenPadAsync(7);
        await using PadWorkspaceHarness _ = h;
        LinkSuggestionsViewModel links = h.Board.LinkSuggestions!;
        await h.Board.ConnectCardsAsync(cards[1], cards[0]);
        port.Pairs = Pairs([.. Enumerable.Range(0, 7).SelectMany(i => Enumerable.Range(i + 1, 6 - i).Select(j => (cards[i], cards[j])))]);

        await links.SuggestAsync();

        Assert.Equal(LinkSuggestionsViewModel.MaxLinks, links.Links.Count);
        Assert.DoesNotContain(links.Links, l => l.Line.Source == cards[0] && l.Line.Target == cards[1]);

        SuggestedLinkViewModel dismissed = links.Links[0];
        dismissed.DismissCommand.Execute(null);
        Assert.Equal(LinkSuggestionsViewModel.MaxLinks - 1, links.Links.Count);
        await links.SuggestAsync();
        Assert.DoesNotContain(links.Links, l => l.Line.Source == dismissed.Line.Source && l.Line.Target == dismissed.Line.Target);

        links.DismissAllCommand.Execute(null);
        Assert.Empty(links.Links);
        Assert.Null(links.Message);
        Assert.Single(h.Board.Connections);
    }

    [Fact]
    public async Task Suggestions_GoAway_WithACardAConnectionEscapeOrThePad()
    {
        (PadWorkspaceHarness h, FakeRelatedCards port, List<CanvasItemViewModel> cards) = await OpenPadAsync(4);
        await using PadWorkspaceHarness _ = h;
        LinkSuggestionsViewModel links = h.Board.LinkSuggestions!;
        port.Pairs = Pairs((cards[0], cards[1]), (cards[1], cards[2]), (cards[2], cards[3]));
        h.Main.SuggestLinksCommand!.Execute(null);
        Assert.Equal(3, links.Links.Count);

        await h.Board.ConnectCardsAsync(cards[3], cards[2]);
        Assert.Equal(2, links.Links.Count);
        h.Board.SelectByIds([cards[0].Id]);
        await ((AsyncRelayCommand)h.Board.DeleteSelectedCommand).ExecuteAsync();
        Assert.Single(links.Links);

        h.Main.HandleEscape();
        Assert.Empty(links.Links);

        await links.SuggestAsync();
        Assert.Single(links.Links);
        await h.Main.OpenPadAsync(h.Main.Boards.Single(b => b.Title == "Other").Id);
        Assert.Empty(links.Links);
        Assert.Null(links.Message);
    }

    [Fact]
    public async Task WithoutSuggestions_TheBarSaysWhy()
    {
        (PadWorkspaceHarness h, FakeRelatedCards port, List<CanvasItemViewModel> _) = await OpenPadAsync(2);
        await using PadWorkspaceHarness __ = h;
        LinkSuggestionsViewModel links = h.Board.LinkSuggestions!;

        await links.SuggestAsync();
        Assert.Contains("close enough", links.Message);
        Assert.Equal("Close", links.DismissLabel);

        port.Pairs = new RelatedPairsResult([], RelatedCardsState.Unavailable, "Related cards needs a model.");
        await links.SuggestAsync();
        Assert.Contains("needs a model", links.Message);
    }
}
