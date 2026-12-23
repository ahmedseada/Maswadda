using System.Globalization;

namespace Maswadda.Application.Elements.Shared;

/// <summary>Culture-independent number text for element displays, exports and path data.</summary>
public static class InvariantNumber
{
    /// <summary>Formats with at most <paramref name="maxDecimals"/> decimals and no trailing zeros ("12", "1.5").</summary>
    public static string Format(decimal value, int maxDecimals = 2)
    {
        decimal rounded = Math.Round(value, Math.Clamp(maxDecimals, 0, 10), MidpointRounding.AwayFromZero);
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    /// <summary>Formats with at most <paramref name="maxDecimals"/> decimals and no trailing zeros ("12", "1.5").</summary>
    public static string Format(double value, int maxDecimals = 2)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "0";
        }

        double rounded = Math.Round(value, Math.Clamp(maxDecimals, 0, 10), MidpointRounding.AwayFromZero);
        string text = rounded.ToString("0.##########", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    /// <summary>Parses a number written with either '.' or ',' as the decimal separator.</summary>
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = text.Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}
