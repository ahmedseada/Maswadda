using System.Globalization;

namespace Maswadda.Application.Ai.Commands;

/// <summary>
/// Colour words (English and Arabic) for Ask Maswadda. Backgrounds use a soft tint so card text stays readable;
/// borders, accents and text use the strong shade. An explicit #RRGGBB is used as given.
/// </summary>
public static class BoardCommandColors
{
    public const string None = "none";

    private static readonly IReadOnlyDictionary<string, (string Strong, string Soft)> Palette =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = ("#EF4444", "#FEE2E2"),
            ["orange"] = ("#F97316", "#FFEDD5"),
            ["yellow"] = ("#EAB308", "#FEF9C3"),
            ["green"] = ("#22C55E", "#DCFCE7"),
            ["teal"] = ("#14B8A6", "#CCFBF1"),
            ["blue"] = ("#3B82F6", "#DBEAFE"),
            ["indigo"] = ("#6366F1", "#E0E7FF"),
            ["purple"] = ("#A855F7", "#F3E8FF"),
            ["pink"] = ("#EC4899", "#FCE7F3"),
            ["brown"] = ("#92400E", "#FDE68A"),
            ["gray"] = ("#6B7280", "#F3F4F6"),
            ["black"] = ("#111827", "#374151"),
            ["white"] = ("#FFFFFF", "#FFFFFF")
        };

    private static readonly IReadOnlyDictionary<string, string> Aliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["grey"] = "gray",
            ["violet"] = "purple",
            ["amber"] = "yellow",
            ["gold"] = "yellow",
            ["cyan"] = "teal",
            ["navy"] = "indigo",
            ["أحمر"] = "red",
            ["احمر"] = "red",
            ["حمراء"] = "red",
            ["برتقالي"] = "orange",
            ["أصفر"] = "yellow",
            ["اصفر"] = "yellow",
            ["صفراء"] = "yellow",
            ["أخضر"] = "green",
            ["اخضر"] = "green",
            ["خضراء"] = "green",
            ["أزرق"] = "blue",
            ["ازرق"] = "blue",
            ["زرقاء"] = "blue",
            ["بنفسجي"] = "purple",
            ["وردي"] = "pink",
            ["بني"] = "brown",
            ["رمادي"] = "gray",
            ["أسود"] = "black",
            ["اسود"] = "black",
            ["أبيض"] = "white",
            ["ابيض"] = "white",
            ["default"] = None,
            ["no color"] = None,
            ["no colour"] = None,
            ["nothing"] = None,
            ["reset"] = None
        };

    /// <summary>English colour names the grammar recognises.</summary>
    public static IEnumerable<string> KnownWords => Palette.Keys.Concat(Aliases.Keys);

    /// <summary>Normalizes a colour word or hex to a palette name, "#RRGGBB", or "none"; null when unrecognised.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string v = value.Trim();
        if (string.Equals(v, None, StringComparison.OrdinalIgnoreCase))
        {
            return None;
        }

        if (Palette.ContainsKey(v))
        {
            return v.ToLowerInvariant();
        }

        if (Aliases.TryGetValue(v, out string? alias))
        {
            return alias;
        }

        if (v.StartsWith('#'))
        {
            string hex = v[1..];
            if (hex.Length == 3 && hex.All(Uri.IsHexDigit))
            {
                hex = string.Concat(hex.Select(c => new string(c, 2)));
            }

            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            {
                return "#" + hex.ToUpperInvariant();
            }
        }

        return null;
    }

    /// <summary>The hex to store for a normalized colour on a card part (null clears the colour).</summary>
    public static string? ResolveHex(string normalized, string part)
    {
        if (normalized == None)
        {
            return null;
        }

        if (normalized.StartsWith('#'))
        {
            return normalized;
        }

        (string strong, string soft) = Palette[normalized];
        return part == "background" ? soft : strong;
    }

    /// <summary>"red (#FEE2E2)", "#112233" or "no colour" for previews.</summary>
    public static string Describe(string normalized, string? hex) =>
        normalized == None ? "no colour" : normalized.StartsWith('#') ? normalized : $"{normalized} ({hex})";
}
