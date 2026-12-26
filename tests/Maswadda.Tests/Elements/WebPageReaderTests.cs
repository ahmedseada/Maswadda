using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>A page's HTML becomes text in order, by plain rules.</summary>
public sealed class WebPageReaderTests
{
    private static readonly Uri Page = new("https://town.test/rivers/old");

    [Fact]
    public void AnArticle_KeepsItsOrderAndShape_WithoutTheSiteAroundIt()
    {
        string text = Read(LinkSite.Article);

        string[] inOrder =
        [
            "# Rivers \\& cities", "Every old town stands at a **river**", "[bridges](<https://town.test/bridges?a=1&b=2>)", "*later*",
            "![A bridge](<https://town.test/picture.png>)", "The old bridge", "## What a river gives", "- Water", "- to drink", "- A road", "3. Third", "4. Fourth", "> No river, no town."
        ];
        int at = 0;
        foreach (string part in inOrder)
        {
            int found = text.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(found >= 0, $"\"{part}\" is missing or out of order in:\n{text}");
            at = found;
        }

        foreach (string junk in new[] { "Home", "Shop", "hidden words", "Accept cookies", "Copyright", "document.write" })
        {
            Assert.DoesNotContain(junk, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Tables_KeepTheirCells_AndCodeItsLines()
    {
        string text = Read(LinkSite.Tables);

        Assert.Contains("| Name | Value | Unit |", text, StringComparison.Ordinal);
        Assert.Contains("| Train | 300 | km/h |", text, StringComparison.Ordinal);
        Assert.Contains("|  | 83 | m/s |", text, StringComparison.Ordinal);
        Assert.Contains("a \\| b", text, StringComparison.Ordinal);
        Assert.Contains("```csharp\nvar x = 1;\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("if (x < 2)", text, StringComparison.Ordinal);
        Assert.Contains("`List<int>`", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACellAcrossTheWholeTable_IsAHeadingBetweenItsParts()
    {
        string text = Read("<main><table><tr><th colspan='2'>Nile</th></tr><tr><td>Length</td><td>7,088 km</td></tr></table><p>Text of the page.</p></main>");

        Assert.StartsWith("**Nile**", text, StringComparison.Ordinal);
        Assert.Contains("| Length | 7,088 km |", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Arabic_StaysAsWritten()
    {
        string text = Read(LinkSite.Arabic);

        Assert.StartsWith("# دليل القهوة", text, StringComparison.Ordinal);
        Assert.Contains("**الهيل**", text, StringComparison.Ordinal);
        Assert.Contains("- قهوة خفيفة", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FootnoteMarks_AndWhatStandsBeforeTheTitle_AreLeftOut()
    {
        string text = Read("<main><p><a href='/edit'>Edit</a></p><h1>Nile</h1><p>A long river.<sup id='r1' class='mw-ref reference'><a href='#n1'>[1]</a></sup></p></main>");

        Assert.Equal("# Nile\n\nA long river.", text.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("<main><p><a href='javascript:alert(1)'>press</a></p></main>")]
    [InlineData("<main><p><a href='data:text/html,x'>press</a></p></main>")]
    [InlineData("<main><p><a href='file:///c:/x'>press</a></p></main>")]
    public void OnlyWebAddresses_BecomeLinks(string html)
    {
        string text = Read(html);

        Assert.Contains("press", text, StringComparison.Ordinal);
        Assert.DoesNotContain("](", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<")]
    [InlineData("<main><p>one<table><tr><td>two</main></p>")]
    [InlineData("<!-- never closed <p>one")]
    [InlineData("<a href='http://[bad'>x</a><img src='::'>")]
    [InlineData("<script>if (a < b) { '</p>' }")]
    public void BrokenPages_NeverThrow(string html) => Assert.NotNull(Read(html));

    [Fact]
    public async Task ADeepOrHugePage_IsReadInTime()
    {
        string deep = string.Concat(Enumerable.Repeat("<div>", 50_000)) + "deep";
        string huge = "<main>" + string.Concat(Enumerable.Repeat("<p>Some words of a long page.</p>", 60_000)) + "</main>";

        string text = await Task.Run(() => Read(deep) + Read(huge)).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.InRange(text.Length, 1_000, WebPageReader.MaxCharacters * 5 / 4);
    }

    private static string Read(string html) => WebPageReader.ToMarkdown(html, Page);
}
