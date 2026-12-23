namespace Maswadda.Application.Elements;

/// <summary>Small text normalizations shared by element cores (names, labels, single-line fields).</summary>
public static class ElementText
{
    /// <summary>Collapses line breaks and surrounding whitespace into a single line ("" for null or blank).</summary>
    public static string OneLine(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? string.Empty
            : string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The one-line form of <paramref name="text"/>, or <paramref name="fallback"/> when it is blank.</summary>
    public static string OneLineOr(string? text, string fallback)
    {
        string clean = OneLine(text);
        return clean.Length == 0 ? fallback : clean;
    }
}
