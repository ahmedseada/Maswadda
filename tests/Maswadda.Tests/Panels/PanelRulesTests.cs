using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.Panels;

/// <summary>Where the cards of a panel lie, which card is in which panel, and what follows from a change, without a screen or a database.</summary>
public sealed class PanelRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Pad = Guid.NewGuid();

    [Theory]
    [InlineData(null, PanelArrange.Free, "{}")]
    [InlineData("", PanelArrange.Free, "{}")]
    [InlineData("{\"arrange\":\"columns\"}", PanelArrange.Columns, "{\"arrange\":\"columns\"}")]
    [InlineData("{\"arrange\":\"Grid\"}", PanelArrange.Grid, "{\"arrange\":\"grid\"}")]
    [InlineData("{\"arrange\":\"spiral\"}", PanelArrange.Free, "{}")]
    [InlineData("{\"arrange\":7}", PanelArrange.Free, "{}")]
    [InlineData("no json", PanelArrange.Free, "{}")]
    public void ItsTextIsOnlyHowItArranges(string? stored, PanelArrange arrange, string saved)
    {
        PanelElementCore core = PanelElementCore.Load(stored);
        Assert.Equal((arrange, saved, string.Empty), (core.Arrange, core.Save(), core.ToPlainText()));
    }

    [Theory]
    [InlineData(PanelArrange.Columns, false)]
    [InlineData(PanelArrange.Grid, false)]
    [InlineData(PanelArrange.Columns, true)]
    [InlineData(PanelArrange.Grid, true)]
    public void ArrangingTwice_ChangesNothingMore_AndNoCardLiesOnAnother(PanelArrange arrange, bool fromRight)
    {
        var random = new Random(7);
        for (int round = 0; round < 50; round++)
        {
            List<PanelSlot> cards = [.. Enumerable.Range(0, random.Next(1, 14)).Select(_ => Slot(random.Next(0, 900), random.Next(0, 700), random.Next(90, 420), random.Next(40, 380)))];
            var box = new CanvasRect(0, 0, random.Next(200, 1200), 300);
            (CanvasRect panel, IReadOnlyDictionary<Guid, CanvasRect> places) = PanelLayout.Settle(box, arrange, cards, fromRight, fits: true);
            Assert.All(places.Values, p => Assert.True(
                p.X >= panel.X + PanelLayout.Side - 0.01 && p.Y >= panel.Y + PanelLayout.Top - 0.01 && p.Right <= panel.Right - PanelLayout.Side + 0.01 && p.Bottom <= panel.Bottom - PanelLayout.Side + 0.01));
            CanvasRect[] all = [.. places.Values];
            for (int i = 0; i < all.Length; i++)
            {
                Assert.DoesNotContain(all[(i + 1)..], o => o.X < all[i].Right - 0.01 && all[i].X < o.Right - 0.01 && o.Y < all[i].Bottom - 0.01 && all[i].Y < o.Bottom - 0.01);
            }

            (CanvasRect again, IReadOnlyDictionary<Guid, CanvasRect> same) = PanelLayout.Settle(panel, arrange, [.. places.Select(p => new PanelSlot(p.Key, p.Value, p.Value, false))], fromRight);
            Assert.Equal(Rounded(panel), Rounded(again));
            Assert.All(places, p => Assert.Equal(Rounded(p.Value), Rounded(same[p.Key])));
        }

        static (double, double, double, double) Rounded(CanvasRect r) => (Math.Round(r.X, 3), Math.Round(r.Y, 3), Math.Round(r.Width, 3), Math.Round(r.Height, 3));
    }

    [Fact]
    public void Free_OnlyGrows_AndMovesNoCard()
    {
        PanelSlot a = Slot(30, 80, 200, 100), b = Slot(900, 700, 200, 100);
        (CanvasRect panel, IReadOnlyDictionary<Guid, CanvasRect> places) = PanelLayout.Settle(new CanvasRect(0, 0, 500, 300), PanelArrange.Free, [a, b]);
        Assert.Equal(new CanvasRect(0, 0, 1116, 816), panel);
        Assert.Equal((a.Now, b.Now), (places[a.Id], places[b.Id]));
        Assert.Equal(panel, PanelLayout.Settle(panel, PanelArrange.Free, [a]).Panel);
    }

    [Fact]
    public void InColumns_ADroppedCardGoesWhereItWasDropped()
    {
        List<PanelSlot> cards = [Slot(16, 52, 200, 100), Slot(16, 168, 200, 100), Slot(232, 52, 200, 100)];
        PanelSlot between = Slot(40, 120, 200, 100) with { IsDropped = true };
        IReadOnlyDictionary<Guid, CanvasRect> places = PanelLayout.Settle(new CanvasRect(0, 0, 700, 400), PanelArrange.Columns, [.. cards, between]).Cards;
        Assert.Equal([52, 168, 284, 52], new[] { cards[0], between, cards[1], cards[2] }.Select(c => places[c.Id].Y));

        // Right of the last column is a new one; the panel grows for it.
        PanelSlot right = Slot(500, 90, 300, 100) with { IsDropped = true };
        (CanvasRect panel, places) = PanelLayout.Settle(new CanvasRect(0, 0, 600, 400), PanelArrange.Columns, [.. cards, right]);
        Assert.Equal((448, 52, 764), (places[right.Id].X, places[right.Id].Y, panel.Width));
    }

    [Fact]
    public void InAGrid_ADroppedCardTakesTheCell_AndTheOthersMoveOn()
    {
        List<PanelSlot> cards = [Slot(16, 52, 200, 100), Slot(232, 52, 200, 80), Slot(16, 168, 200, 100)];
        PanelSlot second = Slot(220, 60, 180, 100) with { IsDropped = true };
        IReadOnlyDictionary<Guid, CanvasRect> places = PanelLayout.Settle(new CanvasRect(0, 0, 448, 400), PanelArrange.Grid, [.. cards, second]).Cards;
        Assert.Equal([(16, 52), (232, 52), (16, 168), (232, 168)], new[] { cards[0], second, cards[1], cards[2] }.Select(c => (places[c.Id].X, places[c.Id].Y)));
    }

    [Fact]
    public void FromTheRight_TheFirstCardLiesOnTheRight()
    {
        PanelSlot first = Slot(16, 52, 200, 100), second = Slot(16, 200, 200, 100);
        var box = new CanvasRect(0, 0, 448, 400);
        IReadOnlyDictionary<Guid, CanvasRect> places = PanelLayout.Settle(box, PanelArrange.Grid, [first, second], fromRight: true).Cards;
        Assert.Equal((232, 16), (places[first.Id].X, places[second.Id].X));
    }

    [Fact]
    public void AMovedPanel_TakesItsCardsAlong_AlsoThoseNobodyNamed()
    {
        CanvasItem panel = Panel(0, 0, 400, 300), a = Card(20, 60, panel), b = Card(20, 180, panel), loose = Card(600, 0);
        CanvasChangeSet change = Follow([panel, a, b, loose], isDecided: true, Moved(panel, 1000, 500), Moved(a, 1020, 560));
        Assert.Equal((1020, 560, 1020, 680), (At(change, a).X, At(change, a).Y, At(change, b).X, At(change, b).Y));
        Assert.DoesNotContain(change.ItemsAfter, i => i.Id == loose.Id);
        Assert.Equal(new CanvasRect(20, 180, 180, 80), change.ItemsBefore.Single(i => i.Id == b.Id).Bounds);
    }

    [Fact]
    public void ACardThatSomethingElseMoved_LandsInThePanelItLiesOn_ButNotInAFoldedOne()
    {
        CanvasItem panel = Panel(0, 0, 400, 300), loose = Card(600, 0);
        Assert.Equal(panel.Id, PanelRules.PanelOf(At2(Follow([panel, loose], isDecided: false, Moved(loose, 50, 100)), loose)));
        Assert.Null(PanelRules.PanelOf(At2(Follow([panel, loose], isDecided: true, Moved(loose, 50, 100)), loose)));
        CanvasItem inside = Card(50, 100, panel);
        Assert.Null(PanelRules.PanelOf(At2(Follow([panel, inside], isDecided: false, Moved(inside, 900, 100)), inside)));
        panel.SetCollapsed(true, Now);
        Assert.Null(PanelRules.PanelOf(At2(Follow([panel, loose], isDecided: false, Moved(loose, 50, 100)), loose)));
    }

    [Fact]
    public void APanelIsNeverInAnother_AndACopyWithoutItsPanelIsLoose()
    {
        CanvasItem panel = Panel(0, 0, 900, 600), other = Panel(2000, 0, 200, 100);
        CanvasItem moved = Moved(other, 100, 100);
        PanelRules.Put(moved, panel.Id, Now);
        Assert.Null(PanelRules.PanelOf(At2(Follow([panel, other], isDecided: true, moved), other).Metadata));

        CanvasItem copy = Card(3000, 0);
        PanelRules.Put(copy, Guid.NewGuid(), Now);
        Assert.Null(PanelRules.PanelOf(At2(Follow([panel], isDecided: true, copy), copy)));
    }

    [Fact]
    public void ADeletedMember_AndADeletedPanel_LeaveNothingBroken()
    {
        CanvasItem panel = Panel(0, 0, 400, 300, PanelArrange.Columns), a = Card(16, 52, panel), b = Card(16, 148, panel);
        CanvasChangeSet without = PanelRules.Follow([panel, a, b], Pad, new CanvasChangeSet("x", [a], [], [], []), isDecided: false, Now);
        Assert.Equal(52, At(without, b).Y); // closes the gap
        CanvasChangeSet gone = PanelRules.Follow([panel, a, b], Pad, new CanvasChangeSet("x", [panel], [], [], []), isDecided: false, Now);
        Assert.Empty(gone.ItemsAfter); // its cards stay where they are
        Assert.Empty(PanelRules.CardsIn([a, b], Guid.NewGuid()));
    }

    [Fact]
    public void AChangeWithoutPanels_IsGivenBackAsItCame()
    {
        CanvasItem a = Card(0, 0), b = Card(300, 0);
        CanvasItem moved = Moved(a, 50, 50);
        var change = new CanvasChangeSet("x", [a], [moved], [], []);
        Assert.Same(change, PanelRules.Follow([a, b], Pad, change, isDecided: false, Now));
    }

    private static CanvasChangeSet Follow(IReadOnlyList<CanvasItem> pad, bool isDecided, params CanvasItem[] after) =>
        PanelRules.Follow(pad, Pad, new CanvasChangeSet("x", [.. pad.Where(i => after.Any(a => a.Id == i.Id))], after, [], []), isDecided, Now);

    private static CanvasRect At(CanvasChangeSet change, CanvasItem card) => At2(change, card).Bounds;

    private static CanvasItem At2(CanvasChangeSet change, CanvasItem card) => change.ItemsAfter.Single(i => i.Id == card.Id);

    private static CanvasItem Moved(CanvasItem card, double x, double y)
    {
        CanvasItem copy = CanvasItemCopy.Clone(card);
        copy.MoveTo(x, y, Now);
        return copy;
    }

    private static PanelSlot Slot(double x, double y, double width, double height) =>
        new(Guid.NewGuid(), new CanvasRect(x, y, width, height), new CanvasRect(x, y, width, height), false);

    private static CanvasItem Panel(double x, double y, double width, double height, PanelArrange arrange = PanelArrange.Free) =>
        CanvasItem.Create(Pad, CanvasItemType.Panel, "Panel", new CanvasRect(x, y, width, height), StorageMode.Inline, Now, new PanelElementCore(new PanelElementData { Arrange = arrange }).Save());

    private static CanvasItem Card(double x, double y, CanvasItem? panel = null)
    {
        CanvasItem card = CanvasItem.Create(Pad, CanvasItemType.Text, "Card", new CanvasRect(x, y, 180, 80), StorageMode.Inline, Now, "text");
        PanelRules.Put(card, panel?.Id, Now);
        return card;
    }
}
