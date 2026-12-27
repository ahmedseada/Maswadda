using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Maswadda.Application.FillCard;

/// <summary>A field of an answer that does not fit; the message is for the user.</summary>
internal sealed class FillFieldException(string message) : Exception(message);

/// <summary>Reads the fields of an answer strictly: a wrong value or a field the card does not have is named, not mended.</summary>
internal sealed class FillFields
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly JsonObject _object;
    private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);

    public FillFields(JsonObject fields) => _object = fields;

    public static FillFields Of(string answer)
    {
        try
        {
            return JsonNode.Parse(answer) is JsonObject fields ? new FillFields(fields) : throw new FillFieldException("The answer is not one JSON object with the card's fields.");
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new FillFieldException("The answer is not JSON.");
        }
    }

    public static string Write(JsonNode node) => node.ToJsonString(Indented);

    /// <summary>The value as text; null when the field is not there or is null.</summary>
    public string? Text(string name) => Node(name) switch
    {
        null => null,
        JsonValue value => value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>().Trim() : value.ToJsonString(),
        _ => throw Wrong(name, "is not a text")
    };

    public decimal? Number(string name, decimal min, decimal max)
    {
        string? text = Text(name);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return !decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out decimal number) ? throw Wrong(name, "is not a number")
            : number < min || number > max ? throw Wrong(name, $"must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}")
            : number;
    }

    public int? Whole(string name, int min, int max) => Number(name, min, max) is not { } number ? null
        : number == decimal.Truncate(number) ? (int)number : throw Wrong(name, "is not a whole number");

    public bool? YesNo(string name) => Text(name)?.ToLowerInvariant() switch
    {
        null or "" => null,
        "true" => true,
        "false" => false,
        _ => throw Wrong(name, "is not true or false")
    };

    public T? Choice<T>(string name)
        where T : struct, Enum
    {
        string? text = Text(name);
        return string.IsNullOrEmpty(text) ? null
            : !char.IsAsciiLetter(text[0]) || !Enum.TryParse(text, ignoreCase: true, out T value) || !Enum.IsDefined(value) ? throw Wrong(name, $"“{text}” is not a choice of this card")
            : value;
    }

    /// <summary>{"name": "value"} as pairs; null when the field is not there.</summary>
    public IReadOnlyList<(string Name, string Value)>? Pairs(string name)
    {
        if (Node(name) is not { } node)
        {
            return null;
        }

        var fields = new FillFields(node as JsonObject ?? throw Wrong(name, "is not a list of names with values"));
        return [.. fields._object.Select(p => (p.Key, fields.Text(p.Key) ?? string.Empty))];
    }

    public IReadOnlyList<FillFields>? Items(string name) => Node(name) is not { } node ? null
        : node is JsonArray list && list.All(i => i is JsonObject) ? [.. list.Select(i => new FillFields((JsonObject)i!))]
        : throw Wrong(name, "is not a list");

    public JsonNode? Node(string name)
    {
        _read.Add(name);
        return _object.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    /// <summary>Call it after all fields: names one the card does not have, and an answer without any field.</summary>
    public void End()
    {
        if (_object.FirstOrDefault(p => !_read.Contains(p.Key)).Key is { } other)
        {
            throw new FillFieldException($"The answer has the field “{other}”, which this card does not have.");
        }

        if (_object.All(p => p.Value is null))
        {
            throw new FillFieldException("The answer has no field of this card.");
        }
    }

    /// <summary>Fields as lines for a reader: "name: Ali", and a list with a dash for each entry.</summary>
    public static string Lines(JsonNode? node)
    {
        var text = new StringBuilder();
        Add(text, node, 0);
        return text.ToString().TrimEnd('\n');
    }

    private static void Add(StringBuilder text, JsonNode? node, int depth)
    {
        string indent = new(' ', depth * 2);
        if (node is JsonArray list)
        {
            foreach (JsonNode? item in list)
            {
                int start = text.Length;
                Add(text, item, depth + 1);
                if (text.Length > start)
                {
                    text[start + (depth * 2)] = '-';
                }
            }
        }
        else if (node is JsonObject fields)
        {
            foreach ((string name, JsonNode? value) in fields)
            {
                switch (value)
                {
                    case null or JsonObject { Count: 0 } or JsonArray { Count: 0 }:
                        break;
                    case JsonValue plain when Plain(plain) is var words && !words.Contains('\n', StringComparison.Ordinal):
                        text.Append(indent).Append(name).Append(": ").Append(words).Append('\n');
                        break;
                    default:
                        text.Append(indent).Append(name).Append(":\n");
                        Add(text, value, depth + 1);
                        break;
                }
            }
        }
        else if (node is not null)
        {
            foreach (string line in Plain(node).Split('\n'))
            {
                text.Append(indent).Append(line).Append('\n');
            }
        }
    }

    private static string Plain(JsonNode value) => value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();

    private static FillFieldException Wrong(string name, string what) => new($"“{name}” in the answer {what}.");
}
