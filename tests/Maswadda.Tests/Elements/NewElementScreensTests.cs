using System.Globalization;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using DataFormat = Maswadda.Application.Elements.DataFormat;

namespace Maswadda.Tests.Elements;

/// <summary>View-model behaviour of the DataViewer, TextDiff, ColorPalette, FlowShape, DecisionMatrix, Counter, QrCode and Contact screens.</summary>
public sealed class NewElementScreensTests : IDisposable, IClassFixture<ElementScreenBoardFixture>
{
    private readonly ElementScreenBoardFixture _board;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaNewElements_{Guid.NewGuid():N}");
    private readonly FakeVaultStorageService _vault;
    private readonly InlineUiDeliveryBus _bus = new();
    private readonly RecordingNotificationCenter _notifications = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly FakeShellLauncher _shell = new();
    private readonly DateTimeOffset _now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public NewElementScreensTests(ElementScreenBoardFixture board)
    {
        _board = board;
        Directory.CreateDirectory(_tempRoot);
        _vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    // ------------------------------------------------------------------ registry and shared behaviour

    [Theory]
    [InlineData(CanvasItemType.DataViewer, typeof(DataViewerElementViewModel))]
    [InlineData(CanvasItemType.TextDiff, typeof(TextDiffElementViewModel))]
    [InlineData(CanvasItemType.ColorPalette, typeof(ColorPaletteElementViewModel))]
    [InlineData(CanvasItemType.FlowShape, typeof(FlowShapeElementViewModel))]
    [InlineData(CanvasItemType.DecisionMatrix, typeof(DecisionMatrixElementViewModel))]
    [InlineData(CanvasItemType.Counter, typeof(CounterElementViewModel))]
    [InlineData(CanvasItemType.QrCode, typeof(QrCodeElementViewModel))]
    [InlineData(CanvasItemType.Contact, typeof(ContactElementViewModel))]
    public void Registry_OffersEachElementInTheSlider_WithItsOwnBodyAndCore(CanvasItemType type, Type viewModelType)
    {
        ElementDefinition definition = ElementRegistry.Default.Get(type);
        Assert.Equal(type, definition.Type);
        Assert.Contains(definition, ElementRegistry.Default.SliderEntries);
        Assert.Equal($"Elements/{type}/{type}Element.xaml", definition.ResourceDictionaryPath);
        Assert.NotNull(definition.LoadCore(null));
        Assert.True(definition.DefaultSize.Width > 0 && definition.DefaultSize.Height > 0);

        using CanvasItemViewModel vm = Create(type, "Card", null);
        Assert.IsType(viewModelType, vm);

        // Common card features come from the base: fold, task, colours, delete, Copy plain / with format through the core.
        IReadOnlyList<string> ids = vm.GetActions(Context()).Select(a => a.Id).ToList();
        Assert.Contains("card.fold", ids);
        Assert.Contains("card.task", ids);
        Assert.Contains("format.background", ids);
        Assert.Equal("card.delete", ids[^1]);
        Assert.Equal(definition.LoadCore(vm.TextContent)!.ToPlainText(), vm.ToPlainText());
        Assert.StartsWith("## Card", vm.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void FlowShape_IsFramelessByDefault_AndTheOthersUseTheStandardChrome()
    {
        Assert.Equal(ElementChromeMode.Frameless, ElementRegistry.Default.Get(CanvasItemType.FlowShape).ChromeMode);
        Assert.Equal(ElementChromeMode.Standard, ElementRegistry.Default.Get(CanvasItemType.Contact).ChromeMode);
    }

    // ------------------------------------------------------------------ DataViewer

    [Fact]
    public async Task DataViewer_TreeFoldsFiltersAndPersistsItsState()
    {
        using var vm = Create<DataViewerElementViewModel>(CanvasItemType.DataViewer, null);
        Assert.True(vm.IsValid);
        Assert.StartsWith("Valid JSON", vm.StatusText, StringComparison.Ordinal);
        int all = vm.Rows.Count;
        DataTreeRowViewModel settings = vm.Rows.Single(r => r.Label == "settings");
        Assert.True(settings.CanToggle);

        await Run(vm.ToggleRowCommand, settings);
        Assert.Equal(all - 4, vm.Rows.Count);
        Assert.False(vm.Rows.Single(r => r.Label == "settings").IsExpanded);

        vm.Filter = "theme";
        Assert.Equal("1 match", vm.FilterSummary);
        Assert.Contains(vm.Rows, r => r.Label == "theme" && r.IsMatch);
        Assert.DoesNotContain(vm.Rows, r => r.Label == "features");

        await Run(vm.ToggleSourceCommand);
        Assert.True(vm.ShowSource);

        using var reloaded = Reload<DataViewerElementViewModel>(vm);
        Assert.True(reloaded.ShowSource);
        Assert.Equal("theme", reloaded.Filter);
        reloaded.Filter = null;
        Assert.False(reloaded.Rows.Single(r => r.Label == "settings").IsExpanded);
    }

    [Fact]
    public async Task DataViewer_InvalidJson_ShowsLineAndColumn_AndRepairIsPreviewedBeforeItApplies()
    {
        var repair = new FakeJsonRepairPort();
        using var vm = Create<DataViewerElementViewModel>(CanvasItemType.DataViewer, null, new DictionaryServiceProvider().Add<IJsonRepairPort>(repair));
        vm.Source = "{\n  \"a\": 1,\n}";

        Assert.True(vm.HasError);
        Assert.Equal(3, vm.ErrorLine);
        Assert.NotNull(vm.ErrorColumn);
        Assert.StartsWith("Line 3, column", vm.ErrorText, StringComparison.Ordinal);
        Assert.True(vm.CanRepair);
        Assert.False(vm.PrettyPrintCommand.CanExecute(null));

        vm.RepairCommand.Execute(null);
        Assert.True(vm.HasRepairPreview);
        Assert.Equal("{\n  \"a\": 1\n}", vm.RepairPreview);
        Assert.True(vm.HasError);
        Assert.Contains("1,", vm.Source, StringComparison.Ordinal);

        await Run(vm.ApplyRepairCommand);
        Assert.False(vm.HasRepairPreview);
        Assert.True(vm.IsValid);
        Assert.Equal("{\n  \"a\": 1\n}", vm.Source);
    }

    [Fact]
    public async Task DataViewer_WithoutTheRepairService_OffersNoRepair_AndConvertsJsonToYamlAndBack()
    {
        using var vm = Create<DataViewerElementViewModel>(CanvasItemType.DataViewer, null);
        vm.Source = "{\"a\": [1, 2,]}";
        Assert.False(vm.CanRepair);
        Assert.DoesNotContain(vm.GetActions(Context()), a => a.Id == "data.repair");

        vm.Source = "{\"name\": \"x\", \"tags\": [\"a\", \"b\"]}";
        await Run(vm.ConvertCommand);
        Assert.True(vm.IsYaml);
        Assert.Contains("name: x", vm.Source, StringComparison.Ordinal);
        Assert.Contains("```yaml", vm.ToMarkdown(), StringComparison.Ordinal);

        await Run(vm.ConvertCommand);
        Assert.True(vm.IsJson);
        await Run(vm.MinifyCommand);
        Assert.Equal("{\"name\":\"x\",\"tags\":[\"a\",\"b\"]}", vm.Source);
        await Run(vm.CollapseAllCommand);
        Assert.Equal(["root", "name", "tags"], vm.Rows.Select(r => r.Label).ToArray());
        await Run(vm.ExpandAllCommand);
        Assert.Equal(5, vm.Rows.Count);
    }

    // ------------------------------------------------------------------ TextDiff

    [Fact]
    public async Task TextDiff_SideBySideAndInline_HighlightWords_AndOptionsPersist()
    {
        using var vm = Create<TextDiffElementViewModel>(CanvasItemType.TextDiff, null);
        Assert.Equal("+1 −0 ~2", vm.Summary);
        Assert.Equal(4, vm.Rows.Count);
        Assert.Contains(vm.Rows[0].Left.Segments, s => s.Kind == DiffChangeKind.Deleted && s.Text.Contains("brown", StringComparison.Ordinal));
        Assert.Contains(vm.Rows[0].Right.Segments, s => s.Kind == DiffChangeKind.Inserted && s.Text.Contains("red", StringComparison.Ordinal));
        Assert.True(vm.Rows[3].Left.IsBlank);

        Assert.Equal(["−", "−", "+", "+", " ", "+"], vm.InlineLines.Select(l => l.Prefix).ToArray());
        Assert.Contains(vm.InlineLines[0].Segments, s => s.Kind == DiffChangeKind.Deleted);

        await Run(vm.SetModeCommand, "Inline");
        Assert.True(vm.IsInline);
        Assert.True(vm.ShowInline);

        vm.Left = "a  b\nSame";
        vm.Right = "A b\nSame";
        await Run(vm.ToggleIgnoreWhitespaceCommand);
        Assert.False(vm.AreEqual);
        await Run(vm.ToggleIgnoreCaseCommand);
        Assert.True(vm.AreEqual);
        Assert.Equal("No differences", vm.Summary);

        await Run(vm.SwapCommand);
        Assert.Equal("A b\nSame", vm.Left);
        Assert.Equal("Changed", vm.LeftLabel);

        using var reloaded = Reload<TextDiffElementViewModel>(vm);
        Assert.True(reloaded.IsInline);
        Assert.True(reloaded.IgnoreWhitespace);
        Assert.True(reloaded.IgnoreCase);
        Assert.Equal("A b\nSame", reloaded.Left);
        Assert.Contains("```diff", reloaded.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextDiff_EditMode_ShowsEditors_AndLeavingItRecomputes()
    {
        using var vm = Create<TextDiffElementViewModel>(CanvasItemType.TextDiff, null);
        Assert.Equal("card.edit", vm.GetPrimaryAction(Context())!.Id);

        await Run(vm.ToggleEditCommand);
        Assert.True(vm.IsEditing);
        Assert.False(vm.ShowSideBySide);
        Assert.Equal("Show diff", vm.EditLabel);

        vm.Left = "one";
        vm.Right = "one";
        await Run(vm.ToggleEditCommand);
        Assert.False(vm.IsEditing);
        Assert.True(vm.ShowSideBySide);
        Assert.True(vm.AreEqual);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public void TextDiff_CompareSelectedCards_PutsTheLeftCardFirst()
    {
        using CanvasItemViewModel right = Create(CanvasItemType.Text, "Draft 2", "Hello world", x: 400);
        using CanvasItemViewModel left = Create(CanvasItemType.Text, "Draft 1", "Hello there", x: 0);

        TextDiffElementCore core = TextDiffElementDefinition.BuildComparison(right, left);

        Assert.Equal("Draft 1", core.LeftLabel);
        Assert.Equal("Draft 2", core.RightLabel);
        Assert.Equal(left.ToPlainText(), core.Left);
        Assert.Equal(right.ToPlainText(), core.Right);
    }

    [Fact]
    public async Task TextDiff_CompareSelectedCards_IsOfferedForExactlyTwoCards_AndCreatesTheDiffCard()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.Text, "Draft 1", "The quick brown fox", x: 0),
            pad => Item(pad, CanvasItemType.Text, "Draft 2", "The quick red fox", x: 400),
            pad => Item(pad, CanvasItemType.Text, "Other", "x", x: 800));
        BoardViewModel board = harness.Board;
        CanvasItemViewModel a = board.Items.Single(i => i.Title == "Draft 1");
        CanvasItemViewModel b = board.Items.Single(i => i.Title == "Draft 2");

        board.SelectItem(a, additive: false);
        Assert.DoesNotContain(a.GetActions(board.CreateActionContext()), x => x.Id == "diff.compareSelected");

        board.SelectItem(b, additive: true);
        ActionDescriptor compare = b.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu).Single(x => x.Id == "diff.compareSelected");
        await ((AsyncRelayCommand)compare.Command!).ExecuteAsync(compare.CommandParameter);

        TextDiffElementViewModel diff = Assert.IsType<TextDiffElementViewModel>(board.Items.Single(i => i.ItemType == CanvasItemType.TextDiff));
        Assert.Equal("Draft 1", diff.LeftLabel);
        Assert.Equal("The quick brown fox", diff.Left);
        Assert.Equal("The quick red fox", diff.Right);
        Assert.True(diff.X > b.X);
    }

    // ------------------------------------------------------------------ ColorPalette

    [Fact]
    public async Task ColorPalette_AddsRemovesReordersCopiesAndChecksContrast()
    {
        using var vm = Create<ColorPaletteElementViewModel>(CanvasItemType.ColorPalette, null);
        Assert.Equal(5, vm.Swatches.Count);
        Assert.Equal("AAA", vm.ContrastRating);
        Assert.True(vm.PassesAAA);

        vm.NewColorText = "#ff0000; rgb(0, 0, 255)";
        await Run(vm.AddCommand);
        Assert.Equal(7, vm.Swatches.Count);
        Assert.Equal("#0000FF", vm.Swatches[^1].Hex);
        Assert.Equal(string.Empty, vm.NewColorText);

        vm.NewColorText = "not a colour";
        await Run(vm.AddCommand);
        Assert.Equal(7, vm.Swatches.Count);
        Assert.Contains("Color Palette", _notifications.Published);

        vm.CopyHexCommand.Execute(vm.Swatches[0]);
        Assert.Equal("#0F172A", _clipboard.LastSetText);
        vm.CopyRgbCommand.Execute(vm.Swatches[0]);
        Assert.Equal("rgb(15, 23, 42)", _clipboard.LastSetText);

        string first = vm.Swatches[0].Id;
        await Run(vm.ReorderCommand, new DropRequest(vm.Swatches[0], vm.Swatches[2], DropPlacement.After));
        Assert.Equal(first, vm.Swatches[2].Id);
        await Run(vm.MoveLeftCommand, vm.Swatches[2]);
        Assert.Equal(first, vm.Swatches[1].Id);

        await Run(vm.RemoveCommand, vm.Swatches[^1]);
        Assert.Equal(6, vm.Swatches.Count);

        vm.Swatches[0].Name = "Primary";
        await Run(vm.RenameCommand, vm.Swatches[0]);
        using var reloaded = Reload<ColorPaletteElementViewModel>(vm);
        Assert.Equal("Primary", reloaded.Swatches[0].Name);
        Assert.Equal(6, reloaded.Swatches.Count);
    }

    [Fact]
    public async Task ColorPalette_ContrastPair_FailsForCloseColours_AndCanBeSwapped()
    {
        using var vm = Create<ColorPaletteElementViewModel>(CanvasItemType.ColorPalette, null);
        PaletteSwatchViewModel amber = vm.Swatches.Single(s => s.Name == "Amber");
        PaletteSwatchViewModel paper = vm.Swatches.Single(s => s.Name == "Paper");

        await Run(vm.UseAsForegroundCommand, amber);
        Assert.Equal(amber.Id, vm.ContrastForeground!.Id);
        Assert.Equal(paper.Id, vm.ContrastBackground!.Id);
        Assert.False(vm.PassesAA);
        Assert.Equal("Fail", vm.ContrastRating);

        await Run(vm.SwapContrastCommand);
        Assert.Equal(paper.Id, vm.ContrastForeground!.Id);
        Assert.Equal(amber.Id, vm.ContrastBackground!.Id);
    }

    [Fact]
    public async Task ColorPalette_ApplyPaletteColour_ColoursTheSelectedCard()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.ColorPalette, "Brand", null, x: 0),
            pad => Item(pad, CanvasItemType.Text, "Note", "hello", x: 500));
        BoardViewModel board = harness.Board;
        CanvasItemViewModel note = board.Items.Single(i => i.ItemType == CanvasItemType.Text);
        CanvasItemViewModel palette = board.Items.Single(i => i.ItemType == CanvasItemType.ColorPalette);
        board.SelectItem(note, additive: false);

        Assert.DoesNotContain(palette.GetActions(board.CreateActionContext()), a => a.Id == "palette.apply");
        ActionDescriptor apply = note.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Id == "palette.apply");
        ActionDescriptor blue = apply.Children.Single(c => c.Label.Contains("#3B82F6", StringComparison.Ordinal));
        Assert.Equal(["Text", "Background", "Border", "Accent"], blue.Children.Select(c => c.Label).ToArray());

        ActionDescriptor background = blue.Children.Single(c => c.Label == "Background");
        await ((AsyncRelayCommand)background.Command!).ExecuteAsync(background.CommandParameter);
        Assert.Equal("#3B82F6", note.BackgroundColor);
        Assert.Equal("#3B82F6", (await harness.Items.GetByIdAsync(note.Id))!.BackgroundColor);
    }

    // ------------------------------------------------------------------ FlowShape

    [Fact]
    public async Task FlowShape_SwitchesShapes_EditsCentredText_AndPersists()
    {
        using var vm = Create<FlowShapeElementViewModel>(CanvasItemType.FlowShape, null);
        Assert.Equal(FlowShapeKind.Process, vm.Shape);
        Assert.Equal("card.edit", vm.GetPrimaryAction(Context())!.Id);

        await Run(vm.SetShapeCommand, "Decision");
        Assert.Equal(FlowShapeKind.Decision, vm.Shape);
        Assert.Equal("Decision", vm.SelectedShape!.Name);
        await Run(vm.NextShapeCommand);
        Assert.Equal(FlowShapeKind.Terminator, vm.Shape);

        vm.Text = "Start here";
        await vm.CommitEditsAsync();
        using var reloaded = Reload<FlowShapeElementViewModel>(vm);
        Assert.Equal(FlowShapeKind.Terminator, reloaded.Shape);
        Assert.Equal("Start here", reloaded.Text);
        Assert.EndsWith("**Start / End:** Start here", reloaded.ToMarkdown(), StringComparison.Ordinal);

        ActionDescriptor shapeMenu = reloaded.GetActions(Context()).Single(a => a.Id == "shape.kind");
        Assert.Equal(FlowShapeElementCore.AllShapes.Count, shapeMenu.Children.Count);
        Assert.True(shapeMenu.Children.Single(c => c.Label == "Start / End").IsChecked);
    }

    [Fact]
    public async Task FlowShape_ConnectionAnchors_FollowTheShapeOutline()
    {
        using var shape = Create<FlowShapeElementViewModel>(CanvasItemType.FlowShape, null, x: 100, y: 50);
        using CanvasItemViewModel note = Create(CanvasItemType.Text, "Note", "x", x: 600, y: 50);
        Assert.True(shape.IsFrameless);

        await Run(shape.SetShapeCommand, "InputOutput");
        Point left = shape.GetConnectionAnchor(ShapeAnchorSide.Left);
        ShapePoint expected = FlowShapeGeometry.Anchor(FlowShapeKind.InputOutput, shape.Width, shape.EffectiveHeight, ShapeAnchorSide.Left);
        Assert.Equal(expected.X, left.X, 3);
        Assert.True(left.X > 0);

        // Connections attach at the anchors (the right side of the parallelogram faces the note).
        using var connection = new ConnectionViewModel(CanvasConnection.Create(shape.BoardId, shape.Id, note.Id, _now), shape, note);
        Point right = shape.GetConnectionAnchor(ShapeAnchorSide.Right);
        Assert.Equal(shape.X + right.X, connection.StartPoint.X, 3);
        Assert.Equal(note.X, connection.EndPoint.X, 3);

        // A folded shape falls back to the card edge.
        shape.Model.SetCollapsed(true, _now);
        shape.RefreshFromModel();
        Assert.Equal(0, shape.GetConnectionAnchor(ShapeAnchorSide.Left).X);
    }

    [Fact]
    public void FlowShape_TextMargin_KeepsTheLabelInsideTheShape()
    {
        var converter = new FlowShapeTextMarginConverter();
        var margin = (Thickness)converter.Convert([FlowShapeKind.Decision, 200.0, 140.0], typeof(Thickness), null!, CultureInfo.InvariantCulture);
        Assert.Equal(50, margin.Left, 3);
        Assert.Equal(35, margin.Top, 3);
        Assert.Equal(50, margin.Right, 3);

        var anchor = (Thickness)new FlowShapeAnchorMarginConverter().Convert([FlowShapeKind.Decision, 200.0, 140.0], typeof(Thickness), "Top", CultureInfo.InvariantCulture);
        Assert.Equal(96, anchor.Left, 3);
        Assert.Equal(-4, anchor.Top, 3);
    }

    // ------------------------------------------------------------------ DecisionMatrix

    [Fact]
    public async Task DecisionMatrix_ScoresClampAndRecompute_TiesShow_AndRowsPersist()
    {
        using var vm = Create<DecisionMatrixElementViewModel>(CanvasItemType.DecisionMatrix, null);
        Assert.Equal(3, vm.Options.Count);
        Assert.Equal(3, vm.Criteria.Count);
        Assert.Equal("Winner: Option B (43 points, 72% of max)", vm.ResultText);
        Assert.True(vm.Options[1].IsWinner);
        Assert.Equal("#1", vm.Options[1].RankText);

        DecisionScoreViewModel cell = vm.Options[0].Scores[0];
        cell.ScoreText = "15";
        Assert.Equal("46", vm.Options[0].TotalText);
        Assert.True(vm.Options[0].IsWinner);
        await Run(cell.CommitCommand);
        Assert.Equal("10", cell.ScoreText);

        vm.Options[0].Scores[0].ScoreText = "8";
        vm.Options[0].Scores[1].ScoreText = "6.5";
        Assert.True(vm.IsTie);
        Assert.StartsWith("Tie: Option A, Option B", vm.ResultText, StringComparison.Ordinal);
        Assert.True(vm.Options[0].IsWinner && vm.Options[1].IsWinner);

        vm.Criteria[2].WeightText = "0";
        Assert.Equal("37", vm.Options[0].TotalText);
        Assert.Equal("36", vm.Options[1].TotalText);
        Assert.False(vm.IsTie);

        await Run(vm.AddOptionCommand);
        await Run(vm.AddCriterionCommand);
        Assert.Equal(4, vm.Options.Count);
        Assert.Equal(4, vm.Options[0].Scores.Count);
        await Run(vm.RemoveCriterionCommand, vm.Criteria[^1]);
        await Run(vm.MoveOptionDownCommand, vm.Options[0]);
        Assert.Equal("Option B", vm.Options[0].Name);

        vm.MaxScoreText = "5";
        await Run(vm.CommitMaxScoreCommand);
        Assert.Equal("5", vm.Options[0].Scores[0].ScoreText);

        using var reloaded = Reload<DecisionMatrixElementViewModel>(vm);
        Assert.Equal(4, reloaded.Options.Count);
        Assert.Equal("5", reloaded.MaxScoreText);
        Assert.Contains("| :--- | ---: | ---: | ---: | ---: |", reloaded.ToMarkdown(), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownTable_SupportsColumnAlignment()
    {
        string table = MarkdownBlocks.Table(
            ["Name", "Score", "Mid"],
            [["a", "1", "x"]],
            [MarkdownAlignment.Left, MarkdownAlignment.Right, MarkdownAlignment.Center]);

        Assert.Equal("| Name | Score | Mid |\n| :--- | ---: | :---: |\n| a | 1 | x |", table);
        Assert.Equal("| A |\n| --- |\n| 1 |", MarkdownBlocks.Table([], [["1"]]));
    }

    // ------------------------------------------------------------------ Counter

    [Fact]
    public async Task Counter_StepsResetsAndPersists()
    {
        using var vm = Create<CounterElementViewModel>(CanvasItemType.Counter, null);
        await Run(vm.IncrementCommand);
        await Run(vm.IncrementCommand);
        await Run(vm.DecrementCommand);
        Assert.Equal("1", vm.ValueText);

        vm.StepText = "5";
        vm.ResetValueText = "10";
        vm.UnitText = "cups";
        await Run(vm.CommitSettingsCommand);
        await Run(vm.IncrementCommand);
        Assert.Equal("6", vm.ValueText);
        Assert.Equal("6 cups", vm.DisplayText);
        Assert.True(vm.ShowUnitBelowValue);

        await Run(vm.ResetCommand);
        Assert.Equal("10", vm.ValueText);

        using var reloaded = Reload<CounterElementViewModel>(vm);
        Assert.Equal("10", reloaded.ValueText);
        Assert.Equal("5", reloaded.StepText);
        Assert.Equal("cups", reloaded.UnitText);
    }

    [Fact]
    public async Task Counter_ProgressMode_ClampsToTheTarget_AndAnnouncesCompletionOnce()
    {
        using var vm = Create<CounterElementViewModel>(CanvasItemType.Counter, null);
        await Run(vm.SetModeCommand, "Progress");
        Assert.True(vm.IsProgress);

        vm.StepText = "40";
        vm.TargetText = "100";
        await Run(vm.CommitSettingsCommand);
        await Run(vm.IncrementCommand);
        Assert.Equal(40, vm.Percent, 3);
        Assert.False(vm.IsComplete);
        await Run(vm.IncrementCommand);
        await Run(vm.IncrementCommand);
        Assert.Equal("100", vm.ValueText);
        Assert.True(vm.IsComplete);
        Assert.Equal("100%", vm.PercentText);
        Assert.Single(_notifications.Published, t => t == vm.Title);

        await Run(vm.IncrementCommand);
        Assert.Single(_notifications.Published, t => t == vm.Title);
        await Run(vm.DecrementCommand);
        Assert.False(vm.IsComplete);
        Assert.Contains("`", vm.ToMarkdown(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ QrCode

    [Fact]
    public async Task QrCode_RendersLive_ExplainsErrors_AndWarnsOnLowContrast()
    {
        using var vm = Create<QrCodeElementViewModel>(CanvasItemType.QrCode, null);
        Assert.True(vm.HasImage);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, vm.Png!.Take(4).ToArray());
        Assert.True(vm.IsUrl);

        vm.Content = string.Empty;
        Assert.False(vm.HasImage);
        Assert.True(vm.HasRenderError);
        Assert.False(vm.CopyImageCommand.CanExecute(null));

        vm.SelectedLevel = QrCodeElementViewModel.LevelOptions.Single(o => o.Level == QrErrorCorrection.H);
        vm.Content = new string('x', 3000);
        Assert.StartsWith("Too long", vm.RenderError, StringComparison.Ordinal);

        vm.Content = "hello";
        Assert.True(vm.HasImage);
        vm.DarkColorText = "#EEEEEE";
        await Run(vm.CommitColorsCommand);
        Assert.True(vm.HasLowContrast);
        await Run(vm.ResetColorsCommand);
        Assert.False(vm.HasLowContrast);
    }

    [Fact]
    public async Task QrCode_CopiesAndSavesThePng_AndPersistsItsOptions()
    {
        string target = Path.Combine(_tempRoot, "code.png");
        var picker = new FakeElementFilePicker(target);
        using var vm = Create<QrCodeElementViewModel>(CanvasItemType.QrCode, null, new DictionaryServiceProvider().Add<IElementFilePicker>(picker));

        vm.SelectedSize = 512;
        vm.Content = "https://maswadda.example/pad";
        await Task.Yield();
        vm.CopyImageCommand.Execute(null);
        Assert.True(File.Exists(_clipboard.LastSetImagePath));

        vm.SavePngCommand.Execute(null);
        Assert.Equal(vm.Png, await File.ReadAllBytesAsync(target));
        Assert.EndsWith(".png", picker.Requests.Single().FileName, StringComparison.Ordinal);

        await vm.CommitEditsAsync();
        using var reloaded = Reload<QrCodeElementViewModel>(vm);
        Assert.Equal(512, reloaded.SelectedSize);
        Assert.Equal("https://maswadda.example/pad", reloaded.Content);
    }

    [Fact]
    public async Task QrCode_FromLink_IsOfferedOnHttpLinks_AndCreatesAConnectedCard()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.Link, "Docs", "https://example.com/docs", x: 0),
            pad => Item(pad, CanvasItemType.Link, "Local", "file:///c:/temp", x: 0, y: 400));
        BoardViewModel board = harness.Board;
        CanvasItemViewModel docs = board.Items.Single(i => i.Title == "Docs");
        CanvasItemViewModel local = board.Items.Single(i => i.Title == "Local");

        Assert.DoesNotContain(local.GetActions(board.CreateActionContext()), a => a.Id == "link.qrCode");
        ActionDescriptor fromLink = docs.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Id == "link.qrCode");
        await ((AsyncRelayCommand)fromLink.Command!).ExecuteAsync(fromLink.CommandParameter);

        QrCodeElementViewModel qr = Assert.IsType<QrCodeElementViewModel>(board.Items.Single(i => i.ItemType == CanvasItemType.QrCode));
        Assert.Equal("https://example.com/docs", qr.Content);
        Assert.Contains(board.Connections, c => c.Source == docs && c.Target == qr);
    }

    // ------------------------------------------------------------------ Contact

    [Fact]
    public void Contact_LinksOpenOnlyValidMailtoTelAndHttpTargets()
    {
        using var vm = Create<ContactElementViewModel>(CanvasItemType.Contact, null);
        Assert.Equal("NC", vm.Initials);

        vm.Name = "Ahmed Ali ";
        Assert.Equal("Ahmed Ali ", vm.Name);
        Assert.Equal("AA", vm.Initials);

        vm.Email = "not-an-email";
        Assert.NotNull(vm.EmailProblem);
        Assert.False(vm.OpenEmailCommand.CanExecute(null));
        vm.Email = "ahmed@example.com";
        Assert.Null(vm.EmailProblem);
        vm.OpenEmailCommand.Execute(null);

        vm.Phone = "+20 (100) 123-4567";
        vm.OpenPhoneCommand.Execute(null);

        vm.Website = "javascript:alert(1)";
        Assert.NotNull(vm.WebsiteProblem);
        Assert.False(vm.OpenWebsiteCommand.CanExecute(null));
        vm.Website = "example.com";
        Assert.Equal("https://example.com/", vm.WebsiteLink);
        vm.OpenWebsiteCommand.Execute(null);

        Assert.Equal(["mailto:ahmed@example.com", "tel:+201001234567", "https://example.com/"], _shell.OpenedPaths.ToArray());
    }

    [Fact]
    public async Task Contact_EditsPersist_CopiesAVCard_AndExportsAVcfFile()
    {
        string target = Path.Combine(_tempRoot, "ahmed.vcf");
        using var vm = Create<ContactElementViewModel>(CanvasItemType.Contact, null, new DictionaryServiceProvider().Add<IElementFilePicker>(new FakeElementFilePicker(target)));
        vm.StartEditingCommand.Execute(null);
        Assert.True(vm.IsEditing);
        Assert.False(vm.ShowDetails);

        vm.Name = "Ahmed Ali";
        vm.Role = "Engineer";
        vm.Company = "Maswadda";
        vm.Email = "ahmed@example.com";
        await Run(vm.PersistCommand);
        Assert.True(vm.IsEditing);
        await Run(vm.DoneEditingCommand);
        Assert.False(vm.IsEditing);
        Assert.Equal("Engineer, Maswadda", vm.Subtitle);

        vm.CopyVCardCommand.Execute(null);
        Assert.StartsWith("BEGIN:VCARD\r\nVERSION:3.0", _clipboard.LastSetText, StringComparison.Ordinal);
        Assert.Contains("FN:Ahmed Ali", _clipboard.LastSetText, StringComparison.Ordinal);

        vm.ExportVcfCommand.Execute(null);
        Assert.Equal(_clipboard.LastSetText, await File.ReadAllTextAsync(target));

        using var reloaded = Reload<ContactElementViewModel>(vm);
        Assert.Equal("Ahmed Ali", reloaded.Name);
        Assert.Equal("ahmed@example.com", reloaded.Email);
        Assert.Contains(reloaded.GetActions(Context()), a => a.Id == "contact.email");
    }

    // ------------------------------------------------------------------ helpers

    private ElementActionContext Context() => _board.Harness.Board.CreateActionContext();

    private static async Task Run(System.Windows.Input.ICommand command, object? parameter = null)
    {
        switch (command)
        {
            case AsyncRelayCommand async:
                await async.ExecuteAsync(parameter);
                break;
            default:
                command.Execute(parameter);
                break;
        }
    }

    private CanvasItem Item(Guid boardId, CanvasItemType type, string title, string? text, double x = 0, double y = 0)
    {
        ElementDefinition definition = ElementRegistry.Default.Get(type);
        return CanvasItem.Create(boardId, type, title, CanvasRect.Create(x, y, definition.DefaultSize.Width, definition.DefaultSize.Height),
            StorageMode.Inline, _now, textContent: text);
    }

    private CanvasItemViewModel Create(CanvasItemType type, string title, string? text, IServiceProvider? services = null, double x = 0, double y = 0) =>
        ElementRegistry.Default.CreateViewModel(
            Item(Guid.NewGuid(), type, title, text, x, y),
            new ElementServices(_vault, _bus, _notifications, NullLogger.Instance, WithDefaults(services)));

    private T Create<T>(CanvasItemType type, string? text, IServiceProvider? services = null, double x = 0, double y = 0)
        where T : CanvasItemViewModel =>
        Assert.IsType<T>(Create(type, type.ToString(), text, services, x, y));

    /// <summary>Rebuilds the card from the text it saved (what a reload from SQLite does).</summary>
    private T Reload<T>(CanvasItemViewModel vm)
        where T : CanvasItemViewModel
    {
        CanvasItem copy = CanvasItem.Create(vm.BoardId, vm.ItemType, vm.Title, CanvasRect.Create(vm.X, vm.Y, vm.Width, vm.Height),
            StorageMode.Inline, _now, textContent: vm.TextContent);
        return Assert.IsType<T>(ElementRegistry.Default.CreateViewModel(copy, new ElementServices(_vault, _bus, _notifications, NullLogger.Instance, WithDefaults(null))));
    }

    private DictionaryServiceProvider WithDefaults(IServiceProvider? services) =>
        new DictionaryServiceProvider(services).Add<IClipboardPort>(_clipboard).Add<IShellLauncherPort>(_shell);
}

/// <summary>One real board shared by the tests that need an action context.</summary>
public sealed class ElementScreenBoardFixture : IAsyncLifetime
{
    public ElementBoardHarness Harness { get; private set; } = null!;

    public async Task InitializeAsync() => Harness = await ElementBoardHarness.CreateAsync();

    public async Task DisposeAsync() => await Harness.DisposeAsync();
}
