using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>View-model behaviour of the Secret, Table, Ink, Mermaid and LaTeX element screens.</summary>
public sealed class D1ElementScreensTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaNewElementTests_{Guid.NewGuid():N}");
    private readonly FakeVaultStorageService _vault;
    private readonly InlineUiDeliveryBus _bus = new();
    private readonly RecordingNotificationCenter _notifications = new();
    private readonly Guid _boardId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public D1ElementScreensTests()
    {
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

    [Fact]
    public void Registry_RegistersEveryNewElement_InTheSlider_WithBodyTemplates()
    {
        CanvasItemType[] types =
        [
            CanvasItemType.Secret, CanvasItemType.Table, CanvasItemType.Ink,
            CanvasItemType.Mermaid, CanvasItemType.Latex, CanvasItemType.Timer
        ];

        foreach (CanvasItemType type in types)
        {
            ElementDefinition definition = Assert.IsAssignableFrom<ElementDefinition>(ElementRegistry.Default.Find(type));
            Assert.Contains(definition, ElementRegistry.Default.SliderEntries);
            Assert.False(string.IsNullOrWhiteSpace(definition.ResourceDictionaryPath));
            Assert.NotNull(definition.LoadCore(null));
            using CanvasItemViewModel vm = Create(type, definition.DisplayName, null);
            Assert.Same(definition, vm.Definition);
            Assert.False(string.IsNullOrWhiteSpace(vm.ToMarkdown()));
        }
    }

    // ------------------------------------------------------------------ Secret

    [Fact]
    public async Task Secret_IsEncryptedMaskedAndExcludedFromSearchAndAi_UntilAViewRevealsIt()
    {
        using SecretElementViewModel secret = CreateSecret(out FakeSecretClipboard _);

        await secret.SetValueAsync("hunter2");

        Assert.DoesNotContain("hunter2", secret.TextContent);
        Assert.True(secret.HasValue);
        Assert.Equal(SecretElementCore.Mask, secret.MaskedValue);
        Assert.DoesNotContain("hunter2", secret.ToPlainText());
        Assert.DoesNotContain("hunter2", secret.ToMarkdown());
        Assert.Equal(string.Empty, secret.SearchText);
        Assert.Null(secret.AiContextText);

        // The card and the popup each reveal on their own; the value stays visible until both hide it.
        secret.AddRevealer();
        secret.AddRevealer();
        Assert.True(secret.IsRevealed);
        Assert.Equal("hunter2", secret.RevealedText);
        Assert.Contains("hunter2", secret.ToMarkdown());
        Assert.DoesNotContain("hunter2", secret.ToPlainText());

        secret.RemoveRevealer();
        Assert.True(secret.IsRevealed);
        secret.RemoveRevealer();
        Assert.False(secret.IsRevealed);
        Assert.DoesNotContain("hunter2", secret.ToMarkdown());
    }

    [Fact]
    public async Task Secret_TakesAPaste_AndNeverReplacesAStoredValueUnasked()
    {
        using SecretElementViewModel secret = CreateSecret(out FakeSecretClipboard clipboard);
        secret.BeginSetValue();
        Assert.False(await secret.PasteAsync());

        await clipboard.SetSensitiveTextAsync("hunter2\r\n");
        Assert.True(await secret.PasteAsync());
        Assert.False(secret.IsEditingValue);
        Assert.DoesNotContain("hunter2", secret.TextContent);

        await clipboard.SetSensitiveTextAsync("other");
        Assert.True(await secret.PasteAsync());
        Assert.True(secret.IsEditingValue);
        secret.AddRevealer();
        Assert.Equal("hunter2", secret.RevealedText);
        secret.RemoveRevealer();
    }

    [Fact]
    public void PasswordBox_KeepsItsKeys_AsEveryTextBoxDoes()
    {
        HiddenDesktop.Run(() =>
        {
            Assert.True(VisualTreeQueries.IsTextInput(new PasswordBox()));
            Assert.True(VisualTreeQueries.IsTextInput(new TextBox()));
            Assert.False(VisualTreeQueries.IsTextInput(new Button()));
            return Task.CompletedTask;
        });

        Assert.Null(ShortcutCatalog.Resolve(Key.V, ModifierKeys.Control, isTyping: true, inCardEditor: true, hasSelection: true));
        Assert.Null(ShortcutCatalog.Resolve(Key.Delete, ModifierKeys.None, isTyping: true, inCardEditor: true, hasSelection: true));
    }

    [Fact]
    public async Task Secret_NeverReachesTheSearchIndexOrAiContext_EvenWhileRevealed()
    {
        // The hybrid search index and AI context read stored cards through E1's ElementPlainTextPort and SearchableText;
        // a Secret contributes nothing there (not even its title), revealed or not.
        using SecretElementViewModel secret = CreateSecret(out FakeSecretClipboard _);
        await secret.SetValueAsync("hunter2");
        var port = new ElementPlainTextPort(ElementRegistry.Default);

        foreach (bool revealed in new[] { false, true })
        {
            if (revealed)
            {
                secret.AddRevealer();
            }

            Assert.Equal(string.Empty, port.PlainTextOf(secret.Model));
            Assert.Equal(string.Empty, Maswadda.Ai.Idrak.Search.SearchableText.For(secret.Model, port));
            Assert.Equal(string.Empty, Maswadda.Ai.Idrak.Search.SearchableText.For(secret.Model));
            Assert.Equal(string.Empty, secret.SearchText);
            Assert.Null(secret.AiContextText);
            Assert.DoesNotContain("hunter2", secret.Model.TextContent ?? string.Empty);
        }

        secret.RemoveRevealer();
    }

    [Fact]
    public async Task Secret_Copy_KeepsValueOutOfHistory_AndClearsTheClipboardOnlyIfItStillHoldsTheSecret()
    {
        using SecretElementViewModel secret = CreateSecret(out FakeSecretClipboard clipboard);
        await secret.SetValueAsync("s3cr3t");

        secret.CopyValueCommand.Execute(null);
        Assert.Equal("s3cr3t", clipboard.Text);
        Assert.True(clipboard.WasSensitive);
        clipboard.ReleaseDelay();
        Assert.Null(clipboard.Text);
        Assert.Equal("Clipboard cleared.", secret.StatusText);

        secret.CopyValueCommand.Execute(null);
        clipboard.Text = "something the user copied later";
        clipboard.ReleaseDelay();
        Assert.Equal("something the user copied later", clipboard.Text);
    }

    // ------------------------------------------------------------------ Table

    [Fact]
    public void Table_TabPastTheLastCell_AddsARow_AndFocusesItsFirstCell()
    {
        using TableElementViewModel table = Assert.IsType<TableElementViewModel>(Create(CanvasItemType.Table, "Table", null));
        Assert.Equal(3, table.Rows.Count);

        TableCellPosition next = table.Navigate(new TableCellPosition(2, 2), TableNavigation.Next);

        Assert.Equal(new TableCellPosition(3, 0), next);
        Assert.Equal(4, table.Rows.Count);
        Assert.Equal(new TableCellPosition(3, 0), table.CurrentCell);
        Assert.Equal(1, table.Rows[3].Cells[0].FocusToken);

        TableCellPosition up = table.Navigate(next, TableNavigation.Up);
        Assert.Equal(new TableCellPosition(2, 0), up);
        Assert.Equal(4, table.Rows.Count);
    }

    [Fact]
    public void Table_PastingTsv_FillsAndGrowsTheGrid_SingleCellTextIsLeftToTheEditor()
    {
        using TableElementViewModel table = Assert.IsType<TableElementViewModel>(Create(CanvasItemType.Table, "Table", null));

        Assert.False(table.TryPaste(new TableCellPosition(1, 0), "just one value"));
        Assert.True(table.TryPaste(new TableCellPosition(1, 1), "a\tb\tc\nd\te\tf\ng\th\ti"));

        Assert.Equal(4, table.RowCount);
        Assert.Equal(4, table.ColumnCount);
        Assert.Equal("a", table.GetCellText(1, 1));
        Assert.Equal("i", table.GetCellText(3, 3));
        Assert.Equal("i", table.Rows[3].Cells[3].Text);
        Assert.Contains("\"i\"", table.TextContent);
    }

    [Fact]
    public void Table_CopyWithFormat_IsAMarkdownTable_WithNumericColumnsRightAligned()
    {
        string stored = TableElementCore.FromDelimited("Item,Price\nTea,3.50\nCake,\"1,250\"", firstRowIsHeader: true).Save();
        using TableElementViewModel table = Assert.IsType<TableElementViewModel>(Create(CanvasItemType.Table, "Prices", stored));

        string markdown = table.ToMarkdown();

        Assert.StartsWith("## Prices\n\n| Item | Price |\n| --- | ---: |", markdown);
        Assert.Contains("| Cake | 1,250 |", markdown);
        Assert.True(table.Rows[1].Cells[1].IsNumeric);
        Assert.False(table.Rows[1].Cells[0].IsNumeric);
        Assert.False(table.Rows[0].Cells[1].IsNumeric);
    }

    [Fact]
    public void MarkdownBlocks_Table_WritesAlignmentMarkers_AndDetectsNumberColumns()
    {
        string table = MarkdownBlocks.Table(
            ["L", "C", "R", "N"],
            [["a", "b", "1", "x"]],
            [MarkdownAlignment.Left, MarkdownAlignment.Center, MarkdownAlignment.Right]);
        Assert.Contains("| :--- | :---: | ---: | --- |", table);

        IReadOnlyList<MarkdownAlignment> alignments = MarkdownBlocks.NumericRightAlignments(
            [["12", "x", "", "$4"], ["-3.5", "7", "", "40%"]], 4);
        Assert.Equal([MarkdownAlignment.Right, MarkdownAlignment.Default, MarkdownAlignment.Default, MarkdownAlignment.Right], alignments);
        Assert.False(MarkdownBlocks.IsNumericCell("v2"));
        Assert.True(MarkdownBlocks.IsNumericCell("1,250.00"));
    }

    [Fact]
    public async Task Table_CellEdits_AreSavedThroughTheCore()
    {
        using TableElementViewModel table = Assert.IsType<TableElementViewModel>(Create(CanvasItemType.Table, "Table", null));
        table.Rows[1].Cells[0].Text = "Edited";
        table.HasHeaderRow = false;
        await table.CommitEditsAsync();

        TableElementCore saved = TableElementCore.Load(table.TextContent);
        Assert.Equal("Edited", saved.GetCell(1, 0));
        Assert.False(saved.HasHeaderRow);
        Assert.False(table.Rows[0].IsHeader);
    }

    // ------------------------------------------------------------------ Ink

    [Fact]
    public void Ink_EraserRemovesTouchedStrokes_ClearCanBeUndone_AndStrokesPersist()
    {
        InkElementCore core = new();
        core.AddStroke([new InkPoint(10, 10), new InkPoint(60, 10)]);
        core.AddStroke([new InkPoint(10, 80), new InkPoint(60, 80)]);
        using InkElementViewModel ink = Assert.IsType<InkElementViewModel>(Create(CanvasItemType.Ink, "Sketch", core.Save()));
        Assert.Equal(2, ink.Strokes.Count);

        Assert.Equal(0, ink.EraseAt(new InkPoint(200, 200)));
        Assert.Equal(1, ink.EraseAt(new InkPoint(30, 12)));
        Assert.Single(ink.Strokes);
        ink.EndEraseCommand.Execute(null);
        Assert.Single(InkElementCore.Load(ink.TextContent).Strokes);

        // A stroke drawn on the surface lands in the core and is saved.
        ink.Strokes.Add(new Stroke(new StylusPointCollection([new StylusPoint(5, 5), new StylusPoint(40, 40)]), new DrawingAttributes()));
        Assert.Equal(2, InkElementCore.Load(ink.TextContent).Strokes.Count);

        ink.ClearCommand.Execute(null);
        Assert.True(ink.IsEmpty);
        Assert.True(ink.CanUndoClear);
        ink.UndoClearCommand.Execute(null);
        Assert.Equal(2, ink.StrokeCount);
        Assert.Equal(2, InkElementCore.Load(ink.TextContent).Strokes.Count);
        Assert.StartsWith("<svg", ink.ToSvg());
    }

    [Fact]
    public async Task Ink_ExportsSvgAndPng_ThroughTheSharedFilePicker()
    {
        InkElementCore core = new();
        core.AddStroke([new InkPoint(10, 10), new InkPoint(60, 40)]);
        string svgPath = Path.Combine(_tempRoot, "sketch.svg");
        FakeElementFilePicker picker = new(svgPath);
        using InkElementViewModel ink = Assert.IsType<InkElementViewModel>(
            Create(CanvasItemType.Ink, "Sketch", core.Save(), new DictionaryServiceProvider().Add<IElementFilePicker>(picker)));

        ink.ExportSvgCommand.Execute(null);
        await Eventually.WrittenAsync(svgPath);

        Assert.StartsWith("<svg", File.ReadAllText(svgPath));
        Assert.Equal("Sketch.svg", Assert.Single(picker.Requests).FileName);
    }

    [Fact]
    public void Ink_ToolSelection_UpdatesDrawingAttributesAndEditingMode()
    {
        using InkElementViewModel ink = Assert.IsType<InkElementViewModel>(Create(CanvasItemType.Ink, "Sketch", null));

        ink.SelectHighlighterCommand.Execute("#4ADE80");
        Assert.True(ink.IsHighlighter);
        Assert.True(ink.DrawingAttributes.IsHighlighter);

        ink.SelectEraserCommand.Execute(null);
        Assert.True(ink.IsEraser);
        Assert.Equal(System.Windows.Controls.InkCanvasEditingMode.None, ink.EditingMode);

        ink.SelectPenCommand.Execute("#DC2626");
        Assert.Equal(System.Windows.Controls.InkCanvasEditingMode.Ink, ink.EditingMode);
        Assert.Equal("#DC2626", InkElementCore.Load(ink.TextContent).Data.PenColor);
    }

    // ------------------------------------------------------------------ Mermaid

    [Fact]
    public void Mermaid_RenderErrors_ShowLineAndColumn_AndASuccessfulRenderClearsThem()
    {
        using MermaidElementViewModel mermaid = Assert.IsType<MermaidElementViewModel>(Create(CanvasItemType.Mermaid, "Flow", null));

        mermaid.ApplyRenderMessage("{\"type\":\"error\",\"message\":\"Parse error on line 3, column 7:\\n...A --> \\n---^\"}");
        Assert.Equal(3, mermaid.ErrorLine);
        Assert.Equal(7, mermaid.ErrorColumn);
        Assert.StartsWith("Line 3, column 7: Parse error", mermaid.ProblemText);
        Assert.False(mermaid.ProblemIsWarning);

        mermaid.ApplyRenderMessage("{\"type\":\"rendered\",\"width\":320,\"height\":180}");
        Assert.Null(mermaid.RenderError);
        Assert.Null(mermaid.ProblemText);
        Assert.Equal(320, mermaid.PreviewWidth);

        mermaid.ApplyRenderMessage("not json");
        Assert.Equal("The diagram could not be rendered.", mermaid.RenderError);
    }

    [Fact]
    public async Task Mermaid_TemplatesViewModeAndRenderer_WorkThroughTheCore()
    {
        using MermaidElementViewModel mermaid = Assert.IsType<MermaidElementViewModel>(Create(CanvasItemType.Mermaid, "Flow", null));
        List<string> rendered = [];
        mermaid.UseRenderer((source, _, _, _) =>
        {
            rendered.Add(source);
            return Task.FromResult(new MermaidRenderResult(null, 100, 50, new MermaidRenderMessage(MermaidRenderMessageKind.Rendered, null, 100, 50, null)));
        });

        mermaid.ApplyTemplateCommand.Execute("Sequence");
        Assert.StartsWith("sequenceDiagram", mermaid.Source);
        Assert.True(mermaid.CanUndoTemplate);
        Assert.Equal("```mermaid", mermaid.ToMarkdown().Split('\n')[2]);
        mermaid.UndoTemplateCommand.Execute(null);
        Assert.Equal(MermaidElementCore.DefaultSource, mermaid.Source);

        mermaid.SetViewModeCommand.Execute("Split");
        Assert.True(mermaid.IsSplitMode && mermaid.IsSourceVisible && mermaid.IsPreviewVisible);
        Assert.Equal(MermaidViewMode.Split, MermaidElementCore.Load(mermaid.TextContent).ViewMode);

        await mermaid.RenderAsync();
        Assert.Equal(MermaidElementCore.DefaultSource, rendered[^1]);
        Assert.Null(mermaid.RenderError);

        // An empty source is a card nobody wrote in yet, not a mistake.
        mermaid.Source = string.Empty;
        await mermaid.RenderAsync();
        Assert.False(mermaid.HasProblem);
        Assert.Equal(MermaidElementCore.DefaultSource, rendered[^1]);
    }

    // ------------------------------------------------------------------ LaTeX

    [Fact]
    public void Latex_Validation_ReportsLineAndColumn_AndTheCardKeepsTheLastValidFormula()
    {
        Assert.Empty(LatexElementViewModel.ValidateFormula(@"e^{i\pi} + 1 = 0"));
        ElementDiagnostic open = Assert.Single(LatexElementViewModel.ValidateFormula("x +\n\\frac{a}{"));
        Assert.Equal((2, 9), (open.Line, open.Column));
        ElementDiagnostic unknown = Assert.Single(LatexElementViewModel.ValidateFormula(@"a + \foo{x}"));
        Assert.Equal((1, 5), (unknown.Line, unknown.Column));
        Assert.Contains(@"\foo", unknown.Message);

        using LatexElementViewModel latex = Assert.IsType<LatexElementViewModel>(Create(CanvasItemType.Latex, "Euler", null));
        Assert.Equal(LatexElementCore.DefaultSource, latex.RenderedFormula);
        latex.Source = @"\frac{1}{";
        Assert.True(latex.HasErrors);
        Assert.StartsWith("Line 1, column 9:", latex.ProblemText);
        Assert.Equal(LatexElementCore.DefaultSource, latex.RenderedFormula);
        latex.Source = @"\frac{1}{2}";
        Assert.False(latex.HasErrors);
        Assert.Equal(@"\frac{1}{2}", latex.RenderedFormula);
    }

    [Fact]
    public void Latex_DisplayToggleFontSizeAndCopyAsLatex()
    {
        FakeClipboardPort clipboard = new();
        using LatexElementViewModel latex = Assert.IsType<LatexElementViewModel>(
            Create(CanvasItemType.Latex, "Euler", null, new DictionaryServiceProvider().Add<IClipboardPort>(clipboard)));

        latex.CopyAsLatexCommand.Execute(null);
        Assert.Equal("\\[\n" + LatexElementCore.DefaultSource + "\n\\]", clipboard.LastSetText);

        latex.ToggleDisplayModeCommand.Execute(null);
        Assert.False(latex.IsDisplayMode);
        Assert.Equal(System.Windows.HorizontalAlignment.Left, latex.FormulaAlignment);
        latex.CopyAsLatexCommand.Execute(null);
        Assert.Equal("\\(" + LatexElementCore.DefaultSource + "\\)", clipboard.LastSetText);

        latex.IncreaseFontSizeCommand.Execute(null);
        Assert.Equal(LatexElementCore.DefaultFontSize + 2, LatexElementCore.Load(latex.TextContent).Data.FontSize);
        Assert.Contains("$" + LatexElementCore.DefaultSource + "$", latex.ToMarkdown());
    }

    // ------------------------------------------------------------------ helpers

    private SecretElementViewModel CreateSecret(out FakeSecretClipboard clipboard)
    {
        SecretElementViewModel secret = Assert.IsType<SecretElementViewModel>(Create(CanvasItemType.Secret, "API key", null));
        FakeSecretClipboard fake = new();
        secret.UseServices(new ReversingProtector(), fake, fake.DelayAsync);
        clipboard = fake;
        return secret;
    }

    private CanvasItemViewModel Create(CanvasItemType type, string title, string? text, IServiceProvider? appServices = null) =>
        ElementRegistry.Default.CreateViewModel(
            CanvasItem.Create(_boardId, type, title, CanvasRect.Create(10, 20, 400, 300), StorageMode.Inline, _now, textContent: text, zIndex: 3),
            new ElementServices(_vault, _bus, _notifications, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, appServices));

    /// <summary>A reversible stand-in for DPAPI (the stored text must not contain the value).</summary>
    private sealed class ReversingProtector : ISecretProtector
    {
        public string Scheme => "test-reverse";

        public string Protect(string plaintext) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new string(plaintext.Reverse().ToArray())));

        public string Unprotect(string protectedValue) => new(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue)).Reverse().ToArray());
    }

    private sealed class FakeSecretClipboard : ISecretClipboard
    {
        private TaskCompletionSource? _delay;

        public string? Text { get; set; }

        public bool WasSensitive { get; private set; }

        public Task SetSensitiveTextAsync(string text)
        {
            Text = text;
            WasSensitive = true;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync() => Task.FromResult(Text);

        public Task ClearAsync()
        {
            Text = null;
            return Task.CompletedTask;
        }

        public Task DelayAsync(TimeSpan delay, CancellationToken ct)
        {
            _delay = new TaskCompletionSource();
            ct.Register(() => _delay.TrySetCanceled());
            return _delay.Task;
        }

        public void ReleaseDelay() => _delay?.TrySetResult();
    }
}
