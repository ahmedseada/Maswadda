using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// The Code element: the gutter follows wrapped lines (D05), Check Syntax per language (D21), the "Default (Settings)"
/// line-number label, Repair JSON (G's port, approved before it replaces text) and the Jinja Template mode.
/// </summary>
public sealed class CodeElementTests
{
    // ------------------------------------------------------------------ gutter (D05)

    [Fact]
    public void Gutter_WithoutWrapping_NumbersEveryLogicalLine()
    {
        Assert.Equal("1", CodeGutterLayout.Build(null));
        Assert.Equal("1\n2\n3", CodeGutterLayout.Build("a\nb\nc"));
        Assert.Equal("1\n2", CodeGutterLayout.Build("a\r\n"));
    }

    [Fact]
    public void Gutter_WithWrapping_LeavesContinuationRowsBlank_SoNumbersStayLevel()
    {
        // "first line that wraps" takes rows 0-2, "second" row 3, "third wraps" rows 4-5, then an empty last line.
        const string text = "first line that wraps\nsecond\nthird wraps\n";
        int[] rows = [0, 6, 11, 22, 29, 35, 41];

        Assert.Equal("1\n\n\n2\n3\n\n4", CodeGutterLayout.Build(text, rows));
    }

    [Fact]
    public void Gutter_WithWrapping_HandlesBlankLinesAndOutOfRangeRows()
    {
        Assert.Equal("1\n2\n3", CodeGutterLayout.Build("a\n\nb", [0, 2, 3]));
        Assert.Equal("1\n", CodeGutterLayout.Build("abc", [0, 99]));
        Assert.Equal("1\n2", CodeGutterLayout.Build("x\ny", []));
    }

    // ------------------------------------------------------------------ Check Syntax per language (D21)

    [Theory]
    [InlineData("csharp", CodeCheckLanguage.CSharp)]
    [InlineData("", CodeCheckLanguage.CSharp)]
    [InlineData("C#", CodeCheckLanguage.CSharp)]
    [InlineData("json", CodeCheckLanguage.Json)]
    [InlineData("YML", CodeCheckLanguage.Yaml)]
    [InlineData("py", CodeCheckLanguage.Python)]
    [InlineData("typescript", CodeCheckLanguage.JavaScript)]
    [InlineData("markdown", CodeCheckLanguage.None)]
    [InlineData("md", CodeCheckLanguage.None)]
    [InlineData("jinja", CodeCheckLanguage.None)]
    [InlineData("sql", CodeCheckLanguage.None)]
    public void EachLanguage_GetsItsOwnChecker_AndMarkdownGetsNone(string language, CodeCheckLanguage expected) =>
        Assert.Equal(expected, CodeLanguages.CheckerFor(language));

    [Fact]
    public void Json_ReportsTheFirstErrorWithLineAndColumn()
    {
        Assert.True(LightSyntaxChecker.CheckJson("{\"a\": [1, 2], \"b\": null}").IsValid);

        CodeSyntaxCheckResult bad = LightSyntaxChecker.CheckJson("{\n  \"a\": 1,\n}");
        Assert.False(bad.IsValid);
        CodeDiagnostic error = Assert.Single(bad.Diagnostics);
        Assert.Equal(3, error.Line);
        Assert.Contains("JSON parser", bad.Summary);
        Assert.False(LightSyntaxChecker.CheckJson("  ").IsValid);
    }

    [Fact]
    public void Yaml_ReportsParserErrors()
    {
        Assert.True(LightSyntaxChecker.CheckYaml("name: Maswadda\nitems:\n  - a\n  - b\n").IsValid);
        CodeSyntaxCheckResult bad = LightSyntaxChecker.CheckYaml("key: [1, 2\nother: 3\n");
        Assert.False(bad.IsValid);
        Assert.True(bad.Diagnostics[0].Line >= 1);
    }

    [Fact]
    public void Python_FindsMissingColons_IndentErrors_BracketsAndStrings()
    {
        Assert.True(LightSyntaxChecker.CheckPython(
            "def add(a: int, b: int) -> int:\n    total = {'x': a,\n             'y': b}\n    return a + b  # done\n\nclass A: pass\n").IsValid);

        // A method body pasted on its own (uniformly indented) is still checkable.
        Assert.True(LightSyntaxChecker.CheckPython("    if x:\n        y = 1\n    else:\n        y = 2\n").IsValid);

        CodeSyntaxCheckResult colon = LightSyntaxChecker.CheckPython("if x > 1\n    print(x)\n");
        Assert.Contains(colon.Diagnostics, d => d.Id == "PY-COLON" && d.Line == 1);

        CodeSyntaxCheckResult indent = LightSyntaxChecker.CheckPython("x = 1\n    y = 2\n");
        Assert.Contains(indent.Diagnostics, d => d.Id == "PY-INDENT" && d.Line == 2);

        CodeSyntaxCheckResult block = LightSyntaxChecker.CheckPython("for i in range(3):\nprint(i)\n");
        Assert.Contains(block.Diagnostics, d => d.Message.Contains("Expected an indented block", StringComparison.Ordinal));

        CodeSyntaxCheckResult bracket = LightSyntaxChecker.CheckPython("print((1, 2)\n");
        Assert.Contains(bracket.Diagnostics, d => d.Id == "BRACKET");

        CodeSyntaxCheckResult text = LightSyntaxChecker.CheckPython("s = 'open\n");
        Assert.Contains(text.Diagnostics, d => d.Id == "PY-STRING");

        Assert.True(LightSyntaxChecker.CheckPython("doc = \"\"\"multi\nline: (not code\n\"\"\"\n").IsValid);
    }

    [Fact]
    public void JavaScript_ChecksBracketsStringsCommentsTemplatesAndRegexes()
    {
        Assert.True(LightSyntaxChecker.CheckJavaScript(
            "const re = /[)}]+/g;\nconst s = `a ${b ? '}' : `${c}`} z`;\n/* (unbalanced in comment */\nfunction f(x) { return x / 2; }\n").IsValid);

        Assert.Contains(LightSyntaxChecker.CheckJavaScript("function f() {\n  return [1, 2);\n}").Diagnostics, d => d.Id == "BRACKET" && d.Line == 2);
        Assert.Contains(LightSyntaxChecker.CheckJavaScript("const a = 'oops;\n").Diagnostics, d => d.Id == "JS-STRING");
        Assert.Contains(LightSyntaxChecker.CheckJavaScript("let t = `never closed").Diagnostics, d => d.Id == "JS-TEMPLATE");
        Assert.Contains(LightSyntaxChecker.CheckJavaScript("/* open comment").Diagnostics, d => d.Id == "JS-COMMENT");
    }

    [Fact]
    public async Task Card_ChecksWithItsLanguage_HidesTheCheckForMarkdown_AndSaysDefaultSettings()
    {
        var verifier = new RecordingVerifier();
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(syntaxVerifier: verifier);
        await fixture.LoadPadAsync("Code",
            Code("py", "python", "if x\n    pass\n"),
            Code("md", "markdown", "# Title\n\n- item"),
            Code("cs", "csharp", "class A {}"));
        BoardViewModel board = fixture.Board;
        CodeElementViewModel py = Card(fixture, "py");
        CodeElementViewModel md = Card(fixture, "md");
        CodeElementViewModel cs = Card(fixture, "cs");

        // Python runs the Python check, never the C# verifier.
        board.SelectItem(py, additive: false);
        Assert.True(board.VerifyPrimaryCodeSyntaxCommand.CanExecute(null));
        await ((AsyncRelayCommand)board.VerifyPrimaryCodeSyntaxCommand).ExecuteAsync(null);
        Assert.Equal(0, verifier.Calls);
        Assert.False(py.IsSyntaxValid);
        Assert.Contains("Python", py.SyntaxStatusText);
        Assert.Equal("Python", py.LanguageName);

        // Markdown: no check at all (button hidden, command disabled, no action).
        board.SelectItem(md, additive: false);
        Assert.False(md.CanCheckSyntax);
        Assert.False(board.VerifyPrimaryCodeSyntaxCommand.CanExecute(null));
        Assert.DoesNotContain(md.GetActions(board.CreateActionContext()), a => a.Id == "code.verifySyntax");
        Assert.True(md.IsMarkdown);

        // C# still uses the Roslyn verifier.
        board.SelectItem(cs, additive: false);
        await ((AsyncRelayCommand)board.VerifyPrimaryCodeSyntaxCommand).ExecuteAsync(null);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal("Check C# Syntax", cs.GetActions(board.CreateActionContext()).Single(a => a.Id == "code.verifySyntax").Label);

        // The per-card line-number label and menu say "Default (Settings)".
        Assert.Equal("Line #: Default (Settings)", cs.CodeLineNumbersOverrideLabel);
        ActionDescriptor lineNumbers = cs.GetActions(board.CreateActionContext()).Single(a => a.Id == "code.lineNumbers");
        Assert.Equal("Default (Settings)", lineNumbers.Children[0].Label);
        Assert.DoesNotContain("Inherit", string.Join(' ', cs.GetActions(board.CreateActionContext()).Select(a => a.Label + a.ToolTip)));
    }

    // ------------------------------------------------------------------ Repair JSON (G's IJsonRepairPort)

    [Fact]
    public async Task RepairJson_UsesThePort_ReplacesTheTextOnceApproved_AndSavesIt()
    {
        var repair = new FakeJsonRepair();
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(jsonRepair: repair);
        await fixture.LoadPadAsync("Json", Code("json", "json", "{\"a\": 1,}"), Code("cs", "csharp", "x"));
        CodeElementViewModel json = Card(fixture, "json");
        ElementActionContext context = fixture.Board.CreateActionContext();

        Assert.Contains(json.GetActions(context, ActionPlacement.Popover), a => a.Id == "code.repairJson");
        Assert.DoesNotContain(Card(fixture, "cs").GetActions(context), a => a.Id == "code.repairJson");

        await json.RepairJsonAsync();
        Assert.Equal("{\"a\": 1,}", repair.LastInput);
        Assert.Equal("{\n  \"a\": 1\n}", json.TextContent);
        Assert.Equal("{\n  \"a\": 1\n}", (await fixture.Items.GetByIdAsync(json.Id))!.TextContent);
        Assert.True(json.IsSyntaxValid);
    }

    // ------------------------------------------------------------------ Jinja Template mode (G's ITemplateRenderPort)

    [Fact]
    public async Task Template_RendersConnectedCards_IntoOneLinkedOutputCard_ReusedOnRerender()
    {
        var renderer = new FakeTemplateRenderer();
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(templates: renderer);
        await fixture.LoadPadAsync("Templates",
            Code("Minutes", "jinja", "{% for c in cards %}{{ c.title }}{% endfor %}"),
            pad => CanvasItem.Create(pad, CanvasItemType.TaskList, "Todo", CanvasRect.Create(0, 400, 300, 200), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: "[x] Ship\n[ ] Test"));
        BoardViewModel board = fixture.Board;
        CodeElementViewModel template = Card(fixture, "Minutes");
        CanvasItemViewModel todo = board.Items.Single(i => i.Title == "Todo");
        await board.ConnectCardsAsync(todo, template);

        Assert.True(template.IsJinja);
        Assert.False(template.CanCheckSyntax);
        Assert.Contains(template.GetActions(board.CreateActionContext(), ActionPlacement.Popover), a => a.Id == "code.renderTemplate");

        await template.RenderTemplateAsync();
        Assert.Equal(1, renderer.Renders);
        var cards = Assert.IsAssignableFrom<IReadOnlyList<object?>>(renderer.LastVariables!["cards"]);
        var card = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(cards));
        Assert.Equal("Todo", card["title"]);
        Assert.Equal(2, Assert.IsAssignableFrom<IReadOnlyList<object?>>(renderer.LastVariables["tasks"]).Count);

        Guid outputId = Assert.NotNull(template.TemplateOutputId);
        CodeElementViewModel output = Assert.IsType<CodeElementViewModel>(board.Items.Single(i => i.Id == outputId));
        Assert.Equal("rendered: Todo", output.TextContent);
        Assert.True(output.IsMarkdown);
        Assert.Contains(board.Connections, c => c.Source.Id == template.Id && c.Target.Id == outputId);
        Assert.Equal(outputId.ToString("D"), CardMetadata.Parse((await fixture.Items.GetByIdAsync(template.Id))!.Metadata).GetText(CodeElementViewModel.TemplateOutputKey));

        // Re-render writes into the same card (the output card is not a source).
        renderer.Prefix = "again: ";
        await template.RenderTemplateAsync();
        Assert.Equal(3, board.Items.Count);
        Assert.Equal("again: Todo", output.TextContent);

        // A template error is shown on the card and nothing is written.
        renderer.Fail = "line 1: unexpected end of template";
        await template.RenderTemplateAsync();
        Assert.False(template.IsSyntaxValid);
        Assert.Contains("unexpected end", template.SyntaxStatusText);
        Assert.Equal("again: Todo", output.TextContent);
    }

    [Fact]
    public async Task TemplateMode_TogglesTheLanguage_AndOffersAnExampleWhenEmpty()
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(templates: new FakeTemplateRenderer());
        await fixture.LoadPadAsync("Modes", Code("Note", "markdown", string.Empty));
        CodeElementViewModel card = Card(fixture, "Note");

        await ((AsyncRelayCommand)card.ToggleTemplateModeCommand).ExecuteAsync(null);
        Assert.True(card.IsJinja);
        Assert.Equal("jinja", (await fixture.Items.GetByIdAsync(card.Id))!.CodeLanguage);
        Assert.True(card.ShowJinjaEmptyState);

        await ((AsyncRelayCommand)card.InsertTemplateExampleCommand).ExecuteAsync(null);
        Assert.Contains("{% for card in cards %}", card.TextContent);
        Assert.False(card.ShowJinjaEmptyState);
    }

    private static Func<Guid, CanvasItem> Code(string title, string language, string text) => boardId =>
        CanvasItem.Create(boardId, CanvasItemType.Code, title, CanvasRect.Create(0, 0, 380, 240), StorageMode.Inline, DateTimeOffset.UtcNow,
            textContent: text, codeLanguage: language);

    private static CodeElementViewModel Card(SqliteBoardFixture fixture, string title) =>
        Assert.IsType<CodeElementViewModel>(fixture.Board.Items.Single(i => i.Title == title));

    private sealed class RecordingVerifier : ICodeSyntaxVerifierPort
    {
        public int Calls { get; private set; }

        public CodeSyntaxCheckResult VerifyCSharpSyntax(string code)
        {
            Calls++;
            return new CodeSyntaxCheckResult(true, 0, 0, "No C# syntax errors.", [], []);
        }
    }

    private sealed class FakeJsonRepair : IJsonRepairPort
    {
        public string? LastInput { get; private set; }

        public bool IsValidJson(string text) => LightSyntaxChecker.CheckJson(text).IsValid;

        public JsonRepairOutcome Repair(string text, bool indent = true)
        {
            LastInput = text;
            return new JsonRepairOutcome(true, true, "{\n  \"a\": 1\n}");
        }
    }

    private sealed class FakeTemplateRenderer : ITemplateRenderPort
    {
        public int Renders { get; private set; }

        public IReadOnlyDictionary<string, object?>? LastVariables { get; private set; }

        public string Prefix { get; set; } = "rendered: ";

        public string? Fail { get; set; }

        public TemplateRenderOutcome Validate(string template) =>
            Fail is null ? new TemplateRenderOutcome(true, string.Empty) : new TemplateRenderOutcome(false, string.Empty, Fail);

        public TemplateRenderOutcome Render(string template, IReadOnlyDictionary<string, object?> variables)
        {
            Renders++;
            LastVariables = variables;
            var cards = (IEnumerable<object?>)variables["cards"]!;
            string titles = string.Join(",", cards.Cast<IReadOnlyDictionary<string, object?>>().Select(c => c["title"]));
            return new TemplateRenderOutcome(true, Prefix + titles);
        }
    }
}
