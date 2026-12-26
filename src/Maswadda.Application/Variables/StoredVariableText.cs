using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Variables;

/// <summary>
/// The {{names}} in a card's stored text. Many cards store JSON, which writes Arabic letters as \u0627, so a name is
/// compared after reading these. Only the name is changed: the rest of the card's data stays as it is, character by character.
/// </summary>
public static partial class StoredVariableText
{
    /// <summary>How often each name is used.</summary>
    public static int Count(string? stored, string name) =>
        PadVariables.MayUse(stored) ? Use().Matches(stored!).Count(m => IsSame(m, name)) : 0;

    /// <summary>The names used in the text, each once.</summary>
    public static IEnumerable<string> Names(string? stored) =>
        PadVariables.MayUse(stored) ? Use().Matches(stored!).Select(NameOf).Distinct(StringComparer.OrdinalIgnoreCase) : [];

    public static string? Rename(string? stored, string oldName, string newName, bool isJson)
    {
        if (!PadVariables.MayUse(stored))
        {
            return stored;
        }

        string written = "{{" + (isJson ? JsonEncodedText.Encode(newName).Value : newName) + "}}";
        return Use().Replace(stored!, m => IsSame(m, oldName) ? written : m.Value);
    }

    private static bool IsSame(Match use, string name) => string.Equals(NameOf(use), name, StringComparison.OrdinalIgnoreCase);

    private static string NameOf(Match use) =>
        Escape().Replace(use.Groups["name"].Value, e => ((char)int.Parse(e.ValueSpan[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    [GeneratedRegex(@"\{\{[ \t]*(?<name>(?:[^{}\s""\\]|\\u[0-9a-fA-F]{4})+)[ \t]*\}\}")]
    private static partial Regex Use();

    [GeneratedRegex(@"\\u[0-9a-fA-F]{4}")]
    private static partial Regex Escape();
}
