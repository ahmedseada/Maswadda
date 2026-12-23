namespace Maswadda.App.Terminal;

/// <summary>Text attributes of a terminal cell (SGR).</summary>
[Flags]
public enum CellAttributes : byte
{
    None = 0,
    Bold = 1,
    Dim = 2,
    Italic = 4,
    Underline = 8,
    Inverse = 16,
    Hidden = 32,
    Strikethrough = 64
}

/// <summary>
/// Theme-independent colour reference stored in cells: the theme default, one of the 256 indexed colours,
/// or a 24-bit RGB value. It is resolved against the active <see cref="TerminalPalette"/> only when drawing,
/// so switching between light and dark themes recolours existing output.
/// </summary>
public static class TerminalColor
{
    public const uint Default = 0;
    private const uint KindMask = 0xFF00_0000;
    private const uint IndexedKind = 0x0100_0000;
    private const uint RgbKind = 0x0200_0000;

    public static uint Indexed(int index) => IndexedKind | (uint)Math.Clamp(index, 0, 255);

    public static uint Rgb(int r, int g, int b) =>
        RgbKind | ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255);

    public static bool IsIndexed(uint color, out int index)
    {
        index = (int)(color & 0xFF);
        return (color & KindMask) == IndexedKind;
    }

    public static bool IsRgb(uint color, out uint rgb)
    {
        rgb = color & 0x00FF_FFFF;
        return (color & KindMask) == RgbKind;
    }
}

/// <summary>One character cell of the terminal grid.</summary>
public struct TerminalCell : IEquatable<TerminalCell>
{
    /// <summary>Unicode scalar value; 0 marks the right half of a double-width character.</summary>
    public int Rune;

    public uint Foreground;

    public uint Background;

    public CellAttributes Attributes;

    public static TerminalCell Blank => new() { Rune = ' ' };

    public readonly bool IsContinuation => Rune == 0;

    /// <summary>A space with default colours and no visible attributes.</summary>
    public readonly bool IsBlank =>
        Rune == ' ' && Background == TerminalColor.Default &&
        (Attributes & (CellAttributes.Inverse | CellAttributes.Underline | CellAttributes.Strikethrough)) == 0;

    public readonly string Text => Rune switch
    {
        0 => string.Empty,
        < 0x10000 => ((char)Rune).ToString(),
        _ => char.ConvertFromUtf32(Rune)
    };

    public readonly bool Equals(TerminalCell other) =>
        Rune == other.Rune && Foreground == other.Foreground && Background == other.Background && Attributes == other.Attributes;

    public override readonly bool Equals(object? obj) => obj is TerminalCell other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(Rune, Foreground, Background, Attributes);

    public static bool operator ==(TerminalCell left, TerminalCell right) => left.Equals(right);

    public static bool operator !=(TerminalCell left, TerminalCell right) => !left.Equals(right);
}
