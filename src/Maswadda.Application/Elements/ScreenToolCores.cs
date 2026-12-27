using System.Globalization;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Ruler card.</summary>
public sealed class RulerElementData
{
    /// <summary>Pixels of the screen, both ends counted; 0 when nothing was measured.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>True: Maswadda's window stays where it is while the user measures.</summary>
    public bool KeepsWindow { get; set; }
}

/// <summary>The last measurement of a Ruler card.</summary>
public sealed class RulerElementCore : ElementCoreBase<RulerElementData>
{
    /// <summary>More than all screens of a computer together.</summary>
    private const int Most = 100_000;

    public RulerElementCore(RulerElementData? data = null)
        : base(data ?? new RulerElementData())
    {
        if (Data.Width is < 1 or > Most || Data.Height is < 1 or > Most)
        {
            (Data.Width, Data.Height) = (0, 0);
        }
    }

    public static RulerElementCore Load(string? stored) => new(LoadData(stored, () => new RulerElementData()));

    public bool IsEmpty => Data.Width == 0;

    public string Size => IsEmpty ? string.Empty : SizeOf(Data.Width, Data.Height);

    public string Distance => IsEmpty ? string.Empty : DistanceOf(Data.Width, Data.Height);

    /// <summary>
    /// From the first pixel to the last. A straight line is as long as its side; else it is the diagonal, so 300 × 400 is 500.
    /// </summary>
    public static double DistanceBetween(int width, int height) =>
        height == 1 ? width : width == 1 ? height : Math.Sqrt(((double)width * width) + ((double)height * height));

    public static string SizeOf(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width} × {height} px");

    public static string DistanceOf(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"Distance {DistanceBetween(width, height):0.#} px");

    public override string ToPlainText() => IsEmpty ? string.Empty : $"{Size}, {Distance.ToLowerInvariant()}";
}

/// <summary>Stored data of a Screen to GIF card. What was recorded is never here: it is a temporary file until it is put on the pad.</summary>
public sealed class ScreenGifElementData
{
    /// <summary>True: Maswadda's window stays where it is while the user records.</summary>
    public bool KeepsWindow { get; set; }
}

public sealed class ScreenGifElementCore : ElementCoreBase<ScreenGifElementData>
{
    public ScreenGifElementCore(ScreenGifElementData? data = null)
        : base(data ?? new ScreenGifElementData())
    {
    }

    public static ScreenGifElementCore Load(string? stored) => new(LoadData(stored, () => new ScreenGifElementData()));

    public override string ToPlainText() => string.Empty;
}
