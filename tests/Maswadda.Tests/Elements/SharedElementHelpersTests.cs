using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class SharedElementHelpersTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData("Plan", "## Plan\n\n")]
    [InlineData("  Two\nlines  ", "## Two lines\n\n")]
    public void Heading_UsesLevelTwoAndCollapsesWhitespace(string? title, string expected) =>
        Assert.Equal(expected, MarkdownBlocks.Heading(title));

    [Fact]
    public void Fence_IsLongerThanAnyBacktickRunInside()
    {
        string fenced = MarkdownBlocks.Fence("a ``` b\r\n", "mermaid");
        Assert.Equal("````mermaid\na ``` b\n````", fenced);
    }

    [Fact]
    public void InlineCode_SurvivesBackticksAndKeepsSpaces()
    {
        Assert.Equal("`a  b`", MarkdownBlocks.InlineCode("a  b"));
        Assert.Equal("``a`b``", MarkdownBlocks.InlineCode("a`b"));
        Assert.Equal("`` `x ``", MarkdownBlocks.InlineCode("`x"));
    }

    [Fact]
    public void EscapeInline_EscapesFormattingCharacters() =>
        Assert.Equal(@"a\*b\_c\|d\#", MarkdownBlocks.EscapeInline("a*b_c|d#"));

    [Fact]
    public void TaskItem_RendersCheckbox()
    {
        Assert.Equal("- [ ] Call Sam", MarkdownBlocks.TaskItem("Call Sam", false));
        Assert.Equal("- [x] Call Sam", MarkdownBlocks.TaskItem("Call\nSam", true));
    }

    [Fact]
    public void Table_EscapesPipesAndLineBreaksAndPadsRaggedRows()
    {
        string table = MarkdownBlocks.Table(["Name", "Note"], [["a|b", "line1\nline2"], ["only"]]);
        Assert.Equal(
            "| Name | Note |\n| --- | --- |\n| a\\|b | line1<br>line2 |\n| only |  |",
            table);
    }

    [Fact]
    public void Table_WithoutHeadersUsesColumnLetters()
    {
        string table = MarkdownBlocks.Table([], [["1", "2"]]);
        Assert.StartsWith("| A | B |\n| --- | --- |", table, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void ColumnLetter_MatchesSpreadsheetNames(int index, string expected) =>
        Assert.Equal(expected, MarkdownBlocks.ColumnLetter(index));

    [Theory]
    [InlineData("abc", 2, 1, 3)]
    [InlineData("ab\ncd", 3, 2, 1)]
    [InlineData("ab\r\ncd", 5, 2, 2)]
    [InlineData("ab\rcd", 3, 2, 1)]
    public void Diagnostic_AtOffset_ComputesLineAndColumn(string source, int offset, int line, int column)
    {
        ElementDiagnostic d = ElementDiagnostic.AtOffset(source, offset, "x");
        Assert.Equal(line, d.Line);
        Assert.Equal(column, d.Column);
        Assert.True(d.IsError);
        Assert.Equal($"Line {line}, column {column}: x", d.ToString());
    }

    [Fact]
    public void ElementCoreBase_LoadsEmptyOrBrokenContentWithoutThrowing()
    {
        Assert.True(InkElementCore.Load("{ not json").IsEmpty);
        Assert.Equal(MermaidElementCore.DefaultSource, MermaidElementCore.Load(null).Source);
        Assert.Equal(MermaidElementCore.DefaultSource, MermaidElementCore.Load("  ").Source);

        // Broken JSON falls through to the legacy path, so text is never silently lost.
        Assert.Equal("{a \\over b", LatexElementCore.Load("{a \\over b").Source);
    }
}
