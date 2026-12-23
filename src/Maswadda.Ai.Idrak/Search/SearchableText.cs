using System.Text;
using System.Text.Json;
using Maswadda.Domain.Entities;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>
/// The text a card contributes to search and AI context: its title, its plain text (structured JSON content reduced to its
/// readable strings) and its file name. Secret cards contribute nothing, ink contributes only its title.
/// </summary>
public static class SearchableText
{
    // CanvasItemType values added by wave 2 (D1); compared as integers until that enum lands on this branch.
    private const int SecretType = 30;
    private const int InkType = 33;

    /// <summary>The card's searchable text, or an empty string when it has none or must not be indexed.</summary>
    // WAVE2-MERGE: replace the body with the element core's ToPlainText() (IElementCore, or the base element view model's
    // searchable-text member once agent F lands) and use CanvasItemType.Secret / CanvasItemType.Ink instead of the integers.
    public static string For(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        int type = (int)item.ItemType;
        if (type == SecretType)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        Append(sb, item.Title);
        if (type != InkType)
        {
            Append(sb, PlainText(item.TextContent));
        }

        if (!string.IsNullOrWhiteSpace(item.OriginalFileName) && !string.Equals(item.OriginalFileName, item.Title, StringComparison.OrdinalIgnoreCase))
        {
            Append(sb, item.OriginalFileName);
        }

        return sb.ToString().Trim();
    }

    /// <summary>Plain text of a card's content: JSON reduced to its human-readable string values, other text as is.</summary>
    public static string PlainText(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        string trimmed = content.TrimStart();
        if (trimmed.Length > 0 && trimmed[0] is '{' or '[')
        {
            try
            {
                using JsonDocument json = JsonDocument.Parse(content);
                var sb = new StringBuilder();
                CollectStrings(json.RootElement, sb);
                return sb.ToString().Trim();
            }
            catch (JsonException)
            {
                // Not JSON after all: index it as text.
            }
        }

        return content.Trim();
    }

    private static void CollectStrings(JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    CollectStrings(property.Value, sb);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement child in element.EnumerateArray())
                {
                    CollectStrings(child, sb);
                }

                break;
            case JsonValueKind.String:
                string? value = element.GetString();
                if (IsReadable(value))
                {
                    Append(sb, value);
                }

                break;
        }
    }

    // Skips ids, colours, numbers stored as text and long base64-like runs.
    private static bool IsReadable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 20_000)
        {
            return false;
        }

        string v = value.Trim();
        if (Guid.TryParse(v, out _) || (v.StartsWith('#') && v.Length is 4 or 7 or 9 && v[1..].All(Uri.IsHexDigit)))
        {
            return false;
        }

        if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        return !(v.Length > 80 && !v.Contains(' ', StringComparison.Ordinal));
    }

    private static void Append(StringBuilder sb, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (sb.Length > 0)
        {
            sb.Append('\n');
        }

        sb.Append(text.Trim());
    }
}
