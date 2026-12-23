using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>Drawing tools of the Ink element.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InkTool>))]
public enum InkTool
{
    Pen = 0,
    Highlighter = 1,
    Eraser = 2
}

/// <summary>A point of a stroke in card-local coordinates.</summary>
public readonly record struct InkPoint(double X, double Y);

/// <summary>One freehand stroke. Points are stored flattened as x0, y0, x1, y1, ... to keep the JSON compact.</summary>
public sealed record InkStrokeData
{
    public string Color { get; init; } = InkElementCore.DefaultPenColor;

    public double Thickness { get; init; } = InkElementCore.DefaultPenThickness;

    public bool IsHighlighter { get; init; }

    public IReadOnlyList<double> Points { get; init; } = [];

    [JsonIgnore]
    public int PointCount => Points.Count / 2;

    public InkPoint GetPoint(int index) => new(Points[index * 2], Points[(index * 2) + 1]);

    public IEnumerable<InkPoint> EnumeratePoints()
    {
        for (int i = 0; i + 1 < Points.Count; i += 2)
        {
            yield return new InkPoint(Points[i], Points[i + 1]);
        }
    }
}

/// <summary>Persisted data of an Ink element: the strokes plus the last-used tool settings.</summary>
public sealed record InkElementData
{
    public IReadOnlyList<InkStrokeData> Strokes { get; init; } = [];

    public InkTool Tool { get; init; } = InkTool.Pen;

    public string PenColor { get; init; } = InkElementCore.DefaultPenColor;

    public double PenThickness { get; init; } = InkElementCore.DefaultPenThickness;

    public string HighlighterColor { get; init; } = InkElementCore.DefaultHighlighterColor;

    public double HighlighterThickness { get; init; } = InkElementCore.DefaultHighlighterThickness;
}

/// <summary>
/// Ink element core: freehand strokes with pen colours and thickness, a highlighter, a stroke eraser and Clear.
/// Toolkit-neutral (phase 2 maps strokes to and from a WPF InkCanvas <c>StrokeCollection</c>); exports SVG.
/// </summary>
public sealed partial class InkElementCore : ElementCoreBase<InkElementData>
{
    public const string DefaultPenColor = "#1F2937";
    public const double DefaultPenThickness = 2.5;
    public const string DefaultHighlighterColor = "#FACC15";
    public const double DefaultHighlighterThickness = 14;
    public const double HighlighterOpacity = 0.4;
    public const double MinThickness = 0.5;
    public const double MaxThickness = 48;

    /// <summary>Points closer than this to the previous kept point are dropped when a stroke is added.</summary>
    public const double MinPointSpacing = 0.75;

    /// <summary>Pen colours offered by the toolbar (dark ink first so it reads on light and dark cards).</summary>
    public static IReadOnlyList<string> PenColors { get; } = ["#1F2937", "#F8FAFC", "#2563EB", "#DC2626", "#16A34A", "#F59E0B", "#9333EA"];

    /// <summary>Highlighter colours offered by the toolbar.</summary>
    public static IReadOnlyList<string> HighlighterColors { get; } = ["#FACC15", "#4ADE80", "#60A5FA", "#F472B6"];

    /// <summary>Pen thickness presets (device-independent pixels).</summary>
    public static IReadOnlyList<double> PenThicknesses { get; } = [1.5, 2.5, 4, 7];

    public InkElementCore(InkElementData? data = null)
        : base(data ?? new InkElementData())
    {
    }

    public static InkElementCore Load(string? stored) => new(LoadData(stored, () => new InkElementData()));

    public IReadOnlyList<InkStrokeData> Strokes => Data.Strokes;

    public bool IsEmpty => Data.Strokes.Count == 0;

    public InkTool Tool => Data.Tool;

    public void SelectTool(InkTool tool) => Data = Data with { Tool = tool };

    public void SetPen(string color, double thickness) =>
        Data = Data with
        {
            Tool = InkTool.Pen,
            PenColor = string.IsNullOrWhiteSpace(color) ? DefaultPenColor : color.Trim(),
            PenThickness = ClampThickness(thickness)
        };

    public void SetHighlighter(string color, double thickness) =>
        Data = Data with
        {
            Tool = InkTool.Highlighter,
            HighlighterColor = string.IsNullOrWhiteSpace(color) ? DefaultHighlighterColor : color.Trim(),
            HighlighterThickness = ClampThickness(thickness)
        };

    /// <summary>Adds a stroke drawn with the current pen or highlighter. Returns null when there are no points.</summary>
    public InkStrokeData? AddStroke(IEnumerable<InkPoint> points)
    {
        bool highlighter = Data.Tool == InkTool.Highlighter;
        return AddStroke(
            points,
            highlighter ? Data.HighlighterColor : Data.PenColor,
            highlighter ? Data.HighlighterThickness : Data.PenThickness,
            highlighter);
    }

    /// <summary>Adds a stroke with explicit attributes (used when importing strokes from the ink surface).</summary>
    public InkStrokeData? AddStroke(IEnumerable<InkPoint> points, string color, double thickness, bool isHighlighter)
    {
        ArgumentNullException.ThrowIfNull(points);
        List<double> flat = [];
        InkPoint? last = null;
        InkPoint? pending = null;
        foreach (InkPoint p in points)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
            {
                continue;
            }

            if (last is { } prev && Distance(prev, p) < MinPointSpacing)
            {
                pending = p;
                continue;
            }

            flat.Add(Round(p.X));
            flat.Add(Round(p.Y));
            last = p;
            pending = null;
        }

        if (pending is { } tail)
        {
            flat.Add(Round(tail.X));
            flat.Add(Round(tail.Y));
        }

        if (flat.Count == 0)
        {
            return null;
        }

        InkStrokeData stroke = new()
        {
            Color = string.IsNullOrWhiteSpace(color) ? DefaultPenColor : color.Trim(),
            Thickness = ClampThickness(thickness),
            IsHighlighter = isHighlighter,
            Points = flat
        };
        Data = Data with { Strokes = [.. Data.Strokes, stroke] };
        return stroke;
    }

    /// <summary>Replaces every stroke (used when the ink surface reports its full stroke collection).</summary>
    public void ReplaceStrokes(IEnumerable<InkStrokeData> strokes)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        Data = Data with { Strokes = strokes.Where(s => s.Points.Count >= 2).ToList() };
    }

    /// <summary>Removes every stroke that passes within <paramref name="radius"/> of the point. Returns how many were removed.</summary>
    public int EraseAt(InkPoint point, double radius)
    {
        double reach = Math.Max(0, radius);
        List<InkStrokeData> kept = Data.Strokes.Where(s => !Touches(s, point, reach)).ToList();
        int removed = Data.Strokes.Count - kept.Count;
        if (removed > 0)
        {
            Data = Data with { Strokes = kept };
        }

        return removed;
    }

    public void Clear() => Data = Data with { Strokes = [] };

    /// <summary>Bounds of all strokes including their thickness, or null when there is nothing drawn.</summary>
    public (double X, double Y, double Width, double Height)? GetBounds()
    {
        if (IsEmpty)
        {
            return null;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (InkStrokeData stroke in Data.Strokes)
        {
            double half = stroke.Thickness / 2;
            foreach (InkPoint p in stroke.EnumeratePoints())
            {
                minX = Math.Min(minX, p.X - half);
                minY = Math.Min(minY, p.Y - half);
                maxX = Math.Max(maxX, p.X + half);
                maxY = Math.Max(maxY, p.Y + half);
            }
        }

        return (minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>An SVG document of the drawing (used for export; highlighter strokes are translucent).</summary>
    public string ToSvg(double width, double height, string? background = null)
    {
        CultureInfo ci = CultureInfo.InvariantCulture;
        StringBuilder sb = new();
        sb.Append(ci, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Round(width)}\" height=\"{Round(height)}\" viewBox=\"0 0 {Round(width)} {Round(height)}\">");
        if (!string.IsNullOrWhiteSpace(background))
        {
            sb.Append(ci, $"<rect width=\"100%\" height=\"100%\" fill=\"{EscapeAttribute(background)}\"/>");
        }

        foreach (InkStrokeData stroke in Data.Strokes)
        {
            sb.Append("<path d=\"");
            int i = 0;
            foreach (InkPoint p in stroke.EnumeratePoints())
            {
                sb.Append(ci, $"{(i == 0 ? "M" : " L")}{p.X} {p.Y}");
                i++;
            }

            if (i == 1)
            {
                InkPoint only = stroke.GetPoint(0);
                sb.Append(ci, $" L{only.X} {only.Y}");
            }

            sb.Append(ci, $"\" fill=\"none\" stroke=\"{EscapeAttribute(stroke.Color)}\" stroke-width=\"{stroke.Thickness}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"");
            if (stroke.IsHighlighter)
            {
                sb.Append(ci, $" stroke-opacity=\"{HighlighterOpacity}\"");
            }

            sb.Append("/>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    public override string ToPlainText() =>
        IsEmpty ? "Empty drawing" : $"Drawing ({Data.Strokes.Count} stroke{(Data.Strokes.Count == 1 ? string.Empty : "s")})";

    public override string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + $"_{ToPlainText()}_";

    private static bool Touches(InkStrokeData stroke, InkPoint point, double radius)
    {
        double reach = radius + (stroke.Thickness / 2);
        if (stroke.PointCount == 1)
        {
            return Distance(stroke.GetPoint(0), point) <= reach;
        }

        for (int i = 0; i + 1 < stroke.PointCount; i++)
        {
            if (DistanceToSegment(point, stroke.GetPoint(i), stroke.GetPoint(i + 1)) <= reach)
            {
                return true;
            }
        }

        return false;
    }

    private static double DistanceToSegment(InkPoint p, InkPoint a, InkPoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSquared = (dx * dx) + (dy * dy);
        if (lengthSquared == 0)
        {
            return Distance(p, a);
        }

        double t = Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared, 0, 1);
        return Distance(p, new InkPoint(a.X + (t * dx), a.Y + (t * dy)));
    }

    private static double Distance(InkPoint a, InkPoint b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    private static double ClampThickness(double thickness) =>
        double.IsFinite(thickness) ? Math.Clamp(thickness, MinThickness, MaxThickness) : DefaultPenThickness;

    private static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    private static string EscapeAttribute(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);
}
