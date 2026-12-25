using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements;

/// <summary>Which half of the Mermaid card is visible.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MermaidViewMode>))]
public enum MermaidViewMode
{
    Preview = 0,
    Source = 1,
    Split = 2
}

/// <summary>Persisted data of a Mermaid element.</summary>
public sealed record MermaidElementData
{
    public string Source { get; init; } = MermaidElementCore.DefaultSource;

    public MermaidViewMode ViewMode { get; init; } = MermaidViewMode.Preview;
}

/// <summary>A starter diagram offered when creating or resetting a Mermaid element.</summary>
public sealed record MermaidTemplate(string Name, string Source);

/// <summary>How the preview page is styled. Colours accept <c>#RGB</c>, <c>#RRGGBB</c> or <c>transparent</c>.</summary>
public sealed record MermaidPreviewOptions(
    string ScriptUrl,
    bool IsDarkTheme,
    string BackgroundColor = "transparent",
    string? TextColor = null);

/// <summary>Kinds of message the preview page posts back through <c>chrome.webview.postMessage</c>.</summary>
public enum MermaidRenderMessageKind
{
    Unknown = 0,
    Rendered = 1,
    Error = 2
}

/// <summary>A parsed message from the preview page: rendered size or a render error (with line and column when Mermaid reports them).</summary>
public sealed record MermaidRenderMessage(MermaidRenderMessageKind Kind, string? Message, double Width, double Height, int? Line, int? Column = null);

/// <summary>
/// Mermaid element core: diagram source, source/preview toggle, quick validation, and the self-contained preview page
/// rendered by WebView2 with the bundled offline <c>mermaid.min.js</c> (no CDN). Copy with format = a mermaid fence.
/// </summary>
public sealed partial class MermaidElementCore : ElementCoreBase<MermaidElementData>
{
    public const string DefaultSource = "flowchart TD\n    A[Idea] --> B{Worth doing?}\n    B -- Yes --> C[Build it]\n    B -- No --> D[Park it]";

    /// <summary>Location of the bundled script relative to the app folder (phase 2 copies it to the output).</summary>
    public const string BundledScriptRelativePath = "Assets/Mermaid/mermaid.min.js";

    /// <summary>WebView2 virtual host mapped to the app folder (SetVirtualHostNameToFolderMapping) so the script loads offline.</summary>
    public const string AssetsVirtualHost = "maswadda-assets.local";

    public static string BundledScriptUrl => $"https://{AssetsVirtualHost}/{BundledScriptRelativePath}";

    /// <summary>First keywords Mermaid accepts. Unknown keywords only produce a warning, because Mermaid keeps adding types.</summary>
    public static IReadOnlyList<string> KnownDiagramTypes { get; } =
    [
        "flowchart", "graph", "sequenceDiagram", "classDiagram", "classDiagram-v2", "stateDiagram", "stateDiagram-v2",
        "erDiagram", "journey", "gantt", "pie", "quadrantChart", "requirementDiagram", "gitGraph", "mindmap", "timeline",
        "C4Context", "C4Container", "C4Component", "C4Dynamic", "C4Deployment", "zenuml", "sankey", "sankey-beta",
        "xychart", "xychart-beta", "block", "block-beta", "packet", "packet-beta", "kanban", "architecture",
        "architecture-beta", "radar", "radar-beta", "treemap", "treemap-beta", "venn", "venn-beta", "wardley",
        "wardley-beta", "cynefin", "cynefin-beta", "usecase", "usecase-beta", "info"
    ];

    public static IReadOnlyList<MermaidTemplate> Templates { get; } =
    [
        new("Flowchart", DefaultSource),
        new("Sequence", "sequenceDiagram\n    participant U as User\n    participant A as App\n    U->>A: Request\n    A-->>U: Response"),
        new("Class", "classDiagram\n    class Board {\n        +string Title\n        +AddItem()\n    }\n    class CanvasItem\n    Board \"1\" --> \"*\" CanvasItem"),
        new("State", "stateDiagram-v2\n    [*] --> Draft\n    Draft --> Review\n    Review --> Done\n    Review --> Draft\n    Done --> [*]"),
        new("Entity relationship", "erDiagram\n    BOARD ||--o{ ITEM : contains\n    ITEM ||--o{ CONNECTION : links"),
        new("Gantt", "gantt\n    title Plan\n    dateFormat YYYY-MM-DD\n    section Build\n    Design :a1, 2026-01-05, 5d\n    Implement :after a1, 10d"),
        new("Pie", "pie title Time spent\n    \"Coding\" : 55\n    \"Reviews\" : 25\n    \"Meetings\" : 20"),
        new("Mind map", "mindmap\n  root((Topic))\n    Idea A\n      Detail\n    Idea B")
    ];

    public MermaidElementCore(MermaidElementData? data = null)
        : base(data ?? new MermaidElementData())
    {
    }

    /// <summary>Loads stored content; plain text (optionally wrapped in a ```mermaid fence) becomes the source.</summary>
    public static MermaidElementCore Load(string? stored) =>
        new(LoadData(stored, () => new MermaidElementData(), legacy => new MermaidElementData { Source = StripFence(legacy) }));

    public string Source => Data.Source;

    public MermaidViewMode ViewMode => Data.ViewMode;

    public void SetSource(string? source) => Data = Data with { Source = source ?? string.Empty };

    public void SetViewMode(MermaidViewMode mode) => Data = Data with { ViewMode = mode };

    /// <summary>Preview ↔ Source (Split goes to Preview).</summary>
    public void ToggleSourcePreview() =>
        SetViewMode(Data.ViewMode == MermaidViewMode.Preview ? MermaidViewMode.Source : MermaidViewMode.Preview);

    /// <summary>The diagram keyword (e.g. "flowchart"), skipping %% comments, init directives and YAML front matter.</summary>
    public string? DetectDiagramType() => FindDiagramKeyword(Data.Source).Keyword;

    /// <summary>Fast checks before rendering. Mermaid's own parse errors arrive later through <see cref="ParseRenderMessage"/>.</summary>
    public IReadOnlyList<ElementDiagnostic> Validate()
    {
        string source = Data.Source ?? string.Empty;
        if (string.IsNullOrWhiteSpace(source))
        {
            return [new ElementDiagnostic(1, 1, "The diagram is empty. Start with a diagram type such as \"flowchart TD\".")];
        }

        (string? keyword, int offset, string? problem) = FindDiagramKeyword(source);
        if (problem is not null)
        {
            return [ElementDiagnostic.AtOffset(source, offset, problem)];
        }

        if (keyword is null)
        {
            return [ElementDiagnostic.AtOffset(source, offset, "Only comments were found. Add a diagram type such as \"flowchart TD\".")];
        }

        bool known = KnownDiagramTypes.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));
        return known
            ? []
            : [ElementDiagnostic.AtOffset(source, offset, $"\"{keyword}\" is not a diagram type Maswadda knows; Mermaid may still render it.", ElementDiagnosticSeverity.Warning)];
    }

    /// <summary>The complete preview page. It renders on load and exposes <c>window.maswaddaRender(source, dark)</c> for live updates.</summary>
    public string BuildPreviewHtml(MermaidPreviewOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ScriptUrl);
        string background = SafeCssColor(options.BackgroundColor) ?? "transparent";
        string text = SafeCssColor(options.TextColor) ?? (options.IsDarkTheme ? "#E5E7EB" : "#1F2937");
        string scriptUrl = WebUtility.HtmlEncode(options.ScriptUrl);
        string scriptHost = Uri.TryCreate(options.ScriptUrl, UriKind.Absolute, out Uri? script) ? WebUtility.HtmlEncode(script.GetLeftPart(UriPartial.Authority)) : "'none'";
        return $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <!-- A diagram can name pictures and fonts on the web: nothing is loaded from there. -->
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' {{scriptHost}}; style-src 'unsafe-inline'; img-src data:; font-src data:">
            <meta name="color-scheme" content="{{(options.IsDarkTheme ? "dark" : "light")}}">
            <style>
            html, body { margin: 0; padding: 0; background: {{background}}; color: {{text}}; font-family: 'Segoe UI', sans-serif; }
            #diagram { padding: 8px; display: flex; justify-content: center; }
            #diagram svg { max-width: 100%; height: auto; }
            #error { display: none; margin: 8px; padding: 8px; white-space: pre-wrap; font: 12px Consolas, monospace; color: #DC2626; border: 1px solid #DC2626; border-radius: 6px; }
            </style>
            <script src="{{scriptUrl}}"></script>
            </head>
            <body>
            <div id="diagram"></div>
            <pre id="error"></pre>
            <script>
            (function () {
              'use strict';
              var diagram = document.getElementById('diagram');
              var error = document.getElementById('error');
              var counter = 0;
              function post(message) {
                try { if (window.chrome && window.chrome.webview) { window.chrome.webview.postMessage(JSON.stringify(message)); } } catch (e) { }
              }
              function fail(message) {
                diagram.innerHTML = '';
                error.textContent = message;
                error.style.display = 'block';
                post({ type: 'error', message: message });
              }
              window.maswaddaRender = function (source, dark) {
                if (typeof mermaid === 'undefined') { fail('The bundled Mermaid script could not be loaded.'); return; }
                error.style.display = 'none';
                try { mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: dark ? 'dark' : 'default' }); } catch (e) { }
                counter++;
                var id = 'maswadda-mermaid-' + counter;
                Promise.resolve()
                  .then(function () { return mermaid.parse(source); })
                  .then(function () { return mermaid.render(id, source); })
                  .then(function (result) {
                    diagram.innerHTML = result.svg;
                    var svg = diagram.querySelector('svg');
                    var box = svg ? svg.getBoundingClientRect() : { width: 0, height: 0 };
                    post({ type: 'rendered', width: Math.ceil(box.width), height: Math.ceil(box.height) });
                  })
                  .catch(function (e) {
                    var stray = document.getElementById('d' + id);
                    if (stray) { stray.remove(); }
                    fail((e && (e.message || e.str)) || String(e));
                  });
              };
              {{BuildRenderScript(Data.Source ?? string.Empty, options.IsDarkTheme)}}
            })();
            </script>
            </body>
            </html>
            """;
    }

    /// <summary>Script for <c>ExecuteScriptAsync</c> that re-renders an already loaded preview page.</summary>
    public static string BuildRenderScript(string source, bool isDarkTheme) =>
        $"window.maswaddaRender({JsonSerializer.Serialize(source ?? string.Empty)}, {(isDarkTheme ? "true" : "false")});";

    /// <summary>Parses a <c>WebMessageReceived</c> string from the preview page. Malformed input yields <see cref="MermaidRenderMessageKind.Unknown"/>.</summary>
    public static MermaidRenderMessage ParseRenderMessage(string? json)
    {
        RenderMessageDto? dto;
        try
        {
            dto = ElementJson.Deserialize<RenderMessageDto>(json);
        }
        catch (JsonException)
        {
            dto = null;
        }

        if (dto is null)
        {
            return new MermaidRenderMessage(MermaidRenderMessageKind.Unknown, null, 0, 0, null);
        }

        MermaidRenderMessageKind kind = dto.Type?.ToLowerInvariant() switch
        {
            "rendered" => MermaidRenderMessageKind.Rendered,
            "error" => MermaidRenderMessageKind.Error,
            _ => MermaidRenderMessageKind.Unknown
        };

        int? line = null;
        int? column = null;
        if (kind == MermaidRenderMessageKind.Error && dto.Message is not null)
        {
            Match match = ErrorLineRegex().Match(dto.Message);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int parsedLine))
            {
                line = parsedLine;
                column = match.Groups[2].Success && int.TryParse(match.Groups[2].Value, out int parsedColumn) ? parsedColumn : null;
            }
        }

        return new MermaidRenderMessage(kind, dto.Message, Math.Max(0, dto.Width), Math.Max(0, dto.Height), line, column);
    }

    public override string ToPlainText() => Data.Source ?? string.Empty;

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + MarkdownBlocks.Fence(Data.Source, "mermaid");

    private static (string? Keyword, int Offset, string? Problem) FindDiagramKeyword(string source)
    {
        int index = 0;
        bool firstContentLine = true;
        while (index < source.Length)
        {
            int lineEnd = source.IndexOf('\n', index);
            if (lineEnd < 0)
            {
                lineEnd = source.Length;
            }

            string line = source[index..lineEnd].TrimEnd('\r');
            string trimmed = line.Trim();
            int lineStart = index;
            index = lineEnd + 1;

            if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            if (firstContentLine && trimmed == "---")
            {
                int close = FindFrontMatterEnd(source, index);
                if (close < 0)
                {
                    return (null, lineStart, "The front matter that starts here is never closed with \"---\".");
                }

                index = close;
                firstContentLine = false;
                continue;
            }

            int start = lineStart + (line.Length - line.TrimStart().Length);
            Match keyword = KeywordRegex().Match(trimmed);
            return (keyword.Success ? keyword.Value : trimmed.Split(' ')[0], start, null);
        }

        return (null, Math.Max(0, source.Length - 1), null);
    }

    private static int FindFrontMatterEnd(string source, int from)
    {
        int index = from;
        while (index < source.Length)
        {
            int lineEnd = source.IndexOf('\n', index);
            if (lineEnd < 0)
            {
                lineEnd = source.Length;
            }

            if (source[index..lineEnd].Trim() == "---")
            {
                return lineEnd + 1;
            }

            index = lineEnd + 1;
        }

        return -1;
    }

    private static string StripFence(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        int firstBreak = trimmed.IndexOf('\n');
        int lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstBreak > 0 && lastFence > firstBreak
            ? trimmed[(firstBreak + 1)..lastFence].TrimEnd('\r', '\n')
            : text;
    }

    private static string? SafeCssColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return null;
        }

        string trimmed = color.Trim();
        return string.Equals(trimmed, "transparent", StringComparison.OrdinalIgnoreCase) || CssHexRegex().IsMatch(trimmed)
            ? trimmed
            : null;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*(?:-[A-Za-z0-9]+)*")]
    private static partial Regex KeywordRegex();

    [GeneratedRegex(@"\bline\s+(\d+)(?:\s*,\s*column\s+(\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLineRegex();

    [GeneratedRegex(@"^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$")]
    private static partial Regex CssHexRegex();

    private sealed record RenderMessageDto(string? Type, string? Message, double Width, double Height);
}
