using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class MermaidElementCoreTests
{
    [Theory]
    [InlineData("flowchart TD\n A-->B", "flowchart")]
    [InlineData("%% a comment\n\n  sequenceDiagram\n A->>B: hi", "sequenceDiagram")]
    [InlineData("%%{init: {'theme':'forest'}}%%\nstateDiagram-v2\n[*]-->A", "stateDiagram-v2")]
    [InlineData("---\ntitle: Demo\n---\ngraph LR\nA-->B", "graph")]
    [InlineData("pie title Pets\n\"Dogs\": 3", "pie")]
    public void DetectDiagramType_SkipsCommentsDirectivesAndFrontMatter(string source, string expected)
    {
        MermaidElementCore core = new(new MermaidElementData { Source = source });
        Assert.Equal(expected, core.DetectDiagramType());
    }

    [Fact]
    public void Validate_DefaultSourceIsClean()
    {
        Assert.Empty(new MermaidElementCore().Validate());
        Assert.All(MermaidElementCore.Templates, t => Assert.Empty(new MermaidElementCore(new MermaidElementData { Source = t.Source }).Validate()));
    }

    [Fact]
    public void Validate_ReportsEmptyUnknownAndUnclosedFrontMatter()
    {
        ElementDiagnostic empty = Assert.Single(new MermaidElementCore(new MermaidElementData { Source = "  " }).Validate());
        Assert.True(empty.IsError);

        ElementDiagnostic unknown = Assert.Single(new MermaidElementCore(new MermaidElementData { Source = "%% x\n   flowchat TD" }).Validate());
        Assert.Equal(ElementDiagnosticSeverity.Warning, unknown.Severity);
        Assert.Equal(2, unknown.Line);
        Assert.Equal(4, unknown.Column);
        Assert.Contains("flowchat", unknown.Message, StringComparison.Ordinal);

        ElementDiagnostic frontMatter = Assert.Single(new MermaidElementCore(new MermaidElementData { Source = "\n---\ntitle: x\ngraph TD" }).Validate());
        Assert.True(frontMatter.IsError);
        Assert.Equal(2, frontMatter.Line);

        ElementDiagnostic onlyComments = Assert.Single(new MermaidElementCore(new MermaidElementData { Source = "%% nothing here" }).Validate());
        Assert.True(onlyComments.IsError);
    }

    [Fact]
    public void PreviewHtml_LoadsTheBundledScriptAndEmbedsTheSourceSafely()
    {
        MermaidElementCore core = new(new MermaidElementData { Source = "graph TD\nA[\"</script><b>x\"]-->B" });
        string html = core.BuildPreviewHtml(new MermaidPreviewOptions(MermaidElementCore.BundledScriptUrl, IsDarkTheme: true, BackgroundColor: "#1E293B"));

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<script src=\"https://maswadda-assets.local/Assets/Mermaid/mermaid.min.js\"></script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cdn", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("</script><b>", html, StringComparison.Ordinal);
        Assert.Contains("\\u003C/script\\u003E", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("background: #1E293B", html, StringComparison.Ordinal);
        Assert.Contains("window.maswaddaRender(", html, StringComparison.Ordinal);
        Assert.Contains(", true);", html, StringComparison.Ordinal);
        Assert.Contains("securityLevel: 'strict'", html, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewHtml_RejectsUnsafeColoursAndEncodesTheScriptUrl()
    {
        string html = new MermaidElementCore().BuildPreviewHtml(
            new MermaidPreviewOptions("https://host/a.js?x=1&y=\"2\"", IsDarkTheme: false, BackgroundColor: "red;}</style><script>", TextColor: "#ABC"));
        Assert.Contains("background: transparent", html, StringComparison.Ordinal);
        Assert.Contains("color: #ABC", html, StringComparison.Ordinal);
        Assert.Contains("src=\"https://host/a.js?x=1&amp;y=&quot;2&quot;\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("</style><script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderScript_IsAJsonEscapedCall() =>
        Assert.Equal("window.maswaddaRender(\"a\\nb\", false);", MermaidElementCore.BuildRenderScript("a\nb", false));

    [Fact]
    public void ParseRenderMessage_HandlesRenderedErrorsAndGarbage()
    {
        MermaidRenderMessage rendered = MermaidElementCore.ParseRenderMessage("{\"type\":\"rendered\",\"width\":320,\"height\":180}");
        Assert.Equal(MermaidRenderMessageKind.Rendered, rendered.Kind);
        Assert.Equal(320, rendered.Width);
        Assert.Equal(180, rendered.Height);

        MermaidRenderMessage error = MermaidElementCore.ParseRenderMessage("{\"type\":\"error\",\"message\":\"Parse error on line 3:\\n...\"}");
        Assert.Equal(MermaidRenderMessageKind.Error, error.Kind);
        Assert.Equal(3, error.Line);
        Assert.Null(error.Column);
        Assert.StartsWith("Parse error", error.Message, StringComparison.Ordinal);

        // Mermaid 13 wording, as seen from the bundled script in Edge.
        MermaidRenderMessage v13 = MermaidElementCore.ParseRenderMessage("{\"type\":\"error\",\"message\":\"Error at line 3, column 8: Expected a node id, got `>`.\"}");
        Assert.Equal(3, v13.Line);
        Assert.Equal(8, v13.Column);

        Assert.Equal(MermaidRenderMessageKind.Unknown, MermaidElementCore.ParseRenderMessage("nonsense").Kind);
        Assert.Equal(MermaidRenderMessageKind.Unknown, MermaidElementCore.ParseRenderMessage("{\"type\":\"other\"}").Kind);
        Assert.Equal(MermaidRenderMessageKind.Unknown, MermaidElementCore.ParseRenderMessage(null).Kind);
    }

    [Fact]
    public void ViewMode_TogglesAndPersists()
    {
        MermaidElementCore core = new();
        Assert.Equal(MermaidViewMode.Preview, core.ViewMode);
        core.ToggleSourcePreview();
        Assert.Equal(MermaidViewMode.Source, core.ViewMode);
        core.SetViewMode(MermaidViewMode.Split);
        core.SetSource("graph LR\nX-->Y");

        MermaidElementCore reloaded = MermaidElementCore.Load(core.Save());
        Assert.Equal(MermaidViewMode.Split, reloaded.ViewMode);
        Assert.Equal("graph LR\nX-->Y", reloaded.Source);
        reloaded.ToggleSourcePreview();
        Assert.Equal(MermaidViewMode.Preview, reloaded.ViewMode);
    }

    [Fact]
    public void Load_LegacyFencedText_BecomesTheSource()
    {
        Assert.Equal("graph TD\nA-->B", MermaidElementCore.Load("```mermaid\ngraph TD\nA-->B\n```").Source);
        Assert.Equal("graph TD", MermaidElementCore.Load("graph TD").Source);
    }

    [Fact]
    public void Text_IsTheSource_MarkdownIsAMermaidFence()
    {
        MermaidElementCore core = new(new MermaidElementData { Source = "graph TD\nA-->B" });
        Assert.Equal("graph TD\nA-->B", core.ToPlainText());
        Assert.Equal("## Flow\n\n```mermaid\ngraph TD\nA-->B\n```", core.ToMarkdown("Flow"));
    }
}
