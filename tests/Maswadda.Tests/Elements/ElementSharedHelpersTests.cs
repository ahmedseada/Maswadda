using Maswadda.Application.Elements;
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
    public void MarkdownExtras_LinkBlockquoteAndEscapeBlock()
    {
        Assert.Equal("[a \\[b\\]](https://x.y)", MarkdownExtras.Link("a [b]", "https://x.y"));
        Assert.Equal("[https://x.y/a b](<https://x.y/a%20b>)", MarkdownExtras.Link(null, "https://x.y/a b"));
        Assert.Equal("> one\n>\n> two", MarkdownExtras.Blockquote("one\r\n\r\ntwo"));
        Assert.Equal("\\- not a list\n  \\+ nor this\n\\*bold\\* and -5", MarkdownExtras.EscapeBlock("- not a list\n  + nor this\n*bold* and -5"));
    }

    [Fact]
    public void ElementText_OneLineCollapsesLineBreaks()
    {
        Assert.Equal("My title", ElementText.OneLine(" My\r\n title "));
        Assert.Equal(string.Empty, ElementText.OneLine(null));
        Assert.Equal("fallback", ElementText.OneLineOr(" \n ", "fallback"));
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
