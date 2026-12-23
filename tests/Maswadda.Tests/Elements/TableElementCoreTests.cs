using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class TableElementCoreTests
{
    [Fact]
    public void Parse_ExcelTsvWithTrailingLineBreak()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse("Name\tQty\r\nApple\t3\r\nPear\t\r\n");
        Assert.Equal(3, rows.Count);
        Assert.Equal(["Name", "Qty"], rows[0]);
        Assert.Equal(["Pear", ""], rows[2]);
    }

    [Fact]
    public void Parse_CsvWithQuotesDoubledQuotesAndEmbeddedLineBreaks()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse("a,\"b, c\",\"say \"\"hi\"\"\"\n1,\"two\nlines\",3");
        Assert.Equal(["a", "b, c", "say \"hi\""], rows[0]);
        Assert.Equal(["1", "two\nlines", "3"], rows[1]);
    }

    [Theory]
    [InlineData("a;b;c\n1;2;3", ';')]
    [InlineData("a,b\n1,2", ',')]
    [InlineData("a\tb,c", '\t')]
    [InlineData("\"x;y\",z", ',')]
    [InlineData("single", ',')]
    public void DetectDelimiter_PrefersTabThenMostFrequent(string text, char expected) =>
        Assert.Equal(expected, DelimitedTextParser.DetectDelimiter(text));

    [Fact]
    public void Parse_MarkdownTable_SkipsAlignmentRowAndUnescapesPipes()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = DelimitedTextParser.Parse("| Key | Value |\n|:---|---:|\n| a\\|b | x<br>y |");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["Key", "Value"], rows[0]);
        Assert.Equal(["a|b", "x\ny"], rows[1]);
    }

    [Fact]
    public void Write_QuotesOnlyWhenNeeded_AndRoundTrips()
    {
        List<IReadOnlyList<string>> rows = [["plain", "with,comma", "with \"quote\""], ["multi\nline", "", " padded "]];
        string csv = DelimitedTextParser.Write(rows);
        Assert.Equal("plain,\"with,comma\",\"with \"\"quote\"\"\"\r\n\"multi\nline\",,\" padded \"", csv);
        IReadOnlyList<IReadOnlyList<string>> parsed = DelimitedTextParser.Parse(csv, ',');
        Assert.Equal(rows[0], parsed[0]);
        Assert.Equal(rows[1], parsed[1]);
    }

    [Fact]
    public void Parse_EmptyInputGivesNoRows()
    {
        Assert.Empty(DelimitedTextParser.Parse(null));
        Assert.Empty(DelimitedTextParser.Parse(string.Empty));
    }

    [Fact]
    public void Default_IsThreeByThreeWithHeaderRow()
    {
        TableElementCore table = new();
        Assert.Equal(3, table.RowCount);
        Assert.Equal(3, table.ColumnCount);
        Assert.True(table.HasHeaderRow);
        Assert.Equal(["Column 1", "Column 2", "Column 3"], table.GetHeaders());
    }

    [Fact]
    public void InsertAndRemoveRowsAndColumns_KeepTheGridRectangular()
    {
        TableElementCore table = new();
        table.SetCell(1, 1, "x");
        Assert.True(table.InsertColumn(1));
        Assert.Equal(4, table.ColumnCount);
        Assert.Equal("x", table.GetCell(1, 2));
        Assert.True(table.InsertRow(0));
        Assert.Equal(4, table.RowCount);
        Assert.Equal(string.Empty, table.GetCell(0, 3));

        table.RemoveColumn(1);
        table.RemoveRow(0);
        Assert.Equal("x", table.GetCell(1, 1));
        Assert.All(table.Data.Cells, row => Assert.Equal(3, row.Count));
    }

    [Fact]
    public void RemovingTheLastRowOrColumn_ClearsItInstead()
    {
        TableElementCore table = TableElementCore.FromDelimited("only", firstRowIsHeader: false);
        table.RemoveRow(0);
        table.RemoveColumn(0);
        Assert.Equal(1, table.RowCount);
        Assert.Equal(1, table.ColumnCount);
        Assert.Equal(string.Empty, table.GetCell(0, 0));
    }

    [Fact]
    public void Tab_MovesRightThenWrapsAndGrowsAtTheEnd()
    {
        TableElementCore table = new();
        Assert.Equal(new TableCellPosition(0, 1), table.Navigate(new(0, 0), TableNavigation.Next));
        Assert.Equal(new TableCellPosition(1, 0), table.Navigate(new(0, 2), TableNavigation.Next));

        TableCellPosition next = table.Navigate(new(2, 2), TableNavigation.Next);
        Assert.Equal(new TableCellPosition(3, 0), next);
        Assert.Equal(4, table.RowCount);

        Assert.Equal(new TableCellPosition(3, 2), table.Navigate(new(3, 2), TableNavigation.Next, growAtEnd: false));
    }

    [Fact]
    public void ShiftTab_EnterAndShiftEnter_Navigate()
    {
        TableElementCore table = new();
        Assert.Equal(new TableCellPosition(0, 2), table.Navigate(new(1, 0), TableNavigation.Previous));
        Assert.Equal(new TableCellPosition(0, 0), table.Navigate(new(0, 0), TableNavigation.Previous));
        Assert.Equal(new TableCellPosition(2, 1), table.Navigate(new(1, 1), TableNavigation.Down));
        Assert.Equal(new TableCellPosition(3, 1), table.Navigate(new(2, 1), TableNavigation.Down));
        Assert.Equal(4, table.RowCount);
        Assert.Equal(new TableCellPosition(0, 1), table.Navigate(new(0, 1), TableNavigation.Up));
    }

    [Fact]
    public void Paste_FillsFromTheStartCellAndGrowsTheTable()
    {
        TableElementCore table = new();
        TablePasteResult result = table.Paste(new(2, 1), "a\tb\tc\r\nd\te\tf\r\n");
        Assert.True(result.TableGrew);
        Assert.Equal(2, result.RowsPasted);
        Assert.Equal(3, result.ColumnsPasted);
        Assert.Equal(4, table.RowCount);
        Assert.Equal(4, table.ColumnCount);
        Assert.Equal("a", table.GetCell(2, 1));
        Assert.Equal("f", table.GetCell(3, 3));
        Assert.Equal(string.Empty, table.GetCell(3, 0));
    }

    [Theory]
    [InlineData("a\tb", true)]
    [InlineData("a\nb", true)]
    [InlineData("one cell\r\n", false)]
    [InlineData("Hello, world", false)]
    [InlineData(null, false)]
    public void IsMultiCellText_DistinguishesGridPasteFromCellPaste(string? text, bool expected) =>
        Assert.Equal(expected, TableElementCore.IsMultiCellText(text));

    [Fact]
    public void PlainText_IsTsv_MarkdownIsATable()
    {
        TableElementCore table = TableElementCore.FromDelimited("Name,Note\nAda,\"a|b\"", firstRowIsHeader: true);
        Assert.Equal("Name\tNote\r\nAda\ta|b", table.ToPlainText());
        Assert.Equal("## People\n\n| Name | Note |\n| --- | --- |\n| Ada | a\\|b |", table.ToMarkdown("People"));

        table.SetHasHeaderRow(false);
        Assert.StartsWith("| A | B |", table.ToMarkdown(string.Empty), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveLoad_RoundTripsCellsAndHeaderFlag()
    {
        TableElementCore table = new();
        table.SetCell(1, 0, "Tab\there");
        table.SetHasHeaderRow(false);

        TableElementCore reloaded = TableElementCore.Load(table.Save());
        Assert.False(reloaded.HasHeaderRow);
        Assert.Equal("Tab\there", reloaded.GetCell(1, 0));
        Assert.Equal(table.RowCount, reloaded.RowCount);
    }

    [Fact]
    public void Load_RepairsRaggedJson_AndParsesLegacyCsv()
    {
        TableElementCore ragged = TableElementCore.Load("{\"hasHeaderRow\":true,\"cells\":[[\"a\",\"b\",\"c\"],[\"d\"],[]]}");
        Assert.Equal(3, ragged.RowCount);
        Assert.All(ragged.Data.Cells, row => Assert.Equal(3, row.Count));

        TableElementCore empty = TableElementCore.Load("{\"cells\":[]}");
        Assert.Equal(1, empty.RowCount);
        Assert.Equal(1, empty.ColumnCount);

        TableElementCore legacy = TableElementCore.Load("x,y\n1,2");
        Assert.Equal(["x", "y"], legacy.GetHeaders());
        Assert.Equal("2", legacy.GetCell(1, 1));
    }

    [Fact]
    public void Limits_StopGrowth()
    {
        TableElementCore table = new();
        while (table.AddColumn())
        {
        }

        Assert.Equal(TableElementCore.MaxColumns, table.ColumnCount);
        Assert.False(table.InsertColumn(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.GetCell(99, 0));
    }
}
