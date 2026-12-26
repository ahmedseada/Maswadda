namespace Maswadda.Application.Elements;

/// <summary>Stored data of a DataViewer card (JSON in the card's TextContent through <see cref="ElementJson"/>).</summary>
public sealed class DataViewerElementData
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
public sealed partial class DataViewerElementCore : ElementCoreBase<DataViewerElementData>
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

    private readonly HashSet<string> _collapsed;
    private DataParseResult? _parsed;

    public DataViewerElementCore(DataViewerElementData? data = null)
        : base(data ?? CreateDefaultData())
    {
        Data.Source ??= string.Empty;
        Data.CollapsedPaths ??= [];
        _collapsed = new HashSet<string>(Data.CollapsedPaths, StringComparer.Ordinal);
    }

    public static DataViewerElementData CreateDefaultData() => new() { Source = DefaultSample, Format = DataFormat.Json };

    /// <summary>
    /// Loads a card's TextContent. Stored data is read through <see cref="ElementJson"/>; any other text (an old or
    /// pasted payload) becomes the source, with its format detected.
    /// </summary>
    public static DataViewerElementCore Load(string? stored)
    {
        DataViewerElementData data = LoadData(stored, CreateDefaultData, FromRawText);

        // A pasted JSON object deserializes "successfully" into empty data: keep it as the source instead.
        if (string.IsNullOrEmpty(data.Source) && stored is not null && !stored.Contains("\"source\"", StringComparison.OrdinalIgnoreCase))
        {
            data = FromRawText(stored);
        }

        return new DataViewerElementCore(data);
    }

    /// <summary>Serializes the card data (including fold state) for TextContent.</summary>
    public override string Save()
    {
        Data.CollapsedPaths = _collapsed.Order(StringComparer.Ordinal).ToList();
        return base.Save();
    }

    public string Source
    {
        get => Data.Source;
        set
        {
            string next = value ?? string.Empty;
            if (next != Data.Source)
            {
                Data.Source = next;
                _parsed = null;
            }
        }
    }

    public DataFormat Format
    {
        get => Data.Format;
        set
        {
            if (value != Data.Format)
            {
                Data.Format = value;
                _parsed = null;
            }
        }
    }

    public string? Filter
    {
        get => Data.Filter;
        set => Data.Filter = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public bool ShowSource
    {
        get => Data.ShowSource;
        set => Data.ShowSource = value;
    }

    /// <summary>Parses the source in the current format (cached until the source or format changes).</summary>
    public DataParseResult Parse() => _parsed ??= DataDocumentParser.Parse(Data.Source, Data.Format);

    /// <summary>Sets <see cref="Format"/> from the source text and returns it.</summary>
    public DataFormat DetectFormat()
    {
        Format = DataDocumentParser.DetectFormat(Data.Source);
        return Format;
    }

    /// <summary>Re-indents the source in its format. Returns false (and changes nothing) when the source is invalid.</summary>
    public bool PrettyPrint() => Rewrite(Data.Format, compact: false);

    /// <summary>Lays the source out without changing a value. The result's text is the source; null when it has a mistake.</summary>
    public TidyResult Tidy()
    {
        DataParseResult parsed = Parse();
        if (parsed.IsEmpty)
        {
            return new TidyResult(Source);
        }

        if (parsed.Root is null)
        {
            return TidyResult.Broken($"{(Format == DataFormat.Yaml ? "YAML" : "JSON")} has an error: {parsed.Error}" + (Format == DataFormat.Json ? " Repair can mend many of them." : string.Empty));
        }

        TidyResult result;
        if (Format == DataFormat.Json)
        {
            result = ContentTidy.Json(Source);
        }
        else if (!ContentTidy.CanRewriteYaml(Source))
        {
            result = new TidyResult(Source, "YAML with comments, anchors, text blocks or several documents stays as it is: writing it anew would lose them.");
        }
        else
        {
            string yaml = RenderAs(DataFormat.Yaml)!;
            result = DataDocumentParser.Parse(yaml, DataFormat.Yaml).Root is { } root && DataDocumentWriter.Write(root, DataFormat.Json, compact: true) == RenderAs(DataFormat.Json, compact: true)
                ? new TidyResult(yaml.TrimEnd())
                : new TidyResult(Source, "This YAML can't be written anew without changing a value, so it stays as it is.");
        }

        if (result.Text is { } text)
        {
            Source = text;
        }

        return result;
    }

    /// <summary>Minifies the source (JSON) or writes it as one-line flow YAML. Returns false when the source is invalid.</summary>
    public bool Minify() => Rewrite(Data.Format, compact: true);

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
        return root is null ? [] : DataTree.Flatten(root, _collapsed, Data.Filter);
    }

    /// <summary>Matches of the current filter.</summary>
    public DataSearchResult Search()
    {
        DataNode? root = Parse().Root;
        return root is null ? DataSearchResult.None : DataTree.Search(root, Data.Filter);
    }

    /// <summary>The source text as entered.</summary>
    public override string ToPlainText() => Data.Source.Trim();

    /// <summary>The title heading and the document in a fenced json/yaml block (pretty-printed when valid).</summary>
    public override string ToMarkdown(string title)
    {
        string body = RenderAs(Data.Format) ?? Data.Source.Trim();
        string language = Data.Format == DataFormat.Yaml ? "yaml" : "json";
        return MarkdownBlocks.Heading(title) + MarkdownBlocks.Fence(body, language);
    }

    private bool Rewrite(DataFormat target, bool compact)
    {
        string? text = RenderAs(target, compact);
        if (text is null)
        {
            return false;
        }

        // The structure is unchanged, so collapsed paths stay valid across pretty-print, minify and conversion.
        Data.Source = text;
        Data.Format = target;
        _parsed = null;

        return true;
    }

    private static DataViewerElementData FromRawText(string text) =>
        new() { Source = text, Format = DataDocumentParser.DetectFormat(text) };
}
