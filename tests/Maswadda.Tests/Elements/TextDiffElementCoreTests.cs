using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class TextDiffElementCoreTests
{
    [Fact]
    public void Compare_PairsChangedLinesAndCountsInsertionsAndDeletions()
    {
        TextDiffResult result = TextDiffEngine.Compare("a\nb\nc\nd", "a\nB\nc\ne\nf");

        Assert.Equal(new DiffStatistics(Unchanged: 2, Modified: 2, Deleted: 0, Inserted: 1), result.Statistics);
        Assert.Equal(5, result.SideBySide.Count);
        Assert.Equal(DiffChangeKind.Unchanged, result.SideBySide[0].Left.Kind);
        Assert.Equal((DiffChangeKind.Modified, "b", "B"), (result.SideBySide[1].Left.Kind, result.SideBySide[1].Left.Text, result.SideBySide[1].Right.Text));
        DiffRow inserted = result.SideBySide[4];
        Assert.Equal(DiffChangeKind.Empty, inserted.Left.Kind);
        Assert.Null(inserted.Left.LineNumber);
        Assert.Equal((DiffChangeKind.Inserted, 5, "f"), (inserted.Right.Kind, inserted.Right.LineNumber, inserted.Right.Text));
        Assert.Equal("+1 −0 ~2", result.Statistics.Summary);
    }

    [Fact]
    public void Compare_DeletedLinesHaveBlankRightCell()
    {
        TextDiffResult result = TextDiffEngine.Compare("keep\ndrop me\nend", "keep\nend");

        DiffRow row = Assert.Single(result.SideBySide, r => r.IsChange);
        Assert.Equal((DiffChangeKind.Deleted, 2), (row.Left.Kind, row.Left.LineNumber));
        Assert.Equal(DiffChangeKind.Empty, row.Right.Kind);
        Assert.Equal(1, result.Statistics.Deleted);
    }

    [Fact]
    public void Compare_ModifiedLineHasWordSegments()
    {
        TextDiffResult result = TextDiffEngine.Compare("The quick brown fox", "The quick red fox");

        DiffRow row = Assert.Single(result.SideBySide);
        Assert.Contains(row.Left.Segments, s => s.Kind == DiffChangeKind.Deleted && s.Text.Contains("brown", StringComparison.Ordinal));
        Assert.Contains(row.Right.Segments, s => s.Kind == DiffChangeKind.Inserted && s.Text.Contains("red", StringComparison.Ordinal));
        Assert.Equal("The quick brown fox", string.Concat(row.Left.Segments.Select(s => s.Text)));
        Assert.Equal("The quick red fox", string.Concat(row.Right.Segments.Select(s => s.Text)));
    }

    [Fact]
    public void Compare_InlineViewListsDeletionsBeforeInsertionsWithBothLineNumbers()
    {
        TextDiffResult result = TextDiffEngine.Compare("x\nold\ny", "x\nnew\ny");

        Assert.Equal(
            ["  x", "- old", "+ new", "  y"],
            result.Inline.Select(l => l.Prefix + l.Text));
        Assert.Equal((1, 1), (result.Inline[0].LeftLineNumber, result.Inline[0].RightLineNumber));
        Assert.Equal((int?)2, result.Inline[1].LeftLineNumber);
        Assert.Null(result.Inline[1].RightLineNumber);
        Assert.Equal((int?)2, result.Inline[2].RightLineNumber);
    }

    [Fact]
    public void Compare_IgnoreWhitespaceTreatsSpacingOnlyChangesAsEqualButShowsOriginalText()
    {
        const string left = "if (a == b)\n    return  x;";
        const string right = "if (a  ==  b)\n\treturn x;   ";

        Assert.False(TextDiffEngine.Compare(left, right).AreEqual);

        TextDiffResult ignoring = TextDiffEngine.Compare(left, right, ignoreWhitespace: true);
        Assert.True(ignoring.AreEqual);
        Assert.Equal("\treturn x;   ", ignoring.SideBySide[1].Right.Text);
    }

    [Fact]
    public void Compare_IgnoreCase()
    {
        Assert.True(TextDiffEngine.Compare("Hello World", "hello world", ignoreCase: true).AreEqual);
        Assert.False(TextDiffEngine.Compare("Hello World", "hello world").AreEqual);
    }

    [Fact]
    public void Compare_HandlesEmptySidesAndCrLf()
    {
        TextDiffResult fromEmpty = TextDiffEngine.Compare(string.Empty, "a\r\nb");
        Assert.Equal(2, fromEmpty.Statistics.Inserted);

        TextDiffResult same = TextDiffEngine.Compare("a\r\nb", "a\nb");
        Assert.True(same.AreEqual);

        TextDiffResult bothEmpty = TextDiffEngine.Compare(null, null);
        Assert.Empty(bothEmpty.SideBySide);
        Assert.Equal("No differences", bothEmpty.Statistics.Summary);
    }

    [Fact]
    public void Swap_ExchangesTextsAndLabels()
    {
        TextDiffElementCore core = TextDiffElementCore.FromTexts("Spec v1", "one", "Spec v2", "two\nthree");

        core.Swap();

        Assert.Equal(("two\nthree", "one"), (core.Left, core.Right));
        Assert.Equal(("Spec v2", "Spec v1"), (core.LeftLabel, core.RightLabel));
        Assert.Equal(1, core.Compute().Statistics.Deleted);
    }

    [Fact]
    public void Compute_IsRecalculatedWhenInputsOrOptionsChange()
    {
        var core = new TextDiffElementCore(new TextDiffElementData { Left = "a ", Right = "a" });
        Assert.False(core.Compute().AreEqual);

        core.IgnoreWhitespace = true;
        Assert.True(core.Compute().AreEqual);

        core.Right = "b";
        Assert.False(core.Compute().AreEqual);
    }

    [Fact]
    public void Serialization_RoundTripsAllSettings()
    {
        var core = new TextDiffElementCore(new TextDiffElementData
        {
            Left = "l",
            Right = "r",
            LeftLabel = "Before",
            RightLabel = "After",
            Mode = DiffViewMode.Inline,
            IgnoreWhitespace = true,
            IgnoreCase = true
        });

        TextDiffElementCore reloaded = TextDiffElementCore.Load(core.Save());

        Assert.Equal(("l", "r", "Before", "After"), (reloaded.Left, reloaded.Right, reloaded.LeftLabel, reloaded.RightLabel));
        Assert.Equal(DiffViewMode.Inline, reloaded.Mode);
        Assert.True(reloaded.IgnoreWhitespace);
        Assert.True(reloaded.IgnoreCase);
        Assert.Contains("\"mode\":\"Inline\"", core.Save(), StringComparison.Ordinal);
    }

    [Fact]
    public void Load_PlainTextBecomesLeftPaneAndEmptyGivesSample()
    {
        Assert.Equal("old note", TextDiffElementCore.Load("old note").Left);
        Assert.False(TextDiffElementCore.Load(null).Compute().AreEqual);
    }

    [Fact]
    public void Formatters_UnifiedPlainTextAndFencedDiffMarkdown()
    {
        TextDiffElementCore core = TextDiffElementCore.FromTexts("A", "x\nold", "B", "x\nnew");

        Assert.Equal("--- A\n+++ B\n  x\n- old\n+ new", core.ToPlainText());
        Assert.Equal(
            "## Review\n\n**A** → **B**: +0 −0 ~1\n\n```diff\n--- A\n+++ B\n  x\n- old\n+ new\n```",
            core.ToMarkdown("Review"));
    }
}
