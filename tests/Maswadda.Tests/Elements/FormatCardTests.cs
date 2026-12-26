using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;
using DataFormat = Maswadda.Application.Elements.DataFormat;

namespace Maswadda.Tests.Elements;

/// <summary>Format in the header of a card: only the layout changes, twice is the same as once, and one undo brings the text back.</summary>
public sealed class FormatCardTests : IAsyncLifetime
{
    private readonly FakeRunner _runner = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private BoardViewModel Pad => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock).Add(new CodeToolFormatter(_runner)));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Theory]
    [InlineData(CanvasItemType.Text, null, "one  \n\n\n\ntwo ,  three {{name}}\t\n```\nkeep  \n\n\n```\nسطر   \n\n", "one\n\ntwo ,  three {{name}}\n```\nkeep  \n\n\n```\nسطر")]
    [InlineData(CanvasItemType.Text, null, "a \r\n\r\n\r\nb ", "a\r\n\r\nb")]
    [InlineData(CanvasItemType.Code, "markdown", "# a \nline   \nnext \n\n\n- b", "# a\nline  \nnext\n\n- b")]
    [InlineData(CanvasItemType.Code, "json", """{"a":[1.50,{ }, [ ]],"b":"x  \u00e9 {{v}}","c":{{count}},"a":null}""", "{\n  \"a\": [\n    1.50,\n    {},\n    []\n  ],\n  \"b\": \"x  \\u00e9 {{v}}\",\n  \"c\": {{count}},\n  \"a\": null\n}")]
    [InlineData(CanvasItemType.Code, "xml", "<?xml version=\"1.0\" encoding=\"utf-8\"?><a k='1'><b>x <i>y</i> z</b><c>  </c><d><e/></d><!-- n --></a>", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<a k=\"1\">\n  <b>x <i>y</i> z</b>\n  <c>  </c>\n  <d>\n    <e />\n  </d>\n  <!-- n -->\n</a>")]
    [InlineData(CanvasItemType.Code, "html", "<div><p>{{who}}</p><p><b>a</b><i>b</i></p><ul><li>x</li></ul></div>", "<div>\n  <p>{{who}}</p>\n  <p><b>a</b><i>b</i></p>\n  <ul>\n    <li>x</li>\n  </ul>\n</div>")]
    [InlineData(CanvasItemType.Code, "java", "\n\nclass A {   \n  int a;\t\n}\n\n", "class A {\n  int a;\n}")]
    [InlineData(CanvasItemType.Code, "bash", "cat <<X   \nkeep   \nX\n\n", "cat <<X   \nkeep   \nX")]
    [InlineData(CanvasItemType.TaskList, null, "[ ]   Book {{city}}  \n\n  [x] a  b \n[ ] ", "[ ] Book {{city}}\n  [x] a  b")]
    [InlineData(CanvasItemType.BulletList, null, "one  \n\n two", "one\ntwo")]
    [InlineData(CanvasItemType.TreeView, null, "root \n  leaf  \n\n", "root\n  leaf")]
    [InlineData(CanvasItemType.Link, null, " https://example.com/a?b=1 ", "https://example.com/a?b=1")]
    public void ATextCard_IsTidied_Once_AndUndoIsExact(CanvasItemType type, string? language, string messy, string tidy) => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel card = await CardAsync(type, messy, language);
        await FormatAsync(card);
        Assert.Equal(tidy, (await StoredAsync(card)).TextContent);
        await AssertTidyAsync(card, messy);
        if (language == "json")
        {
            Assert.Equal(Values(messy), Values(tidy));
        }
        else if (language == "xml")
        {
            Assert.Equal(XDocument.Parse(messy).Root!.Value, XDocument.Parse(tidy).Root!.Value);
        }
    });

    [Theory]
    [InlineData(CanvasItemType.DataViewer, "source", """{"source":"{\"b\":1,\"a\":[2.0,\"x  y\"]}","format":"Json"}""", "{\n  \"b\": 1,\n  \"a\": [\n    2.0,\n    \"x  y\"\n  ]\n}")]
    [InlineData(CanvasItemType.DataViewer, "source", """{"source":"b:   1\na:\n    - x\n    - 'y'","format":"Yaml"}""", null)]
    [InlineData(CanvasItemType.ApiRequest, "body", """{"address":"http://h/{{p}}","bodyKind":1,"body":"{\"a\":{{n}}}","headers":[{"id":"1","name":"X-One ","value":" v"}]}""", "{\n  \"a\": {{n}}\n}")]
    [InlineData(CanvasItemType.Database, "query", """{"query":"\n\nSELECT *   \nFROM t \n\n"}""", "SELECT *\nFROM t")]
    [InlineData(CanvasItemType.Mermaid, "source", """{"source":"flowchart TD\nsubgraph s\nA[a  b] --> B \n        end\nB --> {{x}}"}""", "flowchart TD\n    subgraph s\n        A[a  b] --> B\n    end\n    B --> {{x}}")]
    [InlineData(CanvasItemType.Mermaid, "source", """{"source":"sequenceDiagram\nalt yes\nA->>B: hi\nelse no\nB->>A: ho\nend"}""", "sequenceDiagram\n    alt yes\n        A->>B: hi\n    else no\n        B->>A: ho\n    end")]
    [InlineData(CanvasItemType.Mermaid, "source", """{"source":"mindmap\n  root  \n    a"}""", "mindmap\n  root\n    a")]
    [InlineData(CanvasItemType.Latex, "source", """{"source":"  a   +  b \\text{ if   x }\\   c {{ v }}  "}""", """a + b \text{ if   x }\ c {{ v }}""")]
    [InlineData(CanvasItemType.Contact, "email", """{"name":" Sara  Ali ","phone":"+20 10 ","email":" s@x.org "}""", "s@x.org")]
    [InlineData(CanvasItemType.Table, "cells", """{"hasHeaderRow":true,"cells":[[" a ","b",""],["1 ","x  y",""],["","",""]]}""", """[["a","b"],["1","x  y"]]""")]
    [InlineData(CanvasItemType.ColorPalette, "swatches", """{"swatches":[{"id":"1","hex":"#abc","name":"n"}]}""", """[{"id":"1","hex":"#AABBCC","name":"n"}]""")]
    public void ACardWithParts_IsTidied_Once_AndUndoIsExact(CanvasItemType type, string part, string messy, string? tidy) => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel card = await CardAsync(type, messy);
        await FormatAsync(card);
        JsonNode stored = JsonNode.Parse((await StoredAsync(card)).TextContent!)!;
        if (tidy is not null)
        {
            JsonNode value = stored[part]!;
            Assert.Equal(tidy, value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString());
        }

        if (type == CanvasItemType.ApiRequest)
        {
            Assert.Equal("http://h/{{p}}", stored["address"]!.GetValue<string>());
        }

        await AssertTidyAsync(card, messy);
    });

    [Theory]
    [InlineData(CanvasItemType.Code, "json", "{\"a\": 1,}", "Repair JSON")]
    [InlineData(CanvasItemType.Code, "xml", "<a><b></a>", "not well-formed XML")]
    [InlineData(CanvasItemType.Code, "html", "<p>a<br>b</p>", "every tag closed")]
    [InlineData(CanvasItemType.DataViewer, null, """{"source":"{a","format":"Json"}""", "Repair")]
    [InlineData(CanvasItemType.ApiRequest, null, """{"bodyKind":1,"body":"{a"}""", "The body")]
    public void BrokenContent_StaysAsItIs_AndTheMessageSaysWhy(CanvasItemType type, string? language, string text, string says) => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel card = await CardAsync(type, text, language);
        Assert.True(card.HasFormat);
        await FormatAsync(card);
        Assert.Equal(text, (await StoredAsync(card)).TextContent);
        Assert.True(card.HasFormat);
        Assert.Contains(_h.Main.Notifications.Notifications, m => m.Message.Contains(says, StringComparison.Ordinal));
        Assert.False(await Pad.UndoAsync());
    });

    [Theory]
    [InlineData("a: 1 # why")]
    [InlineData("a: &x 1\nb: *x")]
    [InlineData("a: |\n  one\n    two")]
    public void YamlThatWouldLoseSomething_StaysAsItIs(string yaml)
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = yaml, Format = DataFormat.Yaml });
        Assert.Equal(yaml, core.Tidy().Text);
        Assert.NotNull(core.Tidy().Note);
    }

    [Theory]
    [InlineData("a:   1\nb: '01'\nc: \"yes\"\nd: [ x,y ]\ne: 1.0")]
    public void Yaml_KeepsItsValues(string yaml)
    {
        string before = new DataViewerElementCore(new DataViewerElementData { Source = yaml, Format = DataFormat.Yaml }).RenderAs(DataFormat.Json)!;
        var core = new DataViewerElementCore(new DataViewerElementData { Source = yaml, Format = DataFormat.Yaml });
        string tidy = core.Tidy().Text!;
        Assert.Equal(before, core.RenderAs(DataFormat.Json));
        Assert.Equal(tidy, core.Tidy().Text);
    }

    [Fact]
    public void CodeWithAProgram_KeepsItsVariables_AndIsRefusedWhenMoreThanTheLayoutChanged() => ElementScreen.OnUi(async () =>
    {
        _runner.Change = code => code.Replace("a+b", "a + b", StringComparison.Ordinal) + "\n";
        CanvasItemViewModel card = await CardAsync(CanvasItemType.Code, "x = a+b\ny = {{ port }}\n", "python");
        Assert.True(card.HasFormat); // it can't be known before
        await FormatAsync(card);
        Assert.Equal("x = a + b\ny = {{ port }}", (await StoredAsync(card)).TextContent);
        Assert.DoesNotContain("{{", _runner.Seen, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_runner.Folder)); // the copy is gone
        await Pad.UndoAsync();
        Assert.Equal("x = a+b\ny = {{ port }}\n", (await StoredAsync(card)).TextContent);

        _runner.Change = _ => "y = 1\nx = a+b";
        await FormatAsync(card);
        Assert.Contains(_h.Main.Notifications.Notifications, m => m.Message.Contains("more than the layout", StringComparison.Ordinal));
        _runner.Answer = new SandboxRunResult(1, false, false, "error: cannot parse: line 2", false, TimeSpan.Zero);
        await FormatAsync(card);
        Assert.Contains(_h.Main.Notifications.Notifications, m => m.Message.Contains("cannot parse: line 2", StringComparison.Ordinal));
        Assert.Equal("x = a+b\ny = {{ port }}\n", (await StoredAsync(card)).TextContent);
    });

    [Fact]
    public void WithoutTheProgram_OnlyTheEndsAreTidied_AndItsNameIsTold() => ElementScreen.OnUi(async () =>
    {
        _runner.Answer = SandboxRunResult.Refused("'gofmt' was not found on PATH.");
        CanvasItemViewModel card = await CardAsync(CanvasItemType.Code, "func a() {   \n}\n\n", "go");
        await FormatAsync(card);
        Assert.Equal("func a() {\n}", (await StoredAsync(card)).TextContent);
        Assert.Contains(_h.Main.Notifications.Notifications, m => m.Message.Contains("gofmt (comes with Go) must be installed", StringComparison.Ordinal));
        Assert.False(card.HasFormat);
    });

    [Fact]
    public void CSharp_IsFormattedByTheInstalledSdk() => ElementScreen.OnUi(async () =>
    {
        var formatter = new CodeToolFormatter(new ProcessSandboxedCommandRunner(CodeToolFormatter.Allowed) { RunsAtLowPriority = false });
        const string Messy = "public   int Add( int a,int b ){\n\n// why   \nreturn a+b ;   }\nvar s = \"a  ;b\";\nvar p = {{port}};\n";
        (TidyResult result, bool isMissing) = await formatter.FormatAsync(Messy, "csharp");
        Assert.False(isMissing, "the tests run with the SDK");
        Assert.True(result.Text is not null, result.Note);
        Assert.Contains("return a + b;", result.Text, StringComparison.Ordinal);
        Assert.Contains("var s = \"a  ;b\";", result.Text, StringComparison.Ordinal);
        Assert.Contains("var p = {{port}};", result.Text, StringComparison.Ordinal);
        Assert.Equal(result.Text, (await formatter.FormatAsync(result.Text!, "csharp")).Result.Text);
    });

    [Fact]
    public void OnlyFormattingIsAllowed()
    {
        string folder = Path.GetTempPath();
        Assert.Contains("only formatting", CodeToolFormatter.Allowed.Validate(new SandboxCommand("dotnet", ["run"], folder), out _), StringComparison.Ordinal);
        Assert.Contains("allowlist", CodeToolFormatter.Allowed.Validate(new SandboxCommand("cmd", ["/c", "dir"], folder), out _), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatIsTyped_IsSavedFirst_AndTheShortcutFormatsTheCard() => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel card = await CardAsync(CanvasItemType.Text, "one");
        Pad.SelectItem(card, additive: false);
        card.IsEditing = true;
        card.TextContent = "one, two  ";
        Assert.Equal(ShortcutCatalog.Format, ShortcutCatalog.Resolve(Key.F, ModifierKeys.Shift | ModifierKeys.Alt, isTyping: true, inCardEditor: true, hasSelection: true)!.Id);
        await ((AsyncRelayCommand)_h.Main.CommandForShortcut(ShortcutCatalog.Format)!).ExecuteAsync(null);
        Assert.Equal("one, two", (await StoredAsync(card)).TextContent);
        await Pad.UndoAsync();
        Assert.Equal("one, two  ", (await StoredAsync(card)).TextContent);
    });

    [Fact]
    public void ALongText_IsLaidOutAwayFromTheUi_AndDeepJsonStaysSmall() => ElementScreen.OnUi(async () =>
    {
        string json = "[" + string.Join(",", Enumerable.Range(0, 200_000)) + "]";
        CanvasItemViewModel card = await CardAsync(CanvasItemType.Code, json, "json");
        await FormatAsync(card);
        Assert.StartsWith("[\n  0,\n", (await StoredAsync(card)).TextContent, StringComparison.Ordinal);
        Assert.NotNull(ContentTidy.Json(new string('[', 60) + new string(']', 60)).Text);
        Assert.Null(ContentTidy.Json(new string('[', 5_000)).Text);
    });

    [Fact]
    public void EveryNewCard_HasNothingToFormat_AndOnlyTheListedTypesHaveTheButton() => ElementScreen.OnUi(async () =>
    {
        CanvasItemType[] with =
        [
            CanvasItemType.Text, CanvasItemType.Code, CanvasItemType.Latex, CanvasItemType.BulletList, CanvasItemType.TaskList, CanvasItemType.TreeView, CanvasItemType.Link,
            CanvasItemType.Mermaid, CanvasItemType.DataViewer, CanvasItemType.Table, CanvasItemType.ColorPalette, CanvasItemType.ApiRequest, CanvasItemType.Database, CanvasItemType.Contact
        ];
        List<CanvasItemType> found = [];
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            CanvasItemViewModel card = (await Pad.CreateElementAtAsync(definition.Type, 0, 0, title: "New"))!;
            if (card.CanFormat)
            {
                found.Add(definition.Type);
                string? stored = (await StoredAsync(card)).TextContent;
                await FormatAsync(card);
                Assert.Equal(stored, (await StoredAsync(card)).TextContent);
                Assert.False(card.HasFormat, $"{definition.Type}: {card.FormatToolTip}");
            }
        }

        Assert.Equal(with.Order(), found.Order());
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void BeforeAndAfter_AreDrawn(string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var stage = new WrapPanel { Width = 1240 };
        (CanvasItemType Type, string? Language, string Text)[] cards =
        [
            (CanvasItemType.Code, "json", """{"name":"Trip","days":[1,2,{"at":"{{city}}"}],"done":false}"""),
            (CanvasItemType.Mermaid, null, """{"source":"flowchart TD\nsubgraph plan\nA --> B\nend\nB --> C","viewMode":"Source"}"""),
            (CanvasItemType.Table, null, """{"hasHeaderRow":true,"cells":[["  Item","Price  ",""],["Train","  40",""],["Room","  120",""],["","",""],["","",""]]}""")
        ];
        List<CanvasItemViewModel> made = [];
        foreach (var c in cards)
        {
            made.Add(await CardAsync(c.Type, c.Text, c.Language));
        }

        made = made.ConvertAll(c => Card(c.Id)); // each load made new ones
        Pad.SelectAll();
        foreach (bool after in new[] { false, true })
        {
            foreach (CanvasItemViewModel card in made)
            {
                if (after)
                {
                    await FormatAsync(card);
                }

                stage.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card }), Margin = new Thickness(14) });
            }

            var host = new Border { Child = stage, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
            await ElementScreen.ShowAsync(host, new Size(1240, 380));
            CardPictures.Save(host, $"format-{(after ? "after" : "before")}-{theme}", 1.5);
            host.Child = null;
            stage.Children.Clear();
        }

        Assert.All(made, c => Assert.False(c.HasFormat));
    });

    [Fact]
    public void AnAutoCard_IsTidiedInTheLanguageThatWasFound_AlsoBeforeThePause() => ElementScreen.OnUi(async () =>
    {
        var card = (CodeElementViewModel)await CardAsync(CanvasItemType.Code, string.Empty, "plaintext");
        await card.ChooseLanguageAsync("Auto");
        card.TextContent = "{\"a\":[1,2]}";
        await FormatAsync(card);
        await card.LanguageSearch;
        CanvasItem stored = await StoredAsync(card);
        Assert.Equal(("{\n  \"a\": [\n    1,\n    2\n  ]\n}", "json", "Auto: JSON"), (stored.TextContent, stored.CodeLanguage, card.LanguageText));

        // Another language now, and its program.
        const string Python = "import os\n\ndef add(a, b):\n    return a+b";
        _runner.Change = code => code.Replace("a+b", "a + b", StringComparison.Ordinal) + "\n";
        card.TextContent = Python;
        await FormatAsync(card);
        await card.LanguageSearch;
        stored = await StoredAsync(card);
        Assert.Equal((Python.Replace("a+b", "a + b", StringComparison.Ordinal), "python", "Auto: Python"), (stored.TextContent, stored.CodeLanguage, card.LanguageText));
        Assert.Equal(Python, _runner.Seen);

        Assert.True(await Pad.UndoAsync());
        await card.LanguageSearch;
        Assert.Equal((Python, "Auto: Python"), (card.TextContent, card.LanguageText));

        // A program that is not on this computer is named with the language as people write it.
        _runner.Answer = SandboxRunResult.Refused("'black' was not found on PATH.");
        await FormatAsync(card);
        Assert.Contains("To format Python, black", card.FormatToolTip, StringComparison.Ordinal);
    });

    private async Task AssertTidyAsync(CanvasItemViewModel card, string messy)
    {
        string? once = (await StoredAsync(card)).TextContent;
        Assert.False(card.HasFormat, card.FormatToolTip);
        await FormatAsync(card);
        Assert.Equal(once, (await StoredAsync(card)).TextContent);
        Assert.True(await Pad.UndoAsync());
        Assert.Equal(messy, (await StoredAsync(card)).TextContent);
        await UntilAsync(() => Card(card.Id).HasFormat);
        Assert.True(await Pad.RedoAsync());
        Assert.Equal(once, (await StoredAsync(card)).TextContent);
    }

    private static string Values(string json) => JsonNode.Parse(json.Replace("{{count}}", "7", StringComparison.Ordinal).Replace(",\"a\":null", string.Empty, StringComparison.Ordinal).Replace(",\n  \"a\": null", string.Empty, StringComparison.Ordinal))!.ToJsonString();

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    private static Task FormatAsync(CanvasItemViewModel card) => ((AsyncRelayCommand)card.FormatContentCommand).ExecuteAsync(null);

    private CanvasItemViewModel Card(Guid id) => Pad.Items.Single(i => i.Id == id);

    private async Task<CanvasItem> StoredAsync(CanvasItemViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!;

    private async Task<CanvasItemViewModel> CardAsync(CanvasItemType type, string? text, string? language = null)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, "Trip", CanvasRect.Create(20, 30, 370, 300), StorageMode.Inline, _h.Clock.UtcNow, text ?? ElementRegistry.Default.Get(type).LoadCore(null)?.Save(), codeLanguage: language);
        await _h.Items.SaveAsync(item);
        Pad.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
        return Card(item.Id);
    }

    private sealed class FakeRunner : ISandboxedCommandRunner
    {
        public Func<string, string> Change { get; set; } = code => code;
        public SandboxRunResult Answer { get; set; } = new(0, false, false, string.Empty, false, TimeSpan.Zero);
        public string Seen { get; private set; } = string.Empty;
        public string Folder { get; private set; } = string.Empty;

        public async Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default)
        {
            Assert.StartsWith(Path.GetTempPath(), command.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
            Folder = command.WorkingDirectory;
            string file = Directory.GetFiles(Folder, "card.*").Single();
            Seen = await File.ReadAllTextAsync(file, ct);
            if (Answer.Succeeded)
            {
                await File.WriteAllTextAsync(file, Change(Seen), ct);
            }

            return Answer;
        }
    }
}
