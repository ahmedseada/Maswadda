using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Shared;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class ElementSharedHelpersTests
{
    private sealed class Sample
    {
        public string Name { get; set; } = string.Empty;

        public int Count { get; set; }
    }

    [Fact]
    public void CanvasItemType_NewElementValuesAreStable()
    {
        Assert.Equal(38, (int)CanvasItemType.DataViewer);
        Assert.Equal(39, (int)CanvasItemType.TextDiff);
        Assert.Equal(40, (int)CanvasItemType.ColorPalette);
        Assert.Equal(41, (int)CanvasItemType.FlowShape);
        Assert.Equal(42, (int)CanvasItemType.DecisionMatrix);
        Assert.Equal(43, (int)CanvasItemType.Counter);
        Assert.Equal(44, (int)CanvasItemType.QrCode);
        Assert.Equal(45, (int)CanvasItemType.Contact);
        Assert.Equal(17, (int)CanvasItemType.EmbedBrowser);
    }

    [Fact]
    public void ElementJson_UsesCamelCaseWebDefaults()
    {
        string json = ElementJson.Serialize(new Sample { Name = "x", Count = 2 });

        Assert.Equal("{\"name\":\"x\",\"count\":2}", json);
        Assert.Equal(2, ElementJson.Deserialize<Sample>("{\"COUNT\":2}")!.Count);
        Assert.Null(ElementJson.Deserialize<Sample>("  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("[1, 2]")]
    [InlineData("{ broken")]
    [InlineData("{\"count\": \"many\"}")]
    public void ElementDataLoader_TryLoadRejectsMissingNonObjectAndCorruptText(string? text)
    {
        Assert.False(ElementDataLoader.TryLoad(text, out Sample? _));
        Assert.Equal("fallback", ElementDataLoader.LoadOrDefault(text, () => new Sample { Name = "fallback" }).Name);
    }

    [Fact]
    public void ElementDataLoader_TryLoadReadsObjects()
    {
        Assert.True(ElementDataLoader.TryLoad("  {\"name\":\"n\"}", out Sample? sample));
        Assert.Equal("n", sample.Name);
    }

    [Fact]
    public void ElementIds_EnsureUniqueKeepsValidIdsAndReplacesDuplicatesAndBlanks()
    {
        var items = new List<Sample> { new() { Name = "a" }, new() { Name = "a" }, new() { Name = "" }, new() { Name = " b " } };

        ElementIds.EnsureUnique(items, s => s.Name, (s, id) => s.Name = id);

        Assert.Equal("a", items[0].Name);
        Assert.NotEqual("a", items[1].Name);
        Assert.Equal(12, items[2].Name.Length);
        Assert.Equal("b", items[3].Name);
        Assert.Equal(4, items.Select(i => i.Name).Distinct().Count());
    }

    [Fact]
    public void ListReorder_MovesAndClamps()
    {
        var list = new List<int> { 1, 2, 3, 4 };

        Assert.True(ListReorder.Move(list, x => x == 4, 0));
        Assert.True(ListReorder.Move(list, x => x == 1, 99));
        Assert.False(ListReorder.Move(list, x => x == 9, 0));
        Assert.Equal([4, 2, 3, 1], list);
    }

    [Theory]
    [InlineData(12.0, "12")]
    [InlineData(1.50, "1.5")]
    [InlineData(1.125, "1.13")]
    [InlineData(-0.001, "0")]
    public void InvariantNumber_FormatTrimsZeros(double value, string expected)
    {
        Assert.Equal(expected, InvariantNumber.Format(value));
        Assert.Equal(expected, InvariantNumber.Format((decimal)value));
    }

    [Theory]
    [InlineData("3.5", 3.5)]
    [InlineData("3,5", 3.5)]
    [InlineData(" -2 ", -2)]
    public void InvariantNumber_TryParseAcceptsDotOrComma(string text, double expected)
    {
        Assert.True(InvariantNumber.TryParse(text, out decimal value));
        Assert.Equal((decimal)expected, value);
    }

    [Fact]
    public void MarkdownText_HeadingEscapingAndDocument()
    {
        Assert.Equal("## My title\n\n", MarkdownText.Heading(" My\ntitle "));
        Assert.Equal(string.Empty, MarkdownText.Heading("  "));
        Assert.Equal("\\*bold\\* \\_x\\_ \\[a\\](b) \\`c\\` \\<tag>", MarkdownText.Escape("*bold* _x_ [a](b) `c` <tag>"));
        Assert.Equal("\\# not heading\n\\- not list\n  \\> not quote", MarkdownText.Escape("# not heading\n- not list\n  > not quote"));
        Assert.Equal("-5 and #1", MarkdownText.EscapeInline("-5 and #1"));
        Assert.Equal("## T\n\nbody", MarkdownText.Document("T", "body\n\n"));
    }

    [Fact]
    public void MarkdownText_CellEscapesPipesAndLineBreaks()
    {
        Assert.Equal("a \\| b<br>c", MarkdownText.Cell("a | b\r\nc"));
        Assert.Equal("-3", MarkdownText.Cell("-3"));
    }

    [Fact]
    public void MarkdownText_FencedCodeUsesLongerFenceThanContent()
    {
        Assert.Equal("```json\n{}\n```", MarkdownText.FencedCode("{}\r\n", "json"));
        Assert.Equal("````\nuse ``` here\n````", MarkdownText.FencedCode("use ``` here"));
    }

    [Fact]
    public void MarkdownText_LinkAndTable()
    {
        Assert.Equal("[a \\[b\\]](https://x.y)", MarkdownText.Link("a [b]", "https://x.y"));
        Assert.Equal("[https://x.y/a b](<https://x.y/a%20b>)", MarkdownText.Link(null, "https://x.y/a b"));
        Assert.Equal(
            "| A | B |\n| :--- | ---: |\n| 1 |  |",
            MarkdownText.Table(["A", "B"], [["1"]], [MarkdownAlign.Left, MarkdownAlign.Right]));
        Assert.Equal("> one\n>\n> two", MarkdownText.Blockquote("one\n\ntwo"));
    }

    [Fact]
    public void HttpUrl_AcceptsOnlyHttpAndHttps()
    {
        Assert.True(HttpUrl.TryParse("example.com", assumeHttps: true, out Uri? uri));
        Assert.Equal("https://example.com/", uri.AbsoluteUri);
        Assert.False(HttpUrl.TryParse("example.com", assumeHttps: false, out _));
        Assert.False(HttpUrl.TryParse("ftp://example.com", assumeHttps: true, out _));
        Assert.True(HttpUrl.TryParse("http://localhost:8080/x", assumeHttps: false, out _));
    }

    [Fact]
    public void SafeFileName_ReplacesInvalidCharactersAndFallsBack()
    {
        Assert.Equal("a_b_c.png", SafeFileName.Create("a/b:c", "x", "png"));
        Assert.Equal("x.vcf", SafeFileName.Create("  ", "x", ".vcf"));
        Assert.Equal("x.vcf", SafeFileName.Create("...", "x", ".vcf"));
        Assert.Equal(84, SafeFileName.Create(new string('a', 200), "x", ".png").Length);
    }
}
