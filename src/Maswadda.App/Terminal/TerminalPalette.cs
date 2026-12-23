namespace Maswadda.App.Terminal;

/// <summary>
/// Resolves cell colours to ARGB for the active theme. Default foreground/background come from the app theme;
/// the 16 ANSI colours switch between a dark-background and a light-background set so output stays readable in
/// Light, Dark and Dracula themes.
/// </summary>
public sealed class TerminalPalette
{
    private static readonly uint[] DarkAnsi =
    [
        0xFF000000, 0xFFCD3131, 0xFF0DBC79, 0xFFE5E510, 0xFF2472C8, 0xFFBC3FBC, 0xFF11A8CD, 0xFFE5E5E5,
        0xFF666666, 0xFFF14C4C, 0xFF23D18B, 0xFFF5F543, 0xFF3B8EEA, 0xFFD670D6, 0xFF29B8DB, 0xFFFFFFFF
    ];

    private static readonly uint[] LightAnsi =
    [
        0xFF000000, 0xFFCD3131, 0xFF107C10, 0xFF949800, 0xFF0451A5, 0xFFBC05BC, 0xFF0598BC, 0xFF555555,
        0xFF666666, 0xFFCD3131, 0xFF14A814, 0xFFA5A800, 0xFF0451A5, 0xFFBC05BC, 0xFF0598BC, 0xFFA5A5A5
    ];

    private readonly uint[] _ansi;

    public TerminalPalette(uint foreground, uint background, uint cursor, uint selection)
    {
        Foreground = foreground | 0xFF000000;
        Background = background | 0xFF000000;
        Cursor = cursor | 0xFF000000;
        Selection = selection;
        IsLight = IsLightColor(Background);
        _ansi = IsLight ? LightAnsi : DarkAnsi;
    }

    public static TerminalPalette DefaultDark { get; } = new(0xFFCCCCCC, 0xFF1E1E1E, 0xFF3794FF, 0xFF264F78);

    public uint Foreground { get; }

    public uint Background { get; }

    public uint Cursor { get; }

    public uint Selection { get; }

    public bool IsLight { get; }

    public IReadOnlyList<uint> Ansi => _ansi;

    /// <summary>Foreground ARGB of a cell, honouring bold-as-bright, dim and inverse.</summary>
    public uint ResolveForeground(in TerminalCell cell)
    {
        bool inverse = (cell.Attributes & CellAttributes.Inverse) != 0;
        uint color = inverse
            ? ResolveRaw(cell.Background, Background)
            : ResolveRaw(cell.Foreground, Foreground, (cell.Attributes & CellAttributes.Bold) != 0);
        if ((cell.Attributes & CellAttributes.Dim) != 0)
        {
            color = Blend(color, inverse ? Foreground : Background, 0.5);
        }

        return color;
    }

    /// <summary>Background ARGB of a cell, honouring inverse.</summary>
    public uint ResolveBackground(in TerminalCell cell) =>
        (cell.Attributes & CellAttributes.Inverse) != 0
            ? ResolveRaw(cell.Foreground, Foreground, (cell.Attributes & CellAttributes.Bold) != 0)
            : ResolveRaw(cell.Background, Background);

    private uint ResolveRaw(uint color, uint defaultColor, bool brighten = false)
    {
        if (TerminalColor.IsIndexed(color, out int index))
        {
            if (brighten && index < 8)
            {
                index += 8;
            }

            return Xterm256(index, _ansi);
        }

        if (TerminalColor.IsRgb(color, out uint rgb))
        {
            return 0xFF000000 | rgb;
        }

        return defaultColor;
    }

    /// <summary>The xterm 256-colour table: 16 theme colours, a 6x6x6 cube, then 24 greys.</summary>
    public static uint Xterm256(int index, IReadOnlyList<uint> ansi16)
    {
        index = Math.Clamp(index, 0, 255);
        if (index < 16)
        {
            return ansi16[index];
        }

        if (index < 232)
        {
            int n = index - 16;
            int r = CubeLevel(n / 36);
            int g = CubeLevel(n / 6 % 6);
            int b = CubeLevel(n % 6);
            return 0xFF000000 | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }

        int gray = 8 + (index - 232) * 10;
        return 0xFF000000 | ((uint)gray << 16) | ((uint)gray << 8) | (uint)gray;
    }

    private static int CubeLevel(int step) => step == 0 ? 0 : 55 + step * 40;

    /// <summary>Relative luminance above the midpoint means a light background.</summary>
    public static bool IsLightColor(uint argb)
    {
        double r = ((argb >> 16) & 0xFF) / 255.0;
        double g = ((argb >> 8) & 0xFF) / 255.0;
        double b = (argb & 0xFF) / 255.0;
        return 0.2126 * r + 0.7152 * g + 0.0722 * b > 0.5;
    }

    private static uint Blend(uint a, uint b, double t)
    {
        static uint Channel(uint x, uint y, int shift, double t) =>
            (uint)Math.Round(((x >> shift) & 0xFF) * (1 - t) + ((y >> shift) & 0xFF) * t) << shift;

        return 0xFF000000 | Channel(a, b, 16, t) | Channel(a, b, 8, t) | Channel(a, b, 0, t);
    }
}
