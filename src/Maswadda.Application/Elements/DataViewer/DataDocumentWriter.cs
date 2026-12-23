using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Maswadda.Application.Elements.DataViewer;

/// <summary>Writes a <see cref="DataNode"/> tree as JSON or YAML, pretty or compact, with "\n" line breaks.</summary>
public static class DataDocumentWriter
{
    /// <summary>Writes the tree in <paramref name="format"/>; compact means minified JSON or single-line flow YAML.</summary>
    public static string Write(DataNode root, DataFormat format, bool compact = false) =>
        format == DataFormat.Yaml ? ToYaml(root, compact) : ToJson(root, !compact);

    /// <summary>Writes JSON, indented by two spaces or minified. Non-ASCII text is kept readable (not \u-escaped).</summary>
    public static string ToJson(DataNode root, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(root);
        var buffer = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = indented,
            IndentSize = 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = DataDocumentParser.MaxDepth + 8
        };

        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            WriteJson(writer, root);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Writes block-style YAML (two-space indent), or one-line flow style when <paramref name="flow"/> is true.</summary>
    public static string ToYaml(DataNode root, bool flow = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        using var text = new StringWriter();
        var emitter = new Emitter(text, 2, 1_000_000, false);
        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart(null, null, true));
        WriteYaml(emitter, root, flow);
        emitter.Emit(new DocumentEnd(true));
        emitter.Emit(new StreamEnd());

        string yaml = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        if (yaml.EndsWith("\n...", StringComparison.Ordinal))
        {
            yaml = yaml[..^4].TrimEnd('\n');
        }
        else if (yaml == "...")
        {
            yaml = string.Empty;
        }

        return yaml;
    }

    private static void WriteJson(Utf8JsonWriter writer, DataNode node)
    {
        switch (node.Kind)
        {
            case DataNodeKind.Object:
                writer.WriteStartObject();
                foreach (DataNode child in node.Children)
                {
                    writer.WritePropertyName(child.Key ?? string.Empty);
                    WriteJson(writer, child);
                }

                writer.WriteEndObject();
                break;
            case DataNodeKind.Array:
                writer.WriteStartArray();
                foreach (DataNode child in node.Children)
                {
                    WriteJson(writer, child);
                }

                writer.WriteEndArray();
                break;
            case DataNodeKind.String:
                writer.WriteStringValue(node.Scalar);
                break;
            case DataNodeKind.Number when node.Scalar is not null && YamlScalarResolver.IsJsonNumber(node.Scalar):
                // JsonElement.WriteTo keeps the exact number text and, unlike WriteRawValue, honours indentation.
                using (JsonDocument number = JsonDocument.Parse(node.Scalar))
                {
                    number.RootElement.WriteTo(writer);
                }

                break;
            case DataNodeKind.Number:
                // JSON has no infinity or NaN; keep the YAML spelling as a string rather than losing the value.
                writer.WriteStringValue(node.Scalar);
                break;
            case DataNodeKind.Boolean:
                writer.WriteBooleanValue(node.Scalar == "true");
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void WriteYaml(IEmitter emitter, DataNode node, bool flow)
    {
        switch (node.Kind)
        {
            case DataNodeKind.Object:
                emitter.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, true, flow ? MappingStyle.Flow : MappingStyle.Block));
                foreach (DataNode child in node.Children)
                {
                    EmitString(emitter, child.Key ?? string.Empty, flow, isKey: true);
                    WriteYaml(emitter, child, flow);
                }

                emitter.Emit(new MappingEnd());
                break;
            case DataNodeKind.Array:
                emitter.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, flow ? SequenceStyle.Flow : SequenceStyle.Block));
                foreach (DataNode child in node.Children)
                {
                    WriteYaml(emitter, child, flow);
                }

                emitter.Emit(new SequenceEnd());
                break;
            case DataNodeKind.String:
                EmitString(emitter, node.Scalar ?? string.Empty, flow, isKey: false);
                break;
            default:
                emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, node.Scalar ?? "null", ScalarStyle.Plain, true, false));
                break;
        }
    }

    private static void EmitString(IEmitter emitter, string value, bool flow, bool isKey)
    {
        ScalarStyle style;
        if (value.Contains('\n', StringComparison.Ordinal))
        {
            style = flow || isKey ? ScalarStyle.DoubleQuoted : ScalarStyle.Literal;
        }
        else if (YamlScalarResolver.StringNeedsQuotes(value))
        {
            style = ScalarStyle.DoubleQuoted;
        }
        else
        {
            style = ScalarStyle.Any;
        }

        emitter.Emit(new Scalar(AnchorName.Empty, TagName.Empty, value, style, true, true));
    }
}
