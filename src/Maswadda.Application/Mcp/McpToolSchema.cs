using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Maswadda.Application.Mcp;

/// <summary>
/// Typed arguments to JSON schema and back: the schema comes from the argument class (property names in snake_case,
/// <see cref="DescriptionAttribute"/> as descriptions, <c>required</c> members as required, data annotations such as
/// <see cref="RangeAttribute"/> as limits), and parsing applies the same rules plus the data annotations.
/// </summary>
public static class McpToolSchema
{
    private static readonly ConcurrentDictionary<Type, JsonObject> Cache = new();

    /// <summary>A fresh copy of the schema of <typeparamref name="TArgs"/>.</summary>
    public static JsonObject For<TArgs>() => For(typeof(TArgs));

    public static JsonObject For(Type argumentsType) =>
        (JsonObject)Cache.GetOrAdd(argumentsType, Build).DeepClone();

    /// <summary>Reads and validates arguments; returns null and the reason when they are not valid.</summary>
    public static TArgs? Parse<TArgs>(JsonObject? arguments, out string? error) where TArgs : class
    {
        TArgs? value;
        try
        {
            value = (arguments ?? []).Deserialize<TArgs>(McpJson.Options);
        }
        catch (JsonException ex)
        {
            error = Describe(ex);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return null;
        }

        if (value is null)
        {
            error = "Arguments must be a JSON object.";
            return null;
        }

        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(value, new ValidationContext(value), results, validateAllProperties: true))
        {
            error = string.Join(" ", results.Select(r => r.ErrorMessage).Where(m => !string.IsNullOrWhiteSpace(m)));
            return null;
        }

        error = null;
        return value;
    }

    private static string Describe(JsonException ex)
    {
        string message = ex.Message;
        int cut = message.IndexOf(" Path:", StringComparison.Ordinal);
        if (cut > 0)
        {
            message = message[..cut];
        }

        string path = string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? string.Empty : ex.Path.TrimStart('$', '.');
        if (message.Contains("could not be mapped", StringComparison.Ordinal))
        {
            return $"Unknown argument '{path}'.";
        }

        if (message.Contains("missing required properties", StringComparison.Ordinal))
        {
            int start = message.IndexOf("including:", StringComparison.Ordinal);
            string names = start >= 0 ? message[(start + "including:".Length)..].Trim().TrimEnd('.') : string.Empty;
            return $"Missing required argument(s): {names}.";
        }

        return path.Length > 0 ? $"Argument '{path}' is not valid: {message}" : message;
    }

    private static JsonObject Build(Type type)
    {
        var exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = Transform
        };

        JsonNode node = McpJson.Options.GetJsonSchemaAsNode(type, exporter);
        if (node is not JsonObject schema)
        {
            return new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        }

        schema.Remove("$schema");
        schema["properties"] ??= new JsonObject();
        return schema;
    }

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode node)
    {
        if (node is not JsonObject schema)
        {
            return node;
        }

        // Optional values are simply omitted: report the value's own type, not ["string", "null"].
        if (schema["type"] is JsonArray types && types.Count == 2 && types.Any(t => t?.GetValue<string>() == "null"))
        {
            string single = types.Select(t => t!.GetValue<string>()).First(t => t != "null");
            schema["type"] = single;
        }

        // Numbers are also read from strings (lenient clients), but the schema advertises the number type only.
        if (schema["type"] is JsonArray numberTypes && numberTypes.Select(t => t?.GetValue<string>()).FirstOrDefault(t => t is "integer" or "number") is { } numeric)
        {
            schema["type"] = numeric;
            schema.Remove("pattern");
        }

        if (schema["enum"] is JsonArray values && values.Any(v => v is null))
        {
            schema["enum"] = new JsonArray([.. values.Where(v => v is not null).Select(v => v!.DeepClone())]);
        }

        ICustomAttributeProvider? provider = context.PropertyInfo?.AttributeProvider
            ?? (context.Path.IsEmpty ? context.TypeInfo.Type : null);
        if (provider is null)
        {
            return schema;
        }

        foreach (object attribute in provider.GetCustomAttributes(inherit: true))
        {
            switch (attribute)
            {
                case DescriptionAttribute d when !string.IsNullOrWhiteSpace(d.Description):
                    schema["description"] = d.Description;
                    break;
                case RangeAttribute r:
                    schema["minimum"] = JsonValue.Create(Convert.ToDouble(r.Minimum, System.Globalization.CultureInfo.InvariantCulture));
                    schema["maximum"] = JsonValue.Create(Convert.ToDouble(r.Maximum, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case StringLengthAttribute s:
                    schema["maxLength"] = s.MaximumLength;
                    if (s.MinimumLength > 0)
                    {
                        schema["minLength"] = s.MinimumLength;
                    }

                    break;
                case MaxLengthAttribute m when (string?)schema["type"] == "array":
                    schema["maxItems"] = m.Length;
                    break;
                case MaxLengthAttribute m:
                    schema["maxLength"] = m.Length;
                    break;
                case MinLengthAttribute m when (string?)schema["type"] == "array":
                    schema["minItems"] = m.Length;
                    break;
                case MinLengthAttribute m:
                    schema["minLength"] = m.Length;
                    break;
            }
        }

        return schema;
    }
}
