using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Maswadda.Application.Variables;

namespace Maswadda.Application.McpCards;

public enum McpFieldKind
{
    Text = 0,
    Number = 1,
    YesNo = 2,
    Choice = 3,
    Json = 4
}

/// <summary>One field of a tool, made from its own description of its parameters.</summary>
/// <param name="Name">The parameter; empty for one field that holds all of them as JSON.</param>
/// <param name="Options">What a choice offers, as shown and stored.</param>
/// <param name="Default">What the server uses when nothing is sent, if it says so.</param>
public sealed record McpField(string Name, McpFieldKind Kind, bool IsRequired, string Description, IReadOnlyList<string> Options, string Default)
{
    internal IReadOnlyList<JsonNode?> OptionValues { get; init; } = [];

    internal bool IsWhole { get; init; }
}

/// <summary>What would be sent, ready to send and ready to show.</summary>
public sealed class McpArguments
{
    private readonly IReadOnlyDictionary<string, string> _secrets;

    internal McpArguments(JsonObject toSend, JsonObject toShow, IReadOnlyDictionary<string, string> secrets)
    {
        ToSend = toSend;
        ToShow = McpToolForm.Write(toShow, isIndented: true);
        _secrets = secrets;
    }

    /// <summary>With the values of secrets: it must not be shown, stored or logged.</summary>
    public JsonObject ToSend { get; }

    /// <summary>The same as text, with the names of secrets in place of their values.</summary>
    public string ToShow { get; }

    public IReadOnlyList<string> SecretNames => [.. _secrets.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Puts the name back wherever a server repeats the value of a secret.</summary>
    public string Hide(string text)
    {
        foreach ((string name, string value) in _secrets.OrderByDescending(s => s.Value.Length))
        {
            string shown = "{{" + name + "}}";
            foreach (string written in new[] { value, JsonEncodedText.Encode(value).Value, JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value, Uri.EscapeDataString(value) }.Distinct())
            {
                text = text.Replace(written, shown, StringComparison.Ordinal);
            }
        }

        return text;
    }
}

/// <summary>The fields of a tool, and what the user typed in them as the tool's arguments.</summary>
public static class McpToolForm
{
    /// <summary>Stands for the text that a run was given, such as the text of a hook.</summary>
    public const string Input = "input";

    private const int MaxFields = 100;

    public static IReadOnlyList<McpField> Read(string? schema)
    {
        try
        {
            return ReadCore(schema);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return []; // the same name twice: no form can be made of it
        }
    }

    private static IReadOnlyList<McpField> ReadCore(string? schema)
    {
        JsonObject? root = Parse(schema);
        if (root is null)
        {
            return [];
        }

        root = Resolve(root, root);
        if (root["properties"] is not JsonObject { Count: > 0 } properties)
        {
            bool takesMore = root["additionalProperties"] is JsonObject || IsTrue(root["additionalProperties"]) || root.ContainsKey("anyOf") || root.ContainsKey("oneOf") || root.ContainsKey("allOf");
            return takesMore ? [new McpField(string.Empty, McpFieldKind.Json, false, "The arguments of the tool as a JSON object", [], string.Empty) { IsWhole = true }] : [];
        }

        HashSet<string> required = [.. (root["required"] as JsonArray ?? []).Select(TextOf).OfType<string>()];
        return [.. properties.Take(MaxFields).Select(p => Field(p.Key, p.Value as JsonObject ?? [], required.Contains(p.Key), root))];
    }

    /// <param name="input">A text for this run: it goes where <c>{{input}}</c> is, else into the first empty text field.</param>
    /// <exception cref="McpToolException">Something is missing or not valid; the message is for the user.</exception>
    public static async Task<McpArguments> FillAsync(McpToolData data, string? input, Func<string, Task<VariableText>> resolve)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(resolve);
        IReadOnlyList<McpField> fields = Read(data.Schema);
        var filler = new Filler(input, resolve);
        bool isPlaced = input is null || fields.Any(f => VariableSyntax.Names(ValueOf(f)).Contains(Input, StringComparer.OrdinalIgnoreCase));
        McpField? takesInput = isPlaced ? null
            : fields.FirstOrDefault(f => f is { Kind: McpFieldKind.Text, IsRequired: true } && ValueOf(f).Length == 0) ?? fields.FirstOrDefault(f => f.Kind == McpFieldKind.Text && ValueOf(f).Length == 0);

        JsonObject toSend = [], toShow = [];
        List<string> empty = [];
        foreach (McpField field in fields)
        {
            string typed = ValueOf(field);
            if (field == takesInput)
            {
                toSend[field.Name] = input;
                toShow[field.Name] = input;
            }
            else if (string.IsNullOrWhiteSpace(typed) && !(field.Kind == McpFieldKind.Text && typed.Length > 0))
            {
                if (field is { Kind: McpFieldKind.YesNo, IsRequired: true })
                {
                    toSend[field.Name] = false;
                    toShow[field.Name] = false;
                }
                else if (field.IsRequired)
                {
                    empty.Add(field.Name);
                }
            }
            else
            {
                (JsonNode? real, JsonNode? shown) = await ValueAsync(field, typed, filler).ConfigureAwait(false);
                if (field.IsWhole)
                {
                    toSend = real as JsonObject ?? throw new McpToolException("The arguments must be a JSON object, such as {\"name\": \"value\"}.");
                    toShow = (JsonObject)shown!;
                }
                else
                {
                    toSend[field.Name] = real;
                    toShow[field.Name] = shown;
                }
            }
        }

        if (empty.Count > 0)
        {
            throw new McpToolException($"Not sent. Fill in: {string.Join(", ", empty)}.");
        }

        if (filler.Missing.Count > 0)
        {
            throw new McpToolException($"Not sent. No value for: {string.Join(", ", filler.Missing)}.");
        }

        return new McpArguments(toSend, toShow, filler.Secrets);

        string ValueOf(McpField field) => data.Values.GetValueOrDefault(field.Name, string.Empty);
    }

    internal static string Write(JsonNode node, bool isIndented) =>
        node.ToJsonString(new JsonSerializerOptions { WriteIndented = isIndented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static async Task<(JsonNode? Real, JsonNode? Shown)> ValueAsync(McpField field, string typed, Filler filler)
    {
        switch (field.Kind)
        {
            case McpFieldKind.YesNo:
                bool yes = typed == "true";
                return (yes, yes);
            case McpFieldKind.Choice:
                int option = field.Options.ToList().IndexOf(typed);
                return option < 0
                    ? throw new McpToolException($"Not sent. “{field.Name}” has no choice “{McpToolData.Cut(typed, 60)}”.")
                    : (field.OptionValues[option]?.DeepClone(), field.OptionValues[option]?.DeepClone());
            case McpFieldKind.Number:
                VariableText number = await filler.FillAsync(typed).ConfigureAwait(false);
                if (filler.Missing.Count > 0)
                {
                    return (null, null); // the caller names them
                }

                JsonNode? value = NumberOf(number.Text) ?? throw new McpToolException($"Not sent. “{field.Name}” is not a number.");
                return (value, number.HasSecret ? JsonValue.Create(filler.Shown(typed)) : value.DeepClone());
            case McpFieldKind.Json:
                try
                {
                    return await FillAllAsync(JsonNode.Parse(typed), filler).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException)
                {
                    string where = (ex as JsonException)?.LineNumber is { } line ? $" (line {line + 1})" : string.Empty;
                    throw new McpToolException($"Not sent. {(field.IsWhole ? "The arguments are" : $"“{field.Name}” is")} not valid JSON{where}. Write a {{{{name}}}} between quotes.");
                }

            default:
                return ((await filler.FillAsync(typed).ConfigureAwait(false)).Text, filler.Shown(typed));
        }
    }

    // Only whole texts inside the JSON are filled in, so a value can't add anything to it.
    private static async Task<(JsonNode? Real, JsonNode? Shown)> FillAllAsync(JsonNode? node, Filler filler)
    {
        switch (node)
        {
            case JsonObject source:
                JsonObject real = [], shown = [];
                foreach ((string name, JsonNode? value) in source)
                {
                    (real[name], shown[name]) = await FillAllAsync(value, filler).ConfigureAwait(false);
                }

                return (real, shown);
            case JsonArray source:
                JsonArray realList = [], shownList = [];
                foreach (JsonNode? value in source)
                {
                    (JsonNode? one, JsonNode? other) = await FillAllAsync(value, filler).ConfigureAwait(false);
                    realList.Add(one);
                    shownList.Add(other);
                }

                return (realList, shownList);
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                string text = value.GetValue<string>();
                return ((await filler.FillAsync(text).ConfigureAwait(false)).Text, filler.Shown(text));
            default:
                return (node?.DeepClone(), node?.DeepClone());
        }
    }

    private static JsonNode? NumberOf(string text)
    {
        text = text.Trim();
        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out decimal number) ? JsonValue.Create(number) : null;
    }

    private static McpField Field(string name, JsonObject schema, bool isRequired, JsonObject root)
    {
        string? description = TextOf(schema["description"]);
        string byDefault = schema["default"] is { } value ? Label(value) : string.Empty;
        schema = Resolve(schema, root);
        description ??= TextOf(schema["description"]) ?? string.Empty;
        if (schema["enum"] is JsonArray { Count: > 0 } options && options.All(o => o is null or JsonValue))
        {
            List<JsonNode?> values = [.. options.Where(o => o is not null).DistinctBy(Label)];
            return new McpField(name, McpFieldKind.Choice, isRequired, description, [.. values.Select(Label)], byDefault) { OptionValues = values };
        }

        List<string> types = [.. (schema["type"] is JsonArray several ? several.Select(TextOf) : [TextOf(schema["type"])]).OfType<string>().Where(t => t != "null")];
        McpFieldKind kind = types is not [var type] ? McpFieldKind.Json : type switch
        {
            "string" => McpFieldKind.Text,
            "number" or "integer" => McpFieldKind.Number,
            "boolean" => McpFieldKind.YesNo,
            _ => McpFieldKind.Json
        };
        return new McpField(name, kind, isRequired, description, [], byDefault);
    }

    // Follows a reference inside the schema, and "this or nothing".
    private static JsonObject Resolve(JsonObject schema, JsonObject root)
    {
        for (int step = 0; step < 8; step++)
        {
            if (TextOf(schema["$ref"]) is { } reference && reference.StartsWith("#/", StringComparison.Ordinal) && At(root, reference[2..]) is { } target)
            {
                schema = target;
            }
            else if ((schema["anyOf"] ?? schema["oneOf"]) is JsonArray either && !schema.ContainsKey("properties") &&
                either.OfType<JsonObject>().Where(o => TextOf(o["type"]) != "null").ToList() is [var only])
            {
                schema = only;
            }
            else
            {
                break;
            }
        }

        return schema;
    }

    private static JsonObject? At(JsonObject root, string path)
    {
        JsonNode? found = root;
        foreach (string part in path.Split('/'))
        {
            found = (found as JsonObject)?[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
        }

        return found as JsonObject;
    }

    private static JsonObject? Parse(string? schema)
    {
        try
        {
            return string.IsNullOrWhiteSpace(schema) ? null : JsonNode.Parse(schema) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsTrue(JsonNode? node) => node?.GetValueKind() == JsonValueKind.True;

    private static string? TextOf(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    private static string Label(JsonNode? value) => TextOf(value) ?? value?.ToJsonString() ?? string.Empty;

    /// <summary>
    /// Fills in the names one by one: a value, also the text of the run, is put in once and never read for names again, so a text from
    /// outside can't ask for a secret.
    /// </summary>
    private sealed class Filler(string? input, Func<string, Task<VariableText>> resolve)
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Secrets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Missing { get; } = [];

        public async Task<VariableText> FillAsync(string text)
        {
            foreach (string name in VariableSyntax.Names(text).Where(n => !_values.ContainsKey(n)))
            {
                if (input is not null && name.Equals(Input, StringComparison.OrdinalIgnoreCase))
                {
                    _values[name] = input;
                    continue;
                }

                VariableText found = await resolve("{{" + name + "}}").ConfigureAwait(false);
                if (found.Missing.Count > 0)
                {
                    if (!Missing.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        Missing.Add(name);
                    }

                    continue;
                }

                _values[name] = found.Text;
                if (found is { HasSecret: true, Text.Length: > 0 })
                {
                    Secrets[name] = found.Text;
                }
            }

            return new VariableText(VariableSyntax.Replace(text, _values.GetValueOrDefault), [], VariableSyntax.Names(text).Any(Secrets.ContainsKey));
        }

        /// <summary>A text that was filled in, with the names of secrets as written.</summary>
        public string Shown(string text) => VariableSyntax.Replace(text, name => Secrets.ContainsKey(name) ? null : _values.GetValueOrDefault(name));
    }
}

/// <summary>A tool that can't be run, with a message for the user. It holds no secret.</summary>
public sealed class McpToolException(string message) : Exception(message);
