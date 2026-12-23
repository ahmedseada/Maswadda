using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Maps a JSON/YAML data tree to outline rows and back, so a DataViewer converts to a Tree (and bullets, tables) and an
/// outline converts to JSON. Objects become "key: value" rows (containers as a "key" row with children), arrays become
/// their items ("[0]" rows for nested containers).
/// </summary>
public static partial class OutlineData
{
    /// <summary>The data tree as outline rows (the root's members at level 0).</summary>
    public static IReadOnlyList<OutlineItem> ToOutline(DataNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var items = new List<OutlineItem>();
        if (root.IsContainer)
        {
            foreach (DataNode child in root.Children)
            {
                Emit(child, 0, items);
            }
        }
        else
        {
            items.Add(new OutlineItem(ScalarText(root), 0));
        }

        return items;
    }

    /// <summary>
    /// Builds indented JSON from outline rows. Sibling groups of plain rows (or "[n]" rows) become arrays; groups with
    /// "key: value" rows or rows with children become objects. Returns the JSON and whether any row had to be read as a
    /// key with an empty value (reported as a loss).
    /// </summary>
    public static (string Json, bool CoercedRows) ToJson(IReadOnlyList<OutlineItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        List<Node> roots = BuildTree(items);
        bool coerced = false;
        JsonNode? value = BuildContainer(roots, ref coerced);
        string json = value?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, IndentSize = 2 }) ?? "{}";
        return (json.Replace("\r\n", "\n", StringComparison.Ordinal), coerced);
    }

    /// <summary>Reads a scalar from row text: JSON literals, numbers in JSON form, quoted strings, "{}"/"[]", else text.</summary>
    public static JsonNode? ParseScalar(string text)
    {
        string value = text.Trim();
        switch (value)
        {
            case "null":
                return null;
            case "true":
                return JsonValue.Create(true);
            case "false":
                return JsonValue.Create(false);
            case "{}":
                return new JsonObject();
            case "[]":
                return new JsonArray();
        }

        if (JsonNumber().IsMatch(value) && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number))
        {
            return value.Contains('e', StringComparison.OrdinalIgnoreCase)
                ? JsonValue.Create(double.Parse(value, CultureInfo.InvariantCulture))
                : JsonValue.Create(number);
        }

        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            try
            {
                return JsonValue.Create(JsonSerializer.Deserialize<string>(value));
            }
            catch (JsonException)
            {
                // Not a valid JSON string literal: keep the text as typed.
            }
        }

        return JsonValue.Create(value);
    }

    private static void Emit(DataNode node, int level, List<OutlineItem> items)
    {
        string? label = node.Key;
        if (node.IsContainer)
        {
            if (node.Children.Count == 0)
            {
                string empty = node.Kind == DataNodeKind.Object ? "{}" : "[]";
                items.Add(new OutlineItem(label is null ? empty : $"{label}: {empty}", level));
                return;
            }

            items.Add(new OutlineItem(label ?? $"[{node.Index}]", level));
            foreach (DataNode child in node.Children)
            {
                Emit(child, level + 1, items);
            }

            return;
        }

        string scalar = ScalarText(node);
        items.Add(new OutlineItem(label is null ? scalar : $"{label}: {scalar}", level));
    }

    /// <summary>Scalar text that reads back to the same type: strings that look like numbers or literals are quoted.</summary>
    private static string ScalarText(DataNode node)
    {
        string scalar = node.Scalar ?? "null";
        if (node.Kind != DataNodeKind.String)
        {
            return scalar;
        }

        bool ambiguous = scalar.Length == 0 || scalar != scalar.Trim() || scalar is "null" or "true" or "false" or "{}" or "[]" ||
                         JsonNumber().IsMatch(scalar) || (scalar.StartsWith('"') && scalar.EndsWith('"')) || scalar.Contains('\n');
        return ambiguous ? JsonSerializer.Serialize(scalar, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) : scalar;
    }

    private static JsonNode? BuildContainer(List<Node> siblings, ref bool coerced)
    {
        bool isArray = siblings.All(s => IndexLabel().IsMatch(s.Text) || (s.Children.Count == 0 && !ContentShaping.TrySplitKeyValue(s.Text, out _, out _)));
        if (isArray)
        {
            var array = new JsonArray();
            foreach (Node sibling in siblings)
            {
                if (sibling.Children.Count > 0)
                {
                    JsonNode? inner = BuildContainer(sibling.Children, ref coerced);
                    array.Add(IndexLabel().IsMatch(sibling.Text) ? inner : new JsonObject { [sibling.Text] = inner });
                }
                else
                {
                    array.Add(IndexLabel().IsMatch(sibling.Text) ? null : ParseScalar(sibling.Text));
                }
            }

            return array;
        }

        var obj = new JsonObject();
        foreach (Node sibling in siblings)
        {
            string key;
            JsonNode? value;
            if (sibling.Children.Count > 0)
            {
                key = sibling.Text;
                value = BuildContainer(sibling.Children, ref coerced);
            }
            else if (ContentShaping.TrySplitKeyValue(sibling.Text, out string k, out string v))
            {
                key = k;
                value = ParseScalar(v);
            }
            else
            {
                key = sibling.Text;
                value = null;
                coerced = true;
            }

            string unique = key;
            for (int n = 2; obj.ContainsKey(unique); n++)
            {
                unique = $"{key} ({n})";
                coerced = true;
            }

            obj[unique] = value;
        }

        return obj;
    }

    private static List<Node> BuildTree(IReadOnlyList<OutlineItem> items)
    {
        var roots = new List<Node>();
        var stack = new List<(int Level, Node Node)>();
        foreach (OutlineItem item in items)
        {
            var node = new Node(item.Text);
            while (stack.Count > 0 && stack[^1].Level >= item.Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            if (stack.Count == 0)
            {
                roots.Add(node);
            }
            else
            {
                stack[^1].Node.Children.Add(node);
            }

            stack.Add((item.Level, node));
        }

        return roots;
    }

    private sealed class Node(string text)
    {
        public string Text { get; } = text;

        public List<Node> Children { get; } = [];
    }

    [GeneratedRegex(@"^-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?$")]
    private static partial Regex JsonNumber();

    [GeneratedRegex(@"^\[\d+\]$")]
    private static partial Regex IndexLabel();
}
