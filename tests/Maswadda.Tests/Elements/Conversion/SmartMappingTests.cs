using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Elements.Conversion;

[Trait("Category", "Conversion")]
public sealed class SmartMappingTests
{
    private readonly ConversionTestKit _kit = new();

    [Fact]
    public void MultiLineNote_BecomesBullets_OneRowPerLine_Lossless()
    {
        CanvasItem bullets = _kit.Convert(_kit.Card(CanvasItemType.Text, "first\nsecond\nthird"), CanvasItemType.BulletList, out var losses);
        Assert.Equal("first\nsecond\nthird", bullets.TextContent);
        Assert.Empty(losses);
    }

    [Fact]
    public void IndentedNote_BecomesTree_IndentationIsLevel()
    {
        CanvasItem tree = _kit.Convert(_kit.Card(CanvasItemType.Text, "Groceries\n  milk\n  eggs\nWork\n  fix bug"), CanvasItemType.TreeView, out var losses);
        Assert.Equal("Groceries\n  milk\n  eggs\nWork\n  fix bug", tree.TextContent);
        Assert.Empty(losses);
    }

    [Fact]
    public void NoteHeadings_NestTheirLines_InATree()
    {
        CanvasItem tree = _kit.Convert(_kit.Card(CanvasItemType.Text, "# Home\n- milk\n- eggs\n# Work\n- fix bug"), CanvasItemType.TreeView, out _);
        Assert.Equal("Home\n  milk\n  eggs\nWork\n  fix bug", tree.TextContent);
    }

    [Fact]
    public void NoteCheckboxes_BecomeTasks_AndBackToNote()
    {
        CanvasItem tasks = _kit.Convert(_kit.Card(CanvasItemType.Text, "- [x] write spec\n- [ ] review"), CanvasItemType.TaskList, out var losses);
        Assert.Equal("[x] write spec\n[ ] review", tasks.TextContent);
        Assert.Empty(losses);

        CanvasItem note = _kit.Convert(tasks, CanvasItemType.Text, out var back);
        Assert.Equal("- [x] write spec\n- [ ] review", note.TextContent);
        Assert.Empty(back);
    }

    [Fact]
    public void Tasks_ToBullets_WarnsThatTicksAreDropped()
    {
        CanvasItem bullets = _kit.Convert(_kit.Card(CanvasItemType.TaskList, "[x] a\n[ ] b"), CanvasItemType.BulletList, out var losses);
        Assert.Equal("a\nb", bullets.TextContent);
        Assert.Contains(ConversionMessages.CheckboxesDropped, losses);
    }

    [Fact]
    public void Tree_ToTaskList_FlattensWithWarning_AndBulletsKeepLevels()
    {
        CanvasItem tree = _kit.Card(CanvasItemType.TreeView, "root\n  child\n    leaf");
        CanvasItem tasks = _kit.Convert(tree, CanvasItemType.TaskList, out var losses);
        Assert.Equal("[ ] root\n[ ] child\n[ ] leaf", tasks.TextContent);
        Assert.Contains(ConversionMessages.NestingFlattened, losses);

        CanvasItem bullets = _kit.Convert(tree, CanvasItemType.BulletList, out var bulletLosses);
        Assert.Equal("root\n  child\n    leaf", bullets.TextContent);
        Assert.Empty(bulletLosses);
        Assert.Equal("root\n  child\n    leaf", _kit.Convert(bullets, CanvasItemType.TreeView, out _).TextContent);
    }

    [Fact]
    public void KeyValueBullets_BecomeTwoColumns_PlainBulletsOneColumn()
    {
        CanvasItem table = _kit.Convert(_kit.Card(CanvasItemType.BulletList, "Name: Ann\nAge: 30\nCity: Cairo"), CanvasItemType.Table, out var losses);
        TableElementCore core = TableElementCore.Load(table.TextContent);
        Assert.False(core.HasHeaderRow);
        Assert.Equal(2, core.ColumnCount);
        Assert.Equal("Cairo", core.GetCell(2, 1));
        Assert.Empty(losses);

        TableElementCore single = TableElementCore.Load(_kit.Convert(_kit.Card(CanvasItemType.BulletList, "one\ntwo"), CanvasItemType.Table, out _).TextContent);
        Assert.Equal(1, single.ColumnCount);
        Assert.Equal(2, single.RowCount);
    }

    [Fact]
    public void Tree_ToTable_FlattensToOneColumn_WithWarning()
    {
        TableElementCore table = TableElementCore.Load(_kit.Convert(_kit.Card(CanvasItemType.TreeView, "a\n  b\nc"), CanvasItemType.Table, out var losses).TextContent);
        Assert.Equal(3, table.RowCount);
        Assert.Equal(1, table.ColumnCount);
        Assert.Contains(ConversionMessages.NestingFlattened, losses);
    }

    [Fact]
    public void Table_ToBullets_GivesOneRowPerTableRow_AndDropsHeaderWithWarning()
    {
        CanvasItem table = _kit.Samples().Single(c => c.ItemType == CanvasItemType.Table);
        CanvasItem bullets = _kit.Convert(table, CanvasItemType.BulletList, out var losses);
        Assert.Equal("Apple: 3\nPear: 5", bullets.TextContent);
        Assert.Contains(ConversionMessages.HeaderRowDropped, losses);

        TableElementCore back = TableElementCore.Load(_kit.Convert(bullets, CanvasItemType.Table, out _).TextContent);
        Assert.Equal("Pear", back.GetCell(1, 0));
        Assert.Equal("5", back.GetCell(1, 1));
    }

    [Fact]
    public void Table_ToTree_RowsBecomeNodes_WithHeaderLabelledChildren_AndComeBack()
    {
        CanvasItem table = _kit.Samples().Single(c => c.ItemType == CanvasItemType.Table);
        CanvasItem tree = _kit.Convert(table, CanvasItemType.TreeView, out _);
        Assert.Equal("Apple\n  Qty: 3\nPear\n  Qty: 5", tree.TextContent);

        TableElementCore back = TableElementCore.Load(_kit.Convert(tree, CanvasItemType.Table, out _).TextContent);
        Assert.True(back.HasHeaderRow);
        Assert.Equal(["Item", "Qty"], back.GetHeaders());
        Assert.Equal("5", back.GetCell(2, 1));
    }

    [Fact]
    public void DecisionMatrix_ToTable_AndBack_KeepsCriteriaWeightsAndScores()
    {
        CanvasItem matrix = _kit.Samples().Single(c => c.ItemType == CanvasItemType.DecisionMatrix);
        CanvasItem table = _kit.Convert(matrix, CanvasItemType.Table, out var losses);
        Assert.Empty(losses);
        TableElementCore grid = TableElementCore.Load(table.TextContent);
        Assert.Equal(["Option", "Cost (×3)", "Quality (×2)", "Speed (×1)", "Total"], grid.GetHeaders());

        DecisionMatrixElementCore back = DecisionMatrixElementCore.Load(_kit.Convert(table, CanvasItemType.DecisionMatrix, out var backLosses).TextContent);
        Assert.Empty(backLosses);
        DecisionMatrixElementCore original = DecisionMatrixElementCore.Load(matrix.TextContent);
        Assert.Equal(original.Criteria.Select(c => (c.Name, c.Weight)), back.Criteria.Select(c => (c.Name, c.Weight)));
        Assert.Equal(original.Compute().Options.Select(o => (o.Name, o.WeightedTotal)), back.Compute().Options.Select(o => (o.Name, o.WeightedTotal)));
    }

    [Fact]
    public void Table_WithNumbers_BecomesDecisionMatrix_NonNumbersWarn()
    {
        var table = new TableElementCore(new TableElementData { HasHeaderRow = true, Cells = [["Car", "Price", "Comfort"], ["A", "7", "9"], ["B", "8", "n/a"]] });
        DecisionMatrixElementCore matrix = DecisionMatrixElementCore.Load(
            _kit.Convert(_kit.Card(CanvasItemType.Table, table.Save()), CanvasItemType.DecisionMatrix, out var losses).TextContent);
        Assert.Equal(["Price", "Comfort"], matrix.Criteria.Select(c => c.Name));
        Assert.Equal(["A", "B"], matrix.Options.Select(o => o.Name));
        Assert.Equal(9, matrix.GetScore(matrix.Options[0].Id, matrix.Criteria[1].Id));
        Assert.Contains(losses, l => l.Contains("not numbers", StringComparison.Ordinal));
    }

    [Fact]
    public void NoteWithCode_BecomesCode_WithDetectedLanguage_Verbatim()
    {
        const string source = "using System;\n\npublic class Greeter\n{\n    public void Hi() => Console.WriteLine(\"hi\");\n}";
        CanvasItem code = _kit.Convert(_kit.Card(CanvasItemType.Text, source), CanvasItemType.Code, out var losses);
        Assert.Equal(source, code.TextContent);
        Assert.Equal("csharp", code.CodeLanguage);
        Assert.Empty(losses);
    }

    [Fact]
    public void Code_ToNote_KeepsTextVerbatim_AndWarnsAboutLanguage()
    {
        CanvasItem note = _kit.Convert(_kit.Card(CanvasItemType.Code, "SELECT 1;", language: "sql"), CanvasItemType.Text, out var losses);
        Assert.Equal("SELECT 1;", note.TextContent);
        Assert.Contains(ConversionMessages.CodeLanguageDropped, losses);
    }

    [Fact]
    public void MarkdownInCode_ToNote_AndNoteToCode_AreLossless()
    {
        const string markdown = "# Plan\n\n- one\n- two";
        CanvasItem note = _kit.Convert(_kit.Card(CanvasItemType.Code, markdown, language: "markdown"), CanvasItemType.Text, out var losses);
        Assert.Equal(markdown, note.TextContent);
        Assert.Empty(losses);

        CanvasItem code = _kit.Convert(note, CanvasItemType.Code, out var codeLosses);
        Assert.Equal(markdown, code.TextContent);
        Assert.Equal("markdown", code.CodeLanguage);
        Assert.Empty(codeLosses);
    }

    [Fact]
    public void LinkList_SplitsIntoLinkCards()
    {
        CanvasItem list = _kit.Card(CanvasItemType.BulletList, "https://a.example.com\n[Docs](https://docs.example.com)\nhttps://c.example.com");
        ConversionPlan plan = _kit.Service.PlanSplit(list, new ConversionBoardContext([], 10), new SplitOptions(SplitMode.Lines));
        Assert.True(plan.Succeeded, plan.FailureReason);
        Assert.All(plan.Change.AddedItems, i => Assert.Equal(CanvasItemType.Link, i.ItemType));
        Assert.Equal(["https://a.example.com", "https://docs.example.com", "https://c.example.com"], plan.Change.AddedItems.Select(i => i.TextContent));
        Assert.Equal("Docs", plan.Change.AddedItems[1].Title);
    }

    [Fact]
    public void Link_ToQrCode_IsLossless_AndRemembersTheLinkCard()
    {
        CanvasItem link = _kit.Card(CanvasItemType.Link, "https://example.com/page", "Page");
        ContentImportResult result = _kit.Adapter(CanvasItemType.QrCode).FromContent(_kit.Service.ReadContent(link), _kit.Service.CreateContext(link.Id));
        Assert.True(result.IsAccepted);
        Assert.Empty(result.Losses);
        QrCodeElementCore qr = QrCodeElementCore.Load(result.Data!.TextContent);
        Assert.Equal("https://example.com/page", qr.Content);
        Assert.Equal(link.Id, qr.SourceItemId);
    }

    [Fact]
    public void NoteWithSeveralLinks_ToLink_KeepsFirst_AndSuggestsSplit()
    {
        CanvasItem link = _kit.Convert(_kit.Card(CanvasItemType.Text, "see https://a.example.com and https://b.example.com"), CanvasItemType.Link, out var losses);
        Assert.Equal("https://a.example.com", link.TextContent);
        Assert.Contains(losses, l => l.Contains("Split", StringComparison.Ordinal));
        Assert.False(_kit.Adapter(CanvasItemType.Link).FromContent(new ElementContent([new ParagraphBlock("no address here")]), _kit.Context).IsAccepted);
    }

    [Fact]
    public void QuestionAnswerNote_BecomesFlashcardTable_AndQuestionTree()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "Q: Capital of Egypt? A: Cairo\nQ: 2 + 2?\nA: 4");
        TableElementCore table = TableElementCore.Load(_kit.Convert(note, CanvasItemType.Table, out _).TextContent);
        Assert.Equal(["Question", "Answer"], table.GetHeaders());
        Assert.Equal("Cairo", table.GetCell(1, 1));
        Assert.Equal("2 + 2?", table.GetCell(2, 0));

        CanvasItem tree = _kit.Convert(note, CanvasItemType.TreeView, out _);
        Assert.Equal("Q: Capital of Egypt?\n  A: Cairo\nQ: 2 + 2?\n  A: 4", tree.TextContent);
    }

    [Fact]
    public void DataViewer_ToTree_AndBack_KeepsTheDocument()
    {
        CanvasItem viewer = _kit.Samples().Single(c => c.ItemType == CanvasItemType.DataViewer);
        CanvasItem tree = _kit.Convert(viewer, CanvasItemType.TreeView, out var losses);
        Assert.Empty(losses);
        Assert.StartsWith("name: Maswadda\nversion: 2\nfeatures\n  canvas\n  pads\n  elements\nsettings\n  theme: dark", tree.TextContent, StringComparison.Ordinal);

        CanvasItem back = _kit.Convert(tree, CanvasItemType.DataViewer, out var backLosses);
        Assert.Empty(backLosses);
        DataNode original = DataViewerElementCore.Load(viewer.TextContent).Parse().Root!;
        DataNode roundTrip = DataViewerElementCore.Load(back.TextContent).Parse().Root!;
        Assert.Equal(DataDocumentWriter.ToJson(original), DataDocumentWriter.ToJson(roundTrip));
    }

    [Fact]
    public void Yaml_InANote_BecomesDataViewer_KeepingSource()
    {
        const string yaml = "server:\n  host: localhost\n  port: 8080\ntags:\n  - a\n  - b";
        CanvasItem viewer = _kit.Convert(_kit.Card(CanvasItemType.Code, yaml, language: "yaml"), CanvasItemType.DataViewer, out var losses);
        DataViewerElementCore core = DataViewerElementCore.Load(viewer.TextContent);
        Assert.Equal(DataFormat.Yaml, core.Format);
        Assert.Equal(yaml, core.Source);
        Assert.Empty(losses);
    }

    [Fact]
    public void Table_ToDataViewer_IsArrayOfRows_AndBack()
    {
        CanvasItem table = _kit.Samples().Single(c => c.ItemType == CanvasItemType.Table);
        CanvasItem viewer = _kit.Convert(table, CanvasItemType.DataViewer, out _);
        DataNode root = DataViewerElementCore.Load(viewer.TextContent).Parse().Root!;
        Assert.Equal(DataNodeKind.Array, root.Kind);
        Assert.Equal("Apple", root.Children[0].Children.Single(c => c.Key == "Fruit").Scalar);

        TableElementCore back = TableElementCore.Load(_kit.Convert(viewer, CanvasItemType.Table, out _).TextContent);
        Assert.Equal(["Fruit", "Qty"], back.GetHeaders());
        Assert.Equal("5", back.GetCell(2, 1));
    }

    [Fact]
    public void Tree_ToMindMap_AndBack()
    {
        CanvasItem tree = _kit.Card(CanvasItemType.TreeView, "Goals\n  Health\n  Career\n    Promotion", "Goals");
        CanvasItem mermaid = _kit.Convert(tree, CanvasItemType.Mermaid, out var losses);
        Assert.Empty(losses);
        Assert.StartsWith("mindmap\n  root((Goals))\n    Health", MermaidElementCore.Load(mermaid.TextContent).Source, StringComparison.Ordinal);
        Assert.Equal(tree.TextContent, _kit.Convert(mermaid, CanvasItemType.TreeView, out _).TextContent);
    }

    [Fact]
    public void TaskList_ToTable_UsesDoneColumn_AndBack()
    {
        CanvasItem tasks = _kit.Card(CanvasItemType.TaskList, "[x] write\n[ ] review");
        CanvasItem table = _kit.Convert(tasks, CanvasItemType.Table, out var losses);
        Assert.Empty(losses);
        Assert.Equal(["Task", "Done"], TableElementCore.Load(table.TextContent).GetHeaders());
        Assert.Equal(tasks.TextContent, _kit.Convert(table, CanvasItemType.TaskList, out _).TextContent);
    }

    [Fact]
    public void Reminder_ToTaskList_ShowsDueTime_AndComesBack()
    {
        CanvasItem reminder = _kit.Samples().Single(c => c.ItemType == CanvasItemType.Reminder);
        CanvasItem tasks = _kit.Convert(reminder, CanvasItemType.TaskList, out _);
        Assert.Matches(@"^\[ \] Call mom \(due \d{4}-\d{2}-\d{2} \d{2}:\d{2}\)$", tasks.TextContent!);

        ReminderElementCore back = ReminderElementCore.Load(_kit.Convert(tasks, CanvasItemType.Reminder, out _).TextContent, _kit.Clock, TimeZoneInfo.Utc);
        Assert.Equal("Call mom", back.Text);
        Assert.Equal(ReminderElementCore.Load(reminder.TextContent, _kit.Clock, TimeZoneInfo.Utc).Data.DueAtUtc, back.Data.DueAtUtc);
    }

    [Fact]
    public void ContactDetails_InANote_BecomeAContact()
    {
        ContactElementCore contact = ContactElementCore.Load(
            _kit.Convert(_kit.Card(CanvasItemType.Text, "Ann Lee\nann@example.com\n+20 100 555 0101\nCompany: Acme"), CanvasItemType.Contact, out var losses).TextContent);
        Assert.Equal("Ann Lee", contact.Name);
        Assert.Equal("ann@example.com", contact.Email);
        Assert.Equal("+20 100 555 0101", contact.Phone);
        Assert.Equal("Acme", contact.Company);
        Assert.Empty(losses);
    }

    [Theory]
    [InlineData("12 km", 12, "km", false)]
    [InlineData("45 / 100 pages (45%)", 45, "pages", true)]
    public void NumberLines_BecomeCounters(string text, int value, string unit, bool progress)
    {
        CounterElementCore counter = CounterElementCore.Load(_kit.Convert(_kit.Card(CanvasItemType.Text, text), CanvasItemType.Counter, out _).TextContent);
        Assert.Equal(value, counter.Value);
        Assert.Equal(unit, counter.Unit);
        Assert.Equal(progress, counter.Mode == CounterMode.Progress);
    }

    [Theory]
    [InlineData("25 min", 25 * 60)]
    [InlineData("1h 30m", 90 * 60)]
    [InlineData("10:00", 10 * 60)]
    public void DurationLines_BecomeCountdowns(string text, int seconds)
    {
        TimerElementCore timer = TimerElementCore.Load(_kit.Convert(_kit.Card(CanvasItemType.Text, text), CanvasItemType.Timer, out _).TextContent, _kit.Clock);
        Assert.Equal(TimerMode.Countdown, timer.Mode);
        Assert.Equal(TimeSpan.FromSeconds(seconds), timer.CurrentDuration);
    }

    [Fact]
    public void HexCodes_BecomeAPalette()
    {
        ColorPaletteElementCore palette = ColorPaletteElementCore.Load(
            _kit.Convert(_kit.Card(CanvasItemType.BulletList, "Brand: #3B82F6\n#10B981"), CanvasItemType.ColorPalette, out _).TextContent);
        Assert.Equal(["Brand", null], palette.Swatches.Select(s => s.Name));
        Assert.Equal("#10B981", palette.Swatches[1].Hex);
    }

    [Fact]
    public void Formulas_BecomeLatex_ButCodeAndDatesDoNot()
    {
        LatexElementCore latex = LatexElementCore.Load(_kit.Convert(_kit.Card(CanvasItemType.Text, "$$a^2 + b^2 = c^2$$"), CanvasItemType.Latex, out _).TextContent);
        Assert.Equal("a^2 + b^2 = c^2", latex.Source);
        Assert.True(latex.IsDisplayMode);

        IReadOnlyList<CanvasItem> samples = _kit.Samples();
        Assert.False(_kit.Service.EvaluateConvert([samples.Single(c => c.ItemType == CanvasItemType.Code)], CanvasItemType.Latex).IsAvailable);
        Assert.False(_kit.Service.EvaluateConvert([samples.Single(c => c.ItemType == CanvasItemType.Reminder)], CanvasItemType.Latex).IsAvailable);
        Assert.False(_kit.Service.EvaluateConvert([samples.Single(c => c.ItemType == CanvasItemType.Mermaid)], CanvasItemType.DataViewer).IsAvailable);
    }

    [Fact]
    public void UnsupportedTargets_ExplainWhy()
    {
        CanvasItem prose = _kit.Card(CanvasItemType.Text, "Plain words without numbers\nand a second line");
        IReadOnlyList<ConversionOption> options = _kit.Service.GetConvertOptions([prose]);
        Assert.All(options.Where(o => !o.IsAvailable), o => Assert.False(string.IsNullOrWhiteSpace(o.Reason)));
        Assert.False(options.Single(o => o.Target == CanvasItemType.Counter).IsAvailable);
        Assert.False(options.Single(o => o.Target == CanvasItemType.Link).IsAvailable);
        Assert.False(options.Single(o => o.Target == CanvasItemType.TextDiff).IsAvailable);
        Assert.True(options.Single(o => o.Target == CanvasItemType.BulletList).IsAvailable);
        Assert.DoesNotContain(options, o => o.Target == CanvasItemType.Text);
        Assert.DoesNotContain(options, o => o.Target is CanvasItemType.Image or CanvasItemType.Ink);
    }

    [Fact]
    public void LossyOptions_CarryLossesAndPreview_LosslessOnesNoLosses()
    {
        CanvasItem tree = _kit.Card(CanvasItemType.TreeView, "root\n  child");
        IReadOnlyList<ConversionOption> options = _kit.Service.GetConvertOptions([tree]);
        ConversionOption tasks = options.Single(o => o.Target == CanvasItemType.TaskList);
        Assert.Equal(ConversionFidelity.Lossy, tasks.Fidelity);
        Assert.Contains(ConversionMessages.NestingFlattened, tasks.Losses);
        Assert.Contains("☐ root", tasks.Preview, StringComparison.Ordinal);

        ConversionOption bullets = options.Single(o => o.Target == CanvasItemType.BulletList);
        Assert.Equal(ConversionFidelity.Lossless, bullets.Fidelity);
        Assert.Empty(bullets.Losses);
        Assert.Equal("✔", bullets.StatusLabel);
    }
}
