using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Maswadda.Application.Elements;

/// <summary>Parses JSON or YAML text into a <see cref="DataNode"/> tree, reporting errors with line and column.</summary>
public static partial class DataDocumentParser
{
    /// <summary>Largest tree the viewer builds (guards against YAML alias bombs and huge pastes).</summary>
    public const int MaxNodes = 200_000;

    /// <summary>Deepest nesting the viewer accepts.</summary>
    public const int MaxDepth = 256;

    private const string StrTag = "tag:yaml.org,2002:str";

    /// <summary>
    /// Guesses the format. Text starting with '{', '[' or '"' is JSON (so broken JSON still shows its error), except
    /// unquoted flow YAML such as <c>{a: 1}</c> that only YAML accepts. Anything else is YAML.
    /// </summary>
    public static DataFormat DetectFormat(string? source)
    {
        string trimmed = (source ?? string.Empty).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.Length == 0)
        {
            return DataFormat.Json;
        }

        if (trimmed[0] is not ('{' or '[' or '"'))
        {
            return DataFormat.Yaml;
        }

        bool onlyYamlAccepts = !trimmed.Contains('"', StringComparison.Ordinal) &&
                               !Parse(source, DataFormat.Json).IsValid &&
                               Parse(source, DataFormat.Yaml).IsValid;
        return onlyYamlAccepts ? DataFormat.Yaml : DataFormat.Json;
    }

    /// <summary>Parses <paramref name="source"/> in the given format. Never throws.</summary>
    public static DataParseResult Parse(string? source, DataFormat format)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return new DataParseResult(format, null, null);
        }

        return format == DataFormat.Yaml ? ParseYaml(source) : ParseJson(source);
    }

    private static DataParseResult ParseJson(string source)
    {
        string json = source.TrimStart('\uFEFF');
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions { MaxDepth = MaxDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var budget = new NodeBudget();
            DataNode root = FromJson(document.RootElement, null, null, "$", budget, 0);
            return new DataParseResult(DataFormat.Json, root, null);
        }
        catch (JsonException ex)
        {
            string message = JsonPositionSuffix().Replace(ex.Message, string.Empty)
                .Replace(" Change the reader options.", string.Empty, StringComparison.Ordinal)
                .Trim();
            int offset = CharOffset(json, ex.LineNumber ?? 0, ex.BytePositionInLine ?? 0);
            return new DataParseResult(DataFormat.Json, null, ElementDiagnostic.AtOffset(json, offset, message));
        }
        catch (DocumentTooLargeException ex)
        {
            return new DataParseResult(DataFormat.Json, null, new ElementDiagnostic(1, 1, ex.Message));
        }
    }

    private static DataParseResult ParseYaml(string source)
    {
        try
        {
            var stream = new YamlStream();
            using (var reader = new StringReader(source))
            {
                stream.Load(reader);
            }

            if (stream.Documents.Count == 0)
            {
                return new DataParseResult(DataFormat.Yaml, null, null);
            }

            var budget = new NodeBudget();
            DataNode root = FromYaml(stream.Documents[0].RootNode, null, null, "$", budget, 0);
            string? note = stream.Documents.Count > 1
                ? $"Showing the first of {stream.Documents.Count} YAML documents."
                : null;
            return new DataParseResult(DataFormat.Yaml, root, null, note);
        }
        catch (YamlException ex)
        {
            string message = YamlPositionPrefix().Replace(ex.Message, string.Empty).Trim();
            return new DataParseResult(DataFormat.Yaml, null, ElementDiagnostic.AtOffset(source, (int)ex.Start.Index, message));
        }
        catch (DocumentTooLargeException ex)
        {
            return new DataParseResult(DataFormat.Yaml, null, new ElementDiagnostic(1, 1, ex.Message));
        }
        catch (InvalidOperationException)
        {
            // YamlDotNet throws this (instead of a YamlException) on some malformed input, e.g. an unclosed flow sequence.
            return new DataParseResult(
                DataFormat.Yaml,
                null,
                ElementDiagnostic.AtOffset(
                    source,
                    LastGoodYamlOffset(source),
                    "The YAML cannot be read from here on: check for an unclosed bracket or quote, or wrong indentation."));
        }
    }

    /// <summary>Character offset just after the last YAML event that parsed cleanly.</summary>
    private static int LastGoodYamlOffset(string source)
    {
        var parser = new Parser(new StringReader(source));
        Mark last = Mark.Empty;
        try
        {
            while (parser.MoveNext())
            {
                last = parser.Current?.End ?? last;
            }
        }
        catch (Exception ex) when (ex is YamlException or InvalidOperationException)
        {
            // Expected: this walk stops where the document breaks.
        }

        return (int)last.Index;
    }

    private static DataNode FromJson(JsonElement element, string? key, int? index, string path, NodeBudget budget, int depth)
    {
        budget.Take(depth);
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var children = new List<DataNode>();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    children.Add(FromJson(property.Value, property.Name, null, DataNode.ChildPath(path, property.Name), budget, depth + 1));
                }

                return new DataNode(DataNodeKind.Object, key, index, path, null, children);
            }

            case JsonValueKind.Array:
            {
                var children = new List<DataNode>();
                int i = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    children.Add(FromJson(item, null, i, DataNode.ItemPath(path, i), budget, depth + 1));
                    i++;
                }

                return new DataNode(DataNodeKind.Array, key, index, path, null, children);
            }

            case JsonValueKind.String:
                return new DataNode(DataNodeKind.String, key, index, path, element.GetString());
            case JsonValueKind.Number:
                return new DataNode(DataNodeKind.Number, key, index, path, element.GetRawText());
            case JsonValueKind.True:
                return new DataNode(DataNodeKind.Boolean, key, index, path, "true");
            case JsonValueKind.False:
                return new DataNode(DataNodeKind.Boolean, key, index, path, "false");
            default:
                return new DataNode(DataNodeKind.Null, key, index, path, "null");
        }
    }

    private static DataNode FromYaml(YamlNode node, string? key, int? index, string path, NodeBudget budget, int depth)
    {
        budget.Take(depth);
        switch (node)
        {
            case YamlMappingNode mapping:
            {
                var children = new List<DataNode>(mapping.Children.Count);
                foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
                {
                    string childKey = pair.Key is YamlScalarNode scalarKey ? scalarKey.Value ?? string.Empty : pair.Key.ToString();
                    children.Add(FromYaml(pair.Value, childKey, null, DataNode.ChildPath(path, childKey), budget, depth + 1));
                }

                return new DataNode(DataNodeKind.Object, key, index, path, null, children);
            }

            case YamlSequenceNode sequence:
            {
                var children = new List<DataNode>(sequence.Children.Count);
                for (int i = 0; i < sequence.Children.Count; i++)
                {
                    children.Add(FromYaml(sequence.Children[i], null, i, DataNode.ItemPath(path, i), budget, depth + 1));
                }

                return new DataNode(DataNodeKind.Array, key, index, path, null, children);
            }

            case YamlScalarNode scalar:
            {
                string value = scalar.Value ?? string.Empty;
                string tag = scalar.Tag.IsEmpty ? string.Empty : scalar.Tag.Value;
                if (tag == StrTag || (tag.Length == 0 && scalar.Style is not ScalarStyle.Plain and not ScalarStyle.Any))
                {
                    return new DataNode(DataNodeKind.String, key, index, path, value);
                }

                (DataNodeKind kind, string canonical) = YamlScalarResolver.Resolve(value);
                return new DataNode(kind, key, index, path, canonical);
            }

            default:
                return new DataNode(DataNodeKind.Null, key, index, path, "null");
        }
    }

    /// <summary>Converts the reader's 0-based line number and UTF-8 byte position in that line into a character offset.</summary>
    private static int CharOffset(string source, long lineNumber, long bytePositionInLine)
    {
        int lineStart = 0;
        for (long line = 0; line < lineNumber; line++)
        {
            int next = source.IndexOf('\n', lineStart);
            if (next < 0)
            {
                return source.Length;
            }

            lineStart = next + 1;
        }

        int lineEnd = source.IndexOf('\n', lineStart);
        string lineText = source[lineStart..(lineEnd < 0 ? source.Length : lineEnd)];
        byte[] bytes = Encoding.UTF8.GetBytes(lineText);
        int count = (int)Math.Clamp(bytePositionInLine, 0, bytes.Length);
        return lineStart + Encoding.UTF8.GetCharCount(bytes, 0, count);
    }

    [GeneratedRegex(@"\s*(Path: \S*\s*\|\s*)?LineNumber: \d+ \| BytePositionInLine: \d+\.?\s*$")]
    private static partial Regex JsonPositionSuffix();

    [GeneratedRegex(@"^\(Line: \d+, Col: \d+, Idx: \d+\) - \(Line: \d+, Col: \d+, Idx: \d+\):\s*")]
    private static partial Regex YamlPositionPrefix();

    private sealed class NodeBudget
    {
        private int _remaining = MaxNodes;

        public void Take(int depth)
        {
            if (depth > MaxDepth)
            {
                throw new DocumentTooLargeException($"The document is nested deeper than {MaxDepth} levels.");
            }

            if (--_remaining < 0)
            {
                throw new DocumentTooLargeException($"The document has more than {MaxNodes:N0} values; the viewer stops there.");
            }
        }
    }

    private sealed class DocumentTooLargeException(string message) : Exception(message);
}
