using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class DataViewerElementCoreTests
{
    private const string SampleJson = """
        {
          "name": "Maswadda",
          "count": 3,
          "ratio": 1.5e2,
          "ok": true,
          "nothing": null,
          "tags": ["a", "b"],
          "odd key": { "nested": "x" }
        }
        """;

    [Fact]
    public void ParseJson_BuildsTreeWithKindsPathsAndPreviews()
    {
        DataParseResult result = DataDocumentParser.Parse(SampleJson, DataFormat.Json);

        Assert.True(result.IsValid);
        DataNode root = result.Root!;
        Assert.Equal(DataNodeKind.Object, root.Kind);
        Assert.Equal("$", root.Path);
        Assert.Equal("{7 keys}", root.ValuePreview);
        Assert.Equal(
            [DataNodeKind.String, DataNodeKind.Number, DataNodeKind.Number, DataNodeKind.Boolean, DataNodeKind.Null, DataNodeKind.Array, DataNodeKind.Object],
            root.Children.Select(c => c.Kind));
        Assert.Equal("1.5e2", root.Children[2].Scalar);
        Assert.Equal("\"Maswadda\"", root.Children[0].ValuePreview);
        Assert.Equal("$.tags[1]", root.Children[5].Children[1].Path);
        Assert.Equal("[1]", root.Children[5].Children[1].Label);
        Assert.Equal("$['odd key'].nested", root.Children[6].Children[0].Path);
        Assert.Equal("[2 items]", root.Children[5].ValuePreview);
        Assert.Equal("boolean", root.Children[3].TypeLabel);
    }

    [Fact]
    public void ParseJson_InvalidReportsLineAndCharacterColumn()
    {
        string source = "{\n  \"a\": 1,\n  \"é\": x\n}";

        DataParseResult result = DataDocumentParser.Parse(source, DataFormat.Json);

        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
        Assert.Equal(3, result.Error.Line);
        Assert.Equal(8, result.Error.Column);
        Assert.DoesNotContain("BytePositionInLine", result.Error.Message, StringComparison.Ordinal);
        Assert.StartsWith("Line 3, column 8:", result.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ParseJson_TrailingCommaIsAValidationError()
    {
        DataParseResult result = DataDocumentParser.Parse("[1, 2,]", DataFormat.Json);

        Assert.False(result.IsValid);
        Assert.Equal(1, result.Error!.Line);
        Assert.DoesNotContain("reader options", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_EmptySourceIsEmptyNotError()
    {
        DataParseResult result = DataDocumentParser.Parse("   ", DataFormat.Yaml);

        Assert.True(result.IsEmpty);
        Assert.False(result.IsValid);
        Assert.Null(result.Error);
    }

    [Fact]
    public void ParseYaml_ResolvesCoreSchemaScalarsAndQuotedStrings()
    {
        const string yaml = """
            name: Maswadda
            version: 2
            hex: 0x1F
            octal: 0o17
            ratio: .5
            big: +12
            inf: -.inf
            flag: true
            quoted: "true"
            single: '42'
            empty:
            tilde: ~
            yes_word: yes
            list:
              - one
              - 2
            """;

        DataParseResult result = DataDocumentParser.Parse(yaml, DataFormat.Yaml);

        Assert.True(result.IsValid, result.Error?.ToString());
        Dictionary<string, DataNode> byKey = result.Root!.Children.ToDictionary(c => c.Key!);
        Assert.Equal((DataNodeKind.String, "Maswadda"), (byKey["name"].Kind, byKey["name"].Scalar));
        Assert.Equal((DataNodeKind.Number, "2"), (byKey["version"].Kind, byKey["version"].Scalar));
        Assert.Equal("31", byKey["hex"].Scalar);
        Assert.Equal("15", byKey["octal"].Scalar);
        Assert.Equal("0.5", byKey["ratio"].Scalar);
        Assert.Equal("12", byKey["big"].Scalar);
        Assert.Equal((DataNodeKind.Number, "-.inf"), (byKey["inf"].Kind, byKey["inf"].Scalar));
        Assert.Equal(DataNodeKind.Boolean, byKey["flag"].Kind);
        Assert.Equal((DataNodeKind.String, "true"), (byKey["quoted"].Kind, byKey["quoted"].Scalar));
        Assert.Equal(DataNodeKind.String, byKey["single"].Kind);
        Assert.Equal(DataNodeKind.Null, byKey["empty"].Kind);
        Assert.Equal(DataNodeKind.Null, byKey["tilde"].Kind);
        Assert.Equal(DataNodeKind.String, byKey["yes_word"].Kind);
        Assert.Equal(DataNodeKind.Array, byKey["list"].Kind);
        Assert.Equal(DataNodeKind.Number, byKey["list"].Children[1].Kind);
    }

    [Fact]
    public void ParseYaml_InvalidReportsLineAndColumnWithoutPositionPrefix()
    {
        const string yaml = "a: 1\nb: [1, 2\nc: 3\n";

        DataParseResult result = DataDocumentParser.Parse(yaml, DataFormat.Yaml);

        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
        Assert.True(result.Error.Line >= 2, result.Error.ToString());
        Assert.True(result.Error.Column >= 1);
        Assert.DoesNotContain("Idx:", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseYaml_DuplicateKeyIsReported()
    {
        DataParseResult result = DataDocumentParser.Parse("a: 1\na: 2\n", DataFormat.Yaml);

        Assert.False(result.IsValid);
        Assert.Equal(2, result.Error!.Line);
    }

    [Fact]
    public void ParseYaml_MultipleDocumentsShowFirstWithNote()
    {
        DataParseResult result = DataDocumentParser.Parse("a: 1\n---\nb: 2\n", DataFormat.Yaml);

        Assert.True(result.IsValid);
        Assert.Equal("a", Assert.Single(result.Root!.Children).Key);
        Assert.Contains("first of 2", result.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseYaml_AliasBombStopsAtNodeBudget()
    {
        var lines = new List<string> { "a0: &a0 [x, x, x, x, x, x, x, x, x, x]" };
        for (int i = 1; i <= 8; i++)
        {
            string refs = string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 10));
            lines.Add($"a{i}: &a{i} [{refs}]");
        }

        DataParseResult result = DataDocumentParser.Parse(string.Join('\n', lines), DataFormat.Yaml);

        Assert.False(result.IsValid);
        Assert.Contains("more than", result.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DetectFormat_RecognisesJsonAndYaml()
    {
        Assert.Equal(DataFormat.Json, DataDocumentParser.DetectFormat("  {\"a\": 1}"));
        Assert.Equal(DataFormat.Json, DataDocumentParser.DetectFormat("[1, 2]"));
        Assert.Equal(DataFormat.Yaml, DataDocumentParser.DetectFormat("a: 1\nb: two"));
        Assert.Equal(DataFormat.Yaml, DataDocumentParser.DetectFormat("{a: 1, b: [x, y]}"));
        Assert.Equal(DataFormat.Json, DataDocumentParser.DetectFormat("{\"a\": }"));
    }

    [Fact]
    public void JsonToYaml_QuotesAmbiguousStringsAndRoundTrips()
    {
        const string json = """
            {"name":"Maswadda","n":1.25,"t":true,"nil":null,"looksBool":"yes","looksNum":"007","colon":"a: b",
             "empty":"","multi":"line1\nline2","list":[1,"two",{"k":"v"}],"emptyObj":{},"emptyArr":[],"arabic":"مسودة"}
            """;
        DataNode root = DataDocumentParser.Parse(json, DataFormat.Json).Root!;

        string yaml = DataDocumentWriter.ToYaml(root);
        DataParseResult back = DataDocumentParser.Parse(yaml, DataFormat.Yaml);

        Assert.True(back.IsValid, back.Error?.ToString() + "\n" + yaml);
        Assert.Contains("\"yes\"", yaml, StringComparison.Ordinal);
        Assert.Contains("\"007\"", yaml, StringComparison.Ordinal);
        Assert.Contains("مسودة", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", yaml, StringComparison.Ordinal);
        Assert.Equal(DataDocumentWriter.ToJson(root, indented: false), DataDocumentWriter.ToJson(back.Root!, indented: false));
    }

    [Fact]
    public void YamlToJson_WritesNumbersBooleansAndNonFiniteAsString()
    {
        DataNode root = DataDocumentParser.Parse("a: 0x10\nb: off\nc: .nan\nd: [true, ~]\n", DataFormat.Yaml).Root!;

        string json = DataDocumentWriter.ToJson(root, indented: false);

        Assert.Equal("{\"a\":16,\"b\":\"off\",\"c\":\".nan\",\"d\":[true,null]}", json);
    }

    [Fact]
    public void ToJson_PrettyUsesTwoSpacesAndLf()
    {
        DataNode root = DataDocumentParser.Parse("{\"a\":[1,2],\"b\":\"é\"}", DataFormat.Json).Root!;

        string pretty = DataDocumentWriter.ToJson(root);

        Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": \"é\"\n}", pretty);
    }

    [Fact]
    public void ToYaml_FlowIsSingleLine()
    {
        DataNode root = DataDocumentParser.Parse("{\"a\":[1,2],\"b\":{\"c\":\"d\"}}", DataFormat.Json).Root!;

        string flow = DataDocumentWriter.ToYaml(root, flow: true);

        Assert.DoesNotContain("\n", flow, StringComparison.Ordinal);
        Assert.True(DataDocumentParser.Parse(flow, DataFormat.Yaml).IsValid, flow);
    }

    [Fact]
    public void ToYaml_ScalarRootHasNoDocumentEndMarker()
    {
        DataNode root = DataDocumentParser.Parse("\"hello\"", DataFormat.Json).Root!;

        Assert.Equal("hello", DataDocumentWriter.ToYaml(root));
    }

    [Fact]
    public void Search_MatchesKeysAndValuesAndKeepsAncestorsVisible()
    {
        DataNode root = DataDocumentParser.Parse(SampleJson, DataFormat.Json).Root!;

        DataSearchResult result = DataTree.Search(root, "NESTED");

        Assert.Equal(1, result.MatchCount);
        Assert.Contains("$['odd key'].nested", result.MatchPaths);
        Assert.Contains("$['odd key']", result.VisiblePaths);
        Assert.Contains("$", result.AncestorPaths);
        Assert.DoesNotContain("$.name", result.VisiblePaths);
    }

    [Fact]
    public void Flatten_HonoursCollapsedPathsAndFilterForcesMatchesOpen()
    {
        DataNode root = DataDocumentParser.Parse(SampleJson, DataFormat.Json).Root!;
        var collapsed = new HashSet<string> { "$.tags", "$['odd key']" };

        IReadOnlyList<DataTreeRow> rows = DataTree.Flatten(root, collapsed);
        Assert.Equal(8, rows.Count);
        Assert.False(rows.Single(r => r.Node.Path == "$.tags").IsExpanded);

        IReadOnlyList<DataTreeRow> filtered = DataTree.Flatten(root, collapsed, "nested");
        Assert.Equal(["$", "$['odd key']", "$['odd key'].nested"], filtered.Select(r => r.Node.Path));
        Assert.True(filtered[1].IsExpanded);
        Assert.True(filtered[2].IsMatch);
        Assert.Equal(2, filtered[2].Depth);
    }

    [Fact]
    public void Core_PrettyPrintMinifyAndConvert()
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = "{\"a\": [1, 2], \"b\": \"x\"}", Format = DataFormat.Json });

        Assert.True(core.Minify());
        Assert.Equal("{\"a\":[1,2],\"b\":\"x\"}", core.Source);

        Assert.True(core.ConvertTo(DataFormat.Yaml));
        Assert.Equal(DataFormat.Yaml, core.Format);
        Assert.Equal("a:\n- 1\n- 2\nb: x", core.Source);

        Assert.True(core.ConvertTo(DataFormat.Json));
        Assert.Equal("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": \"x\"\n}", core.Source);
    }

    [Fact]
    public void Core_RewriteOfInvalidSourceChangesNothing()
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = "{broken", Format = DataFormat.Json });

        Assert.False(core.PrettyPrint());
        Assert.False(core.ConvertTo(DataFormat.Yaml));
        Assert.Equal("{broken", core.Source);
        Assert.Empty(core.GetRows());
        Assert.NotNull(core.Parse().Error);
    }

    [Fact]
    public void Core_SerializationRoundTripKeepsSourceFormatFilterAndFoldState()
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = SampleJson, Format = DataFormat.Json });
        core.ToggleCollapsed("$.tags");
        core.Filter = "maswadda";
        core.ShowSource = true;

        DataViewerElementCore reloaded = DataViewerElementCore.Load(core.Save());

        Assert.Equal(SampleJson, reloaded.Source);
        Assert.Equal(DataFormat.Json, reloaded.Format);
        Assert.Equal("maswadda", reloaded.Filter);
        Assert.True(reloaded.ShowSource);
        Assert.True(reloaded.IsCollapsed("$.tags"));
        Assert.Contains("\"format\":\"Json\"", core.Save(), StringComparison.Ordinal);
    }

    [Fact]
    public void Core_CollapseAllAndExpandAll()
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = SampleJson });

        core.CollapseAll();
        Assert.Equal(8, core.GetRows().Count);
        Assert.True(core.IsCollapsed("$.tags"));

        core.ExpandAll();
        Assert.Equal(11, core.GetRows().Count);
    }

    [Fact]
    public void Load_RawPastedYamlBecomesSource()
    {
        DataViewerElementCore core = DataViewerElementCore.Load("server:\n  port: 8080\n");

        Assert.Equal(DataFormat.Yaml, core.Format);
        Assert.True(core.Parse().IsValid);
    }

    [Fact]
    public void Load_RawPastedJsonObjectIsNotMistakenForStoredData()
    {
        DataViewerElementCore core = DataViewerElementCore.Load("{\"port\": 8080}");

        Assert.Equal("{\"port\": 8080}", core.Source);
        Assert.Equal(DataFormat.Json, core.Format);
    }

    [Fact]
    public void Load_EmptyGivesSample()
    {
        DataViewerElementCore core = DataViewerElementCore.Load(null);

        Assert.Equal(DataViewerElementCore.DefaultSample, core.Source);
        Assert.True(core.Parse().IsValid);
    }

    [Fact]
    public void Formatters_PlainIsSourceAndMarkdownIsFencedPrettyBlock()
    {
        var core = new DataViewerElementCore(new DataViewerElementData { Source = "{\"a\":1}", Format = DataFormat.Json });

        Assert.Equal("{\"a\":1}", core.ToPlainText());
        Assert.Equal("## Config\n\n```json\n{\n  \"a\": 1\n}\n```", core.ToMarkdown("Config"));

        core.Format = DataFormat.Yaml;
        Assert.Equal("```yaml\na: 1\n```", core.ToMarkdown(" "));
    }
}
