using Maswadda.Application.Reading;
using Maswadda.Application.Voice;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.Voice;

[Trait("Category", "Voice")]
public sealed class ReadingOrderTests
{
    private static readonly Guid Board = Guid.NewGuid();

    private static ReadingOrderItem Item(Guid id, double x, double y, double w = 200, double h = 120, CanvasItemType type = CanvasItemType.Text) =>
        new(id, type, new CanvasRect(x, y, w, h));

    [Fact]
    public void Spatial_LeftToRight_ReadsRowsTopToBottomThenLeftToRight()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        // Row 1: c (x=400, slightly lower top), a (x=0); row 2: d (x=300), b (x=0)
        var items = new[] { Item(c, 400, 20), Item(b, 0, 300), Item(a, 0, 0), Item(d, 300, 310) };

        IReadOnlyList<ReadingOrderEntry> order = ReadingOrder.Compute(items);

        Assert.Equal([a, c, b, d], order.Select(o => o.Id));
        Assert.All(order, o => Assert.Equal(ReadingOrderSource.Spatial, o.Source));
        Assert.Equal([0, 1, 2, 3], order.Select(o => o.Index));
    }

    [Fact]
    public void Spatial_RightToLeft_ReadsEachRowFromTheRight()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        var items = new[] { Item(a, 0, 0), Item(c, 400, 20), Item(b, 0, 300), Item(d, 300, 310) };

        IReadOnlyList<ReadingOrderEntry> order = ReadingOrder.Compute(items, new ReadingOrderOptions(RightToLeft: true));

        Assert.Equal([c, a, d, b], order.Select(o => o.Id));
    }

    [Fact]
    public void TallCardOnTheLeft_ReadsItThenTheStackBesideIt()
    {
        Guid tall = Guid.NewGuid(), top = Guid.NewGuid(), bottom = Guid.NewGuid();
        var items = new[] { Item(bottom, 300, 320, h: 150), Item(top, 300, 0, h: 150), Item(tall, 0, 0, h: 600) };

        Assert.Equal([tall, top, bottom], ReadingOrder.Compute(items).Select(o => o.Id));
    }

    [Fact]
    public void Frames_AreReadFirstClass_WithTheirCardsNestedInSpatialOrder()
    {
        Guid frame = Guid.NewGuid(), inner1 = Guid.NewGuid(), inner2 = Guid.NewGuid(), outside = Guid.NewGuid(), nested = Guid.NewGuid(), nestedCard = Guid.NewGuid();
        var items = new[]
        {
            Item(outside, 0, 0),                                   // top-level card above the frame
            Item(frame, 0, 200, 900, 700, CanvasItemType.Frame),   // frame
            Item(inner2, 400, 260),                                // in frame, right
            Item(inner1, 40, 270),                                 // in frame, left
            Item(nested, 40, 500, 500, 350, CanvasItemType.Frame), // nested frame
            Item(nestedCard, 80, 560, 150, 100)                    // in nested frame
        };

        IReadOnlyList<ReadingOrderEntry> order = ReadingOrder.Compute(items);

        Assert.Equal([outside, frame, inner1, inner2, nested, nestedCard], order.Select(o => o.Id));
        Assert.Equal(0, order.Single(o => o.Id == frame).Depth);
        Assert.Equal(1, order.Single(o => o.Id == inner1).Depth);
        Assert.Equal(frame, order.Single(o => o.Id == inner1).ParentId);
        Assert.Equal(ReadingOrderSource.Frame, order.Single(o => o.Id == inner2).Source);
        Assert.Equal(2, order.Single(o => o.Id == nestedCard).Depth);
        Assert.Equal(nested, order.Single(o => o.Id == nestedCard).ParentId);
    }

    [Fact]
    public void TableOfContents_WinsOverGeometry_AndUnlistedCardsFollowSpatially()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), loose = Guid.NewGuid();
        var items = new[] { Item(a, 0, 0), Item(b, 300, 0), Item(c, 600, 0), Item(loose, 0, 400) };
        var toc = new[] { new ReadingOrderTocNode(c, [ReadingOrderTocNode.Leaf(a)]), ReadingOrderTocNode.Leaf(b) };

        IReadOnlyList<ReadingOrderEntry> order = ReadingOrder.Compute(items, new ReadingOrderOptions(TableOfContents: toc));

        Assert.Equal([c, a, b, loose], order.Select(o => o.Id));
        Assert.Equal(1, order[1].Depth);
        Assert.Equal(c, order[1].ParentId);
        Assert.Equal(ReadingOrderSource.TableOfContents, order[0].Source);
        Assert.Equal(ReadingOrderSource.Spatial, order[3].Source);
    }

    [Fact]
    public void SecretCards_AreAlwaysLeftOut_UnlessAskedFor()
    {
        Guid note = Guid.NewGuid(), secret = Guid.NewGuid();
        var items = new[] { Item(note, 0, 0), Item(secret, 300, 0, type: CanvasItemType.Secret) };

        Assert.Equal([note], ReadingOrder.Compute(items).Select(o => o.Id));
        Assert.Equal(2, ReadingOrder.Compute(items, new ReadingOrderOptions(IncludeSecret: true)).Count);
    }

    [Fact]
    public void DetectRightToLeft_FollowsTheMajorityScript()
    {
        Assert.True(ReadingOrder.DetectRightToLeft(["مرحبا بكم في الاجتماع", "خطة العمل", "ok"]));
        Assert.False(ReadingOrder.DetectRightToLeft(["Meeting notes", "Action plan for the week", "مرحبا"]));
    }

    [Fact]
    public void TourPlanner_SkipsSecretAndChosenGroups_AndDetectsVoicePerCard()
    {
        var cards = new[]
        {
            new CardContent(Guid.NewGuid(), Board, CanvasItemType.Text, "Intro", "Welcome to the project review.", new CanvasRect(0, 0, 200, 100)),
            new CardContent(Guid.NewGuid(), Board, CanvasItemType.Text, "مقدمة", "مرحبا بكم في مراجعة المشروع.", new CanvasRect(300, 0, 200, 100)),
            new CardContent(Guid.NewGuid(), Board, CanvasItemType.Secret, "API key", "sk-123", new CanvasRect(600, 0, 200, 100)),
            new CardContent(Guid.NewGuid(), Board, CanvasItemType.Image, "Diagram", null, new CanvasRect(0, 300, 200, 100)),
            new CardContent(Guid.NewGuid(), Board, CanvasItemType.Code, "Parser", "public class Parser { public void Run() {} }", new CanvasRect(300, 300, 200, 100), "csharp")
        };

        TourPlan all = TourPlanner.Build(cards, new TourOptions(RightToLeft: false));
        Assert.Equal(4, all.Stops.Count);
        Assert.DoesNotContain(all.Stops, s => s.Type == CanvasItemType.Secret);
        Assert.Equal(SpokenLanguage.English, all.Stops[0].Language);
        Assert.Equal(SpokenLanguage.Arabic, all.Stops[1].Language);
        Assert.Contains("Parser", all.Stops[3].SpokenText, StringComparison.Ordinal);
        Assert.DoesNotContain("{", all.Stops[3].SpokenText, StringComparison.Ordinal);

        TourPlan skipped = TourPlanner.Build(cards, new TourOptions(TourSkip.Media | TourSkip.Code, RightToLeft: false));
        Assert.Equal(2, skipped.Stops.Count);
        Assert.Equal(1, TourPlanner.IndexOf(skipped, cards[1].Id));
    }

    [Fact]
    public void TourPlanner_MarksLongCards_AndShortensThemWhenNoSummaryCanRun()
    {
        string longText = string.Join(' ', Enumerable.Repeat("This sentence explains one more detail of the design.", 20));
        var card = new CardContent(Guid.NewGuid(), Board, CanvasItemType.Text, "Design notes", longText, new CanvasRect(0, 0, 300, 400));

        TourStop stop = Assert.Single(TourPlanner.Build([card]).Stops);
        Assert.True(stop.IsLong);

        string shortened = TourPlanner.ShortenForSpeech(stop.SpokenText, stop.Language);
        Assert.True(shortened.Length < 340);
        Assert.EndsWith("And more.", shortened, StringComparison.Ordinal);
    }
}

[Trait("Category", "Voice")]
public sealed class CardSpeechTextTests
{
    private static readonly Guid Board = Guid.NewGuid();

    private static CardContent Card(CanvasItemType type, string title, string? text, string? language = null) =>
        new(Guid.NewGuid(), Board, type, title, text, new CanvasRect(0, 0, 200, 100), language);

    [Fact]
    public void Code_IsDescribed_NotReadSymbolBySymbol()
    {
        CardSpeech speech = CardSpeechText.Build(Card(CanvasItemType.Code, "Board loader",
            "public sealed class BoardLoader\n{\n    public async Task LoadBoardAsync(Guid id) { }\n}\n", "csharp"))!;

        Assert.StartsWith("Code: Board loader.", speech.Text, StringComparison.Ordinal);
        Assert.Contains("four lines of C sharp", speech.Text, StringComparison.Ordinal);
        Assert.Contains("board loader", speech.Text, StringComparison.Ordinal);
        Assert.Contains("load board async", speech.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("{", speech.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("(", speech.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Tasks_AreCountedAndRead_InTheCardsLanguage()
    {
        CardSpeech en = CardSpeechText.Build(Card(CanvasItemType.TaskList, "Launch", "[x] Write docs\n[ ] Ship build\n[ ] Tell the team"))!;
        Assert.Contains("one of three tasks done", en.Text, StringComparison.Ordinal);
        Assert.Contains("To do: Ship build. Tell the team.", en.Text, StringComparison.Ordinal);

        CardSpeech ar = CardSpeechText.Build(Card(CanvasItemType.TaskList, "الإطلاق", "[x] كتابة الوثائق\n[ ] نشر الإصدار"))!;
        Assert.Equal(SpokenLanguage.Arabic, ar.Language);
        Assert.Contains("أُنجزت واحد من اثنان مهام", ar.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Table_ReadsHeadersAndRows_FromD1JsonData()
    {
        string json = """{"hasHeaderRow":true,"cells":[["Country","Capital"],["France","Paris"],["Egypt","Cairo"]]}""";
        CardSpeech speech = CardSpeechText.Build(Card(CanvasItemType.Table, "Capitals", json))!;

        Assert.Contains("Table: Capitals. two rows and two columns.", speech.Text, StringComparison.Ordinal);
        Assert.Contains("France, Capital: Paris.", speech.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Secret_ProducesNothing()
    {
        Assert.Null(CardSpeechText.Build(Card(CanvasItemType.Secret, "Password", "hunter2")));
    }

    [Fact]
    public void Normalizer_SpellsNumbers_AndDropsMarkupAndUrls()
    {
        Assert.Equal("Meeting at ten thirty with twenty one people link", SpeechTextNormalizer.Normalize("Meeting at **10** 30 with 21 people https://x.io/a", "en"));
        Assert.Equal("واحد وعشرون", SpeechTextNormalizer.Normalize("٢١", "ar"));
        Assert.Equal("We ship on the twelfth of April, the twenty first and the fortieth", SpeechTextNormalizer.Normalize("We ship on the 12th of April, the 21st and the 40th", "en"));
        Assert.Equal("ألفان وخمسة", SpeechTextNormalizer.ArabicWords(2005));
        Assert.Equal("one thousand two hundred thirty four", SpeechTextNormalizer.EnglishWords(1234));
        Assert.Equal("one two three four five six seven", SpeechTextNormalizer.SpeakNumber("1234567", arabic: false));
    }
}
