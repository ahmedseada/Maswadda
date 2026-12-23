using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Elements.Conversion;

[Trait("Category", "Conversion")]
public sealed class ElementContentRoundTripTests
{
    public static TheoryData<CanvasItemType> ConvertibleTypes()
    {
        var data = new TheoryData<CanvasItemType>();
        foreach (CanvasItem card in new ConversionTestKit().Samples())
        {
            if (card.ItemType is not (CanvasItemType.Secret or CanvasItemType.Ink or CanvasItemType.Image))
            {
                data.Add(card.ItemType);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ConvertibleTypes))]
    public void EveryType_RoundTripsThroughElementContent_WithoutLoss(CanvasItemType type)
    {
        var kit = new ConversionTestKit();
        CanvasItem card = kit.Samples().Single(c => c.ItemType == type);
        IElementContentAdapter adapter = kit.Adapter(type);

        ElementContent first = adapter.ToContent(card, kit.Context);
        Assert.False(first.IsEmpty, $"{type} sample produced no content");
        ContentImportResult back = adapter.FromContent(first, kit.Context);
        Assert.True(back.IsAccepted, back.Rejection);
        Assert.Empty(back.Losses);

        CanvasItem rebuilt = CanvasItem.Create(kit.BoardId, type, card.Title, card.Bounds, StorageMode.Inline, kit.Clock.UtcNow,
            textContent: back.Data!.TextContent, codeLanguage: back.Data.CodeLanguage ?? card.CodeLanguage, bulletMarkerStyle: back.Data.BulletMarkerStyle ?? card.BulletMarkerStyle);
        ElementContent second = adapter.ToContent(rebuilt, kit.Context);
        Assert.Equal(first.Describe(), second.Describe());
        Assert.Equal(first, second);
    }

    [Fact]
    public void Secret_ContentIsSensitive_AndCarriesNoValue()
    {
        var kit = new ConversionTestKit();
        CanvasItem secret = kit.Samples().Single(c => c.ItemType == CanvasItemType.Secret);
        ElementContent content = kit.Adapter(CanvasItemType.Secret).ToContent(secret, kit.Context);
        Assert.True(content.IsSensitive);
        Assert.Empty(content.Blocks);
        Assert.Equal("<sensitive>", content.Describe());
        Assert.DoesNotContain("hunter2", ContentTextWriter.WritePlain(content), StringComparison.Ordinal);
    }

    [Fact]
    public void MediaAndInk_AreNeitherSourcesNorTargets()
    {
        var kit = new ConversionTestKit();
        foreach (CanvasItemType type in new[] { CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf, CanvasItemType.File, CanvasItemType.Ink, CanvasItemType.BoardPortal })
        {
            IElementContentAdapter adapter = kit.Adapter(type);
            Assert.NotNull(adapter.SourceBlockReason);
            Assert.NotNull(adapter.TargetBlockReason);
            Assert.False(adapter.FromContent(new ElementContent([new ParagraphBlock("hello")]), kit.Context).IsAccepted);
        }
    }

    [Fact]
    public void Parser_And_Writer_AgreeOnLightMarkdown()
    {
        const string text = "# Plan\n\nIntro line\nsecond line\n\n- a\n  - b\n1. [x] done\n\n| Key | Value |\n| --- | --- |\n| x | 1 |\n\n```json\n{\"a\": 1}\n```\n\n[Docs](https://example.com/docs)";
        ElementContent parsed = ContentTextParser.Parse(text);
        Assert.Equal(
            "H1 Plan\nP Intro line⏎second line\nL0 a\nL1 b\nL0[x]#Numbered done\nTH Key ¦ Value\nTR x ¦ 1\nC(json) {\"a\": 1}\nA https://example.com/docs \"Docs\"",
            parsed.Describe());
        ElementContent reparsed = ContentTextParser.Parse(ContentTextWriter.Write(parsed));
        Assert.Equal(parsed, reparsed);
    }

    [Fact]
    public void Parser_ReadsIndentationOnlyOutlines_AsLevels()
    {
        ElementContent parsed = ContentTextParser.Parse("Groceries\n  milk\n  eggs\nWork\n\tfix bug");
        Assert.Equal("L0 Groceries\nL1 milk\nL1 eggs\nL0 Work\nL1 fix bug", parsed.Describe());
    }

    [Fact]
    public void HeaderlessTables_SurviveTheMarkdownRoundTrip()
    {
        var content = new ElementContent([new TableRowBlock(["a", "1"]), new TableRowBlock(["b", "2"])]);
        Assert.Equal(content, ContentTextParser.Parse(ContentTextWriter.Write(content)));
    }

    [Theory]
    [InlineData("{\"a\": 1, \"b\": [1, 2]}", "json")]
    [InlineData("using System;\npublic class A { private int _x; }", "csharp")]
    [InlineData("SELECT id, name FROM users WHERE id = 1 ORDER BY name", "sql")]
    [InlineData("def main():\n    print('hi')\n\nif __name__ == '__main__':\n    main()", "python")]
    [InlineData("flowchart TD\n  A --> B", "mermaid")]
    [InlineData("# Title\n\n- one\n- two", "markdown")]
    [InlineData("Just a sentence about selecting the best from a list in order by Friday.", "text")]
    public void LanguageDetector_IsConservative(string text, string expected) =>
        Assert.Equal(expected, CodeLanguageDetector.Detect(text));
}
