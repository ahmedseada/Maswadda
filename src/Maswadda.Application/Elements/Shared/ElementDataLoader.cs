using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Maswadda.Application.Elements.Shared;

/// <summary>
/// Tolerant loading of element data stored through <see cref="ElementJson"/>. A card whose stored text is empty,
/// not a JSON object, or corrupt never throws: the caller gets <c>false</c> (or its default) and can migrate the raw text.
/// </summary>
public static class ElementDataLoader
{
    /// <summary>Tries to read <paramref name="json"/> as a JSON object of type <typeparamref name="T"/>.</summary>
    public static bool TryLoad<T>(string? json, [NotNullWhen(true)] out T? data)
        where T : class
    {
        data = null;
        if (string.IsNullOrWhiteSpace(json) || json.TrimStart()[0] != '{')
        {
            return false;
        }

        try
        {
            data = ElementJson.Deserialize<T>(json);
            return data is not null;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Reads <paramref name="json"/>, or returns <paramref name="createDefault"/>() when it is missing or unreadable.</summary>
    public static T LoadOrDefault<T>(string? json, Func<T> createDefault)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(createDefault);
        return TryLoad(json, out T? data) ? data : createDefault();
    }
}
