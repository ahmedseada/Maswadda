using System.Globalization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Elements.Shared;

/// <summary>Hue (0–360), saturation and lightness (0–100) of a colour.</summary>
public readonly record struct HslColor(double H, double S, double L);

/// <summary>WCAG 2.x contrast verdict for a foreground/background pair.</summary>
public sealed record ContrastReport(double Ratio, bool PassesAA, bool PassesAAA, bool PassesAALarge, bool PassesAAALarge)
{
    /// <summary>"AAA", "AA", "AA Large" or "Fail" for normal-size text.</summary>
    public string Rating => PassesAAA ? "AAA" : PassesAA ? "AA" : PassesAALarge ? "AA Large" : "Fail";

    /// <summary>Ratio as "4.5:1".</summary>
    public string RatioText => $"{InvariantNumber.Format(Math.Floor(Ratio * 100) / 100, 2)}:1";
}

/// <summary>
/// An opaque sRGB colour with parsing (#RGB, #RRGGBB, #AARRGGBB, rgb(), hsl() and bare hex), hex/RGB/HSL text,
/// and WCAG 2.x relative luminance and contrast ratio. Shared by the colour palette, QR code and contact avatar cores.
/// </summary>
public readonly partial record struct ColorValue(byte R, byte G, byte B)
{
    public static ColorValue Black => new(0, 0, 0);
    public static ColorValue White => new(255, 255, 255);

    /// <summary>Uppercase "#RRGGBB".</summary>
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>"rgb(59, 130, 246)".</summary>
    public string ToRgbString() => $"rgb({R}, {G}, {B})";

    /// <summary>"hsl(217, 91%, 60%)" with whole numbers.</summary>
    public string ToHslString()
    {
        HslColor hsl = ToHsl();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"hsl({Math.Round(hsl.H) % 360:0}, {Math.Round(hsl.S):0}%, {Math.Round(hsl.L):0}%)");
    }

    public override string ToString() => ToHex();

    /// <summary>Converts to hue/saturation/lightness.</summary>
    public HslColor ToHsl()
    {
        double r = R / 255.0;
        double g = G / 255.0;
        double b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2;
        double delta = max - min;
        if (delta == 0)
        {
            return new HslColor(0, 0, l * 100);
        }

        double s = l > 0.5 ? delta / (2 - max - min) : delta / (max + min);
        double h;
        if (max == r)
        {
            h = ((g - b) / delta) + (g < b ? 6 : 0);
        }
        else if (max == g)
        {
            h = ((b - r) / delta) + 2;
        }
        else
        {
            h = ((r - g) / delta) + 4;
        }

        return new HslColor(h * 60, s * 100, l * 100);
    }

    /// <summary>Builds a colour from hue (any degrees), saturation and lightness (0–100, clamped).</summary>
    public static ColorValue FromHsl(double h, double s, double l)
    {
        double hue = ((h % 360) + 360) % 360 / 360.0;
        double sat = Math.Clamp(s, 0, 100) / 100.0;
        double light = Math.Clamp(l, 0, 100) / 100.0;
        if (sat == 0)
        {
            byte grey = ToByte(light);
            return new ColorValue(grey, grey, grey);
        }

        double q = light < 0.5 ? light * (1 + sat) : light + sat - (light * sat);
        double p = (2 * light) - q;
        return new ColorValue(
            ToByte(HueToChannel(p, q, hue + (1.0 / 3))),
            ToByte(HueToChannel(p, q, hue)),
            ToByte(HueToChannel(p, q, hue - (1.0 / 3))));
    }

    /// <summary>WCAG 2.x relative luminance (0 = black, 1 = white).</summary>
    public double RelativeLuminance() =>
        (0.2126 * Linearize(R)) + (0.7152 * Linearize(G)) + (0.0722 * Linearize(B));

    /// <summary>WCAG 2.x contrast ratio between two colours (1 to 21, order does not matter).</summary>
    public static double ContrastRatio(ColorValue a, ColorValue b)
    {
        double la = a.RelativeLuminance();
        double lb = b.RelativeLuminance();
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Full WCAG verdict: AA needs 4.5:1 (3:1 large text), AAA needs 7:1 (4.5:1 large text).</summary>
    public static ContrastReport Contrast(ColorValue foreground, ColorValue background)
    {
        double ratio = ContrastRatio(foreground, background);
        return new ContrastReport(ratio, ratio >= 4.5, ratio >= 7.0, ratio >= 3.0, ratio >= 4.5);
    }

    /// <summary>Black or white, whichever reads better on this colour as a background.</summary>
    public ColorValue ReadableForeground() =>
        ContrastRatio(this, Black) >= ContrastRatio(this, White) ? Black : White;

    /// <summary>Parses #RGB, #RRGGBB, #AARRGGBB (alpha ignored), bare hex, rgb(r,g,b) and hsl(h,s%,l%).</summary>
    public static bool TryParse(string? text, out ColorValue color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();
        Match rgb = RgbPattern().Match(value);
        if (rgb.Success)
        {
            if (!TryChannel(rgb.Groups[1].Value, out byte r) ||
                !TryChannel(rgb.Groups[2].Value, out byte g) ||
                !TryChannel(rgb.Groups[3].Value, out byte b))
            {
                return false;
            }

            color = new ColorValue(r, g, b);
            return true;
        }

        Match hsl = HslPattern().Match(value);
        if (hsl.Success)
        {
            double h = double.Parse(hsl.Groups[1].Value, CultureInfo.InvariantCulture);
            double s = double.Parse(hsl.Groups[2].Value, CultureInfo.InvariantCulture);
            double l = double.Parse(hsl.Groups[3].Value, CultureInfo.InvariantCulture);
            if (s > 100 || l > 100)
            {
                return false;
            }

            color = FromHsl(h, s, l);
            return true;
        }

        string hex = value.StartsWith('#') ? value[1..] : value;
        if (!HexPattern().IsMatch(hex))
        {
            return false;
        }

        switch (hex.Length)
        {
            case 3:
                color = new ColorValue(Nibble(hex[0]), Nibble(hex[1]), Nibble(hex[2]));
                return true;
            case 6:
                color = new ColorValue(HexByte(hex, 0), HexByte(hex, 2), HexByte(hex, 4));
                return true;
            case 8:
                color = new ColorValue(HexByte(hex, 2), HexByte(hex, 4), HexByte(hex, 6));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Parses like <see cref="TryParse"/> and throws <see cref="FormatException"/> on failure.</summary>
    public static ColorValue Parse(string text) =>
        TryParse(text, out ColorValue color) ? color : throw new FormatException($"'{text}' is not a colour.");

    /// <summary>Normalizes any accepted colour text to "#RRGGBB", or returns null when it is not a colour.</summary>
    public static string? NormalizeHex(string? text) => TryParse(text, out ColorValue color) ? color.ToHex() : null;

    private static double Linearize(byte channel)
    {
        double c = channel / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0)
        {
            t += 1;
        }

        if (t > 1)
        {
            t -= 1;
        }

        if (t < 1.0 / 6)
        {
            return p + ((q - p) * 6 * t);
        }

        if (t < 0.5)
        {
            return q;
        }

        if (t < 2.0 / 3)
        {
            return p + ((q - p) * ((2.0 / 3) - t) * 6);
        }

        return p;
    }

    private static byte ToByte(double unit) => (byte)Math.Clamp(Math.Round(unit * 255), 0, 255);

    private static bool TryChannel(string text, out byte value)
    {
        value = 0;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > 255)
        {
            return false;
        }

        value = (byte)n;
        return true;
    }

    private static byte Nibble(char c)
    {
        byte n = Convert.ToByte(c.ToString(), 16);
        return (byte)((n << 4) | n);
    }

    private static byte HexByte(string hex, int index) => Convert.ToByte(hex.Substring(index, 2), 16);

    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*(?:,\s*[\d.]+%?\s*)?\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbPattern();

    [GeneratedRegex(@"^hsla?\(\s*(\d{1,3}(?:\.\d+)?)(?:deg)?\s*,\s*(\d{1,3}(?:\.\d+)?)%\s*,\s*(\d{1,3}(?:\.\d+)?)%\s*(?:,\s*[\d.]+%?\s*)?\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HslPattern();

    [GeneratedRegex("^[0-9A-Fa-f]+$")]
    private static partial Regex HexPattern();
}
