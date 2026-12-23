using Maswadda.Application.Elements.Shared;

namespace Maswadda.Application.Elements.DataViewer;

/// <summary>Stored data of a DataViewer card (JSON in the card's TextContent through <see cref="ElementJson"/>).</summary>
public sealed class DataViewerData
{
    public string Source { get; set; } = string.Empty;

    public DataFormat Format { get; set; } = DataFormat.Json;

    /// <summary>Tree filter text; empty shows the whole tree.</summary>
    public string? Filter { get; set; }

    /// <summary>Paths of collapsed objects/arrays, so fold state survives a reload.</summary>
    public List<string> CollapsedPaths { get; set; } = [];

    /// <summary>True when the card shows the source editor instead of the tree.</summary>
    public bool ShowSource { get; set; }
}

/// <summary>
/// DataViewer element core: JSON/YAML source with a parsed tree, value types, search/filter, validation errors with
/// line and column, pretty-print, minify and JSON↔YAML conversion.
/// </summary>
public sealed class DataViewerCore : IElementCore
{
    public const string DefaultSample =
        "{\n" +
        "  \"name\": \"Maswadda\",\n" +
        "  \"version\": 2,\n" +
        "  \"features\": [\"canvas\", \"pads\", \"elements\"],\n" +
        "  \"settings\": {\n" +
        "    \"theme\": \"dark\",\n" +
        "    \"snapToGrid\": true,\n" +
        "    \"zoom\": 1.25,\n" +
        "    \"lastPad\": null\n" +
        "  }\n" +
        "}";

    private readonly DataViewerData _data;
    private readonly HashSet<string> _collapsed;
    private DataParseResult? _parsed;

    public DataViewerCore()
        : this(CreateDefaultData())
    {
    }

    public DataViewerCore(DataViewerData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _data.Source ??= string.Empty;
        _data.CollapsedPaths ??= [];
        _collapsed = new HashSet<string>(_data.CollapsedPaths, StringComparer.Ordinal);
    }

    public static DataViewerData CreateDefaultData() => new() { Source = DefaultSample, Format = DataFormat.Json };

    /// <summary>
    /// Loads a card's TextContent. Stored data is read through <see cref="ElementJson"/>; any other text (an old or
    /// pasted payload) becomes the source, with its format detected.
    /// </summary>
    public static DataViewerCore FromJson(string? textContent)
    {
        if (ElementDataLoader.TryLoad(textContent, out DataViewerData? data) && IsStoredShape(textContent!))
        {
            return new DataViewerCore(data);
        }

        if (string.IsNullOrWhiteSpace(textContent))
        {
            return new DataViewerCore();
        }

        return new DataViewerCore(new DataViewerData
        {
            Source = textContent,
            Format = DataDocumentParser.DetectFormat(textContent)
        });
    }

    /// <summary>Serializes the card data for TextContent.</summary>
    public string ToJson()
    {
        _data.CollapsedPaths = _collapsed.Order(StringComparer.Ordinal).ToList();
        return ElementJson.Serialize(_data);
    }

    public string Source
    {
        get => _data.Source;
        set
        {
            string next = value ?? string.Empty;
            if (next != _data.Source)
            {
                _data.Source = next;
                _parsed = null;
            }
        }
    }

    public DataFormat Format
    {
        get => _data.Format;
        set
        {
            if (value != _data.Format)
            {
                _data.Format = value;
                _parsed = null;
            }
        }
    }

    public string? Filter
    {
        get => _data.Filter;
        set => _data.Filter = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public bool ShowSource
    {
        get => _data.ShowSource;
        set => _data.ShowSource = value;
    }

    /// <summary>Parses the source in the current format (cached until the source or format changes).</summary>
    public DataParseResult Parse() => _parsed ??= DataDocumentParser.Parse(_data.Source, _data.Format);

    /// <summary>Sets <see cref="Format"/> from the source text and returns it.</summary>
    public DataFormat DetectFormat()
    {
        Format = DataDocumentParser.DetectFormat(_data.Source);
        return Format;
    }

    /// <summary>Re-indents the source in its format. Returns false (and changes nothing) when the source is invalid.</summary>
    public bool PrettyPrint() => Rewrite(_data.Format, compact: false);

    /// <summary>Minifies the source (JSON) or writes it as one-line flow YAML. Returns false when the source is invalid.</summary>
    public bool Minify() => Rewrite(_data.Format, compact: true);

    /// <summary>Converts the source to <paramref name="target"/> (pretty). Returns false when the source is invalid.</summary>
    public bool ConvertTo(DataFormat target) => Rewrite(target, compact: false);

    /// <summary>The source re-written in another format without changing the card (for previews or copying).</summary>
    public string? RenderAs(DataFormat format, bool compact = false)
    {
        DataParseResult parsed = Parse();
        return parsed.Root is null ? null : DataDocumentWriter.Write(parsed.Root, format, compact);
    }

    public bool IsCollapsed(string path) => _collapsed.Contains(path);

    public void SetCollapsed(string path, bool collapsed)
    {
        if (collapsed)
        {
            _collapsed.Add(path);
        }
        else
        {
            _collapsed.Remove(path);
        }
    }

    public void ToggleCollapsed(string path) => SetCollapsed(path, !_collapsed.Contains(path));

    public void ExpandAll() => _collapsed.Clear();

    /// <summary>Collapses every object and array below the root.</summary>
    public void CollapseAll()
    {
        DataNode? root = Parse().Root;
        _collapsed.Clear();
        if (root is not null)
        {
            _collapsed.UnionWith(DataTree.ContainerPaths(root));
        }
    }

    /// <summary>Visible tree rows for the current fold state and filter (empty when the source is invalid or empty).</summary>
    public IReadOnlyList<DataTreeRow> GetRows()
    {
        DataNode? root = Parse().Root;
        return root is null ? [] : DataTree.Flatten(root, _collapsed, _data.Filter);
    }

    /// <summary>Matches of the current filter.</summary>
    public DataSearchResult Search()
    {
        DataNode? root = Parse().Root;
        return root is null ? DataSearchResult.None : DataTree.Search(root, _data.Filter);
    }

    /// <summary>The source text as entered.</summary>
    public string ToPlainText() => _data.Source.Trim();

    /// <summary>The title heading and the document in a fenced json/yaml block (pretty-printed when valid).</summary>
    public string ToMarkdown(string title)
    {
        string body = RenderAs(_data.Format) ?? _data.Source.Trim();
        string language = _data.Format == DataFormat.Yaml ? "yaml" : "json";
        return MarkdownText.Document(title, MarkdownText.FencedCode(body, language));
    }

    private bool Rewrite(DataFormat target, bool compact)
    {
        string? text = RenderAs(target, compact);
        if (text is null)
        {
            return false;
        }

        // The structure is unchanged, so collapsed paths stay valid across pretty-print, minify and conversion.
        _data.Source = text;
        _data.Format = target;
        _parsed = null;

        return true;
    }

    private static bool IsStoredShape(string json) =>
        json.Contains("\"source\"", StringComparison.OrdinalIgnoreCase);
}
