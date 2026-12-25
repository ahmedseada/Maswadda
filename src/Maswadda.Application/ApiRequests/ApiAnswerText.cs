using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Maswadda.Application.ApiRequests;

/// <summary>Shows JSON with line breaks and indents.</summary>
public static class ApiAnswerText
{
    /// <summary>Indents add up in deep JSON, so a small answer could grow to hundreds of megabytes.</summary>
    private const int MaxGrowth = 8;

    /// <summary>The formatted JSON, or null when <paramref name="text"/> is not a JSON object or list.</summary>
    public static string? FormatJson(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..])
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            using var stream = new MemoryStream();
            // Arabic and other letters stay readable instead of \u06xx.
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" }))
            {
                document.WriteTo(writer);
            }

            return stream.Length > (text.Length + 1_000L) * MaxGrowth ? text : Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
