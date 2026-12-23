using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.DataViewer;

/// <summary>Text format of a data viewer document.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataFormat>))]
public enum DataFormat
{
    Json,
    Yaml
}

/// <summary>Value type of a node in a parsed JSON/YAML tree.</summary>
public enum DataNodeKind
{
    Object,
    Array,
    String,
    Number,
    Boolean,
    Null
}

/// <summary>One node of a parsed JSON or YAML document: an object, array or scalar value.</summary>
public sealed partial class DataNode
{
    private const int PreviewLength = 120;

    internal DataNode(DataNodeKind kind, string? key, int? index, string path, string? scalar, IReadOnlyList<DataNode>? children = null)
    {
        Kind = kind;
        Key = key;
        Index = index;
        Path = path;
        Scalar = scalar;
        Children = children ?? [];
    }

    public DataNodeKind Kind { get; }

    /// <summary>Property name when the parent is an object.</summary>
    public string? Key { get; }

    /// <summary>Position when the parent is an array.</summary>
    public int? Index { get; }

    /// <summary>JSONPath-style location, e.g. <c>$.users[0].name</c> or <c>$['odd key']</c>; the root is <c>$</c>.</summary>
    public string Path { get; }

    /// <summary>
    /// Scalar value as text: the string itself, the number text (valid JSON when possible; ".inf"/".nan" for YAML
    /// specials), "true"/"false" or "null". Null for objects and arrays.
    /// </summary>
    public string? Scalar { get; }

    public IReadOnlyList<DataNode> Children { get; }

    public bool IsContainer => Kind is DataNodeKind.Object or DataNodeKind.Array;

    public bool HasChildren => Children.Count > 0;

    /// <summary>Row label: the key, "[index]" for array items, or "root".</summary>
    public string Label => Key ?? (Index is int i ? $"[{i}]" : "root");

    /// <summary>Lowercase value type, e.g. "object", "array", "string", "number", "boolean", "null".</summary>
    public string TypeLabel => Kind.ToString().ToLowerInvariant();

    /// <summary>Short value text for a tree row: quoted strings, "{3 keys}", "[5 items]", or the scalar.</summary>
    public string ValuePreview => Kind switch
    {
        DataNodeKind.Object => Children.Count == 1 ? "{1 key}" : $"{{{Children.Count} keys}}",
        DataNodeKind.Array => Children.Count == 1 ? "[1 item]" : $"[{Children.Count} items]",
        DataNodeKind.String => "\"" + Shorten(Scalar ?? string.Empty) + "\"",
        _ => Scalar ?? "null"
    };

    internal static string ChildPath(string parentPath, string key) =>
        IdentifierPattern().IsMatch(key)
            ? $"{parentPath}.{key}"
            : $"{parentPath}['{key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}']";

    internal static string ItemPath(string parentPath, int index) => $"{parentPath}[{index}]";

    private static string Shorten(string text)
    {
        string single = text.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", "⏎", StringComparison.Ordinal);
        return single.Length <= PreviewLength ? single : single[..PreviewLength] + "…";
    }

    [GeneratedRegex("^[A-Za-z_$][A-Za-z0-9_$]*$")]
    private static partial Regex IdentifierPattern();
}

/// <summary>A validation error with a 1-based line and column in the source text.</summary>
public sealed record DataParseError(string Message, int Line, int Column)
{
    public override string ToString() => $"Line {Line}, column {Column}: {Message}";
}

/// <summary>Outcome of parsing a document: a tree, an error, or nothing (empty source).</summary>
public sealed record DataParseResult(DataFormat Format, DataNode? Root, DataParseError? Error, string? Note = null)
{
    public bool IsValid => Root is not null && Error is null;

    public bool IsEmpty => Root is null && Error is null;
}

/// <summary>A visible row of a flattened tree.</summary>
public sealed record DataTreeRow(DataNode Node, int Depth, bool IsExpanded, bool IsMatch);

/// <summary>
/// Search outcome: matching node paths, every path that must stay visible to show them, and the ancestors of matches
/// (which a filtered tree shows expanded).
/// </summary>
public sealed record DataSearchResult(
    int MatchCount,
    IReadOnlySet<string> MatchPaths,
    IReadOnlySet<string> VisiblePaths,
    IReadOnlySet<string> AncestorPaths)
{
    public static DataSearchResult None { get; } = new(0, new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
}
