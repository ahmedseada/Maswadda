using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.DataViewer;

/// <summary>
/// YAML 1.2 core-schema resolution of plain (unquoted) scalars, plus the quoting rule the YAML writer uses so that
/// strings survive a round trip through YAML 1.1 and 1.2 parsers.
/// </summary>
internal static partial class YamlScalarResolver
{
    private static readonly HashSet<string> Yaml11BooleanWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "y", "n", "yes", "no", "on", "off"
    };

    /// <summary>Resolves a plain scalar to its kind and canonical text (numbers become valid JSON where possible).</summary>
    public static (DataNodeKind Kind, string Canonical) Resolve(string plain)
    {
        switch (plain)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return (DataNodeKind.Null, "null");
            case "true" or "True" or "TRUE":
                return (DataNodeKind.Boolean, "true");
            case "false" or "False" or "FALSE":
                return (DataNodeKind.Boolean, "false");
        }

        if (DecimalIntPattern().IsMatch(plain))
        {
            return (DataNodeKind.Number, BigInteger.Parse(plain, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        }

        if (OctalIntPattern().IsMatch(plain))
        {
            BigInteger value = BigInteger.Zero;
            foreach (char digit in plain.AsSpan(2))
            {
                value = (value * 8) + (digit - '0');
            }

            return (DataNodeKind.Number, value.ToString(CultureInfo.InvariantCulture));
        }

        if (HexIntPattern().IsMatch(plain))
        {
            BigInteger value = BigInteger.Parse("0" + plain[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return (DataNodeKind.Number, value.ToString(CultureInfo.InvariantCulture));
        }

        if (FloatPattern().IsMatch(plain))
        {
            if (JsonNumberPattern().IsMatch(plain))
            {
                return (DataNodeKind.Number, plain);
            }

            string unsigned = plain.StartsWith('+') ? plain[1..] : plain;
            if (JsonNumberPattern().IsMatch(unsigned))
            {
                return (DataNodeKind.Number, unsigned);
            }

            double parsed = double.Parse(plain, NumberStyles.Float, CultureInfo.InvariantCulture);
            return (DataNodeKind.Number, double.IsInfinity(parsed)
                ? (parsed > 0 ? ".inf" : "-.inf")
                : parsed.ToString("R", CultureInfo.InvariantCulture));
        }

        if (InfinityPattern().IsMatch(plain))
        {
            return (DataNodeKind.Number, plain.StartsWith('-') ? "-.inf" : ".inf");
        }

        if (NanPattern().IsMatch(plain))
        {
            return (DataNodeKind.Number, ".nan");
        }

        return (DataNodeKind.String, plain);
    }

    /// <summary>True when the number text can be written into JSON as a number.</summary>
    public static bool IsJsonNumber(string text) => JsonNumberPattern().IsMatch(text);

    /// <summary>
    /// True when a string must be quoted in YAML: empty, padded, resolving to a non-string, a YAML 1.1 boolean word
    /// (yes/no/on/off), or starting like a number or date (YAML 1.1 sexagesimal and timestamp forms).
    /// </summary>
    public static bool StringNeedsQuotes(string value) =>
        value.Length == 0 ||
        char.IsWhiteSpace(value[0]) ||
        char.IsWhiteSpace(value[^1]) ||
        Resolve(value).Kind != DataNodeKind.String ||
        Yaml11BooleanWords.Contains(value) ||
        NumberLikePattern().IsMatch(value);

    [GeneratedRegex("^[-+]?[0-9]+$")]
    private static partial Regex DecimalIntPattern();

    [GeneratedRegex("^0o[0-7]+$")]
    private static partial Regex OctalIntPattern();

    [GeneratedRegex("^0x[0-9a-fA-F]+$")]
    private static partial Regex HexIntPattern();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$")]
    private static partial Regex FloatPattern();

    [GeneratedRegex(@"^[-+]?\.(inf|Inf|INF)$")]
    private static partial Regex InfinityPattern();

    [GeneratedRegex(@"^\.(nan|NaN|NAN)$")]
    private static partial Regex NanPattern();

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?$")]
    private static partial Regex JsonNumberPattern();

    [GeneratedRegex(@"^[-+.]?[0-9]")]
    private static partial Regex NumberLikePattern();
}
