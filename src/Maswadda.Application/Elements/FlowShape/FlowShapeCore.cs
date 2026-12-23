using System.Text.Json.Serialization;
using Maswadda.Application.Elements.Shared;

namespace Maswadda.Application.Elements.FlowShape;

/// <summary>Standard flowchart symbols.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlowShapeKind>))]
public enum FlowShapeKind
{
    /// <summary>Rectangle: an action or step.</summary>
    Process,

    /// <summary>Diamond: a yes/no question or branch.</summary>
    Decision,

    /// <summary>Stadium (pill): start or end.</summary>
    Terminator,

    /// <summary>Parallelogram: data in or out.</summary>
    InputOutput,

    /// <summary>Rectangle with a wavy bottom: a document or report.</summary>
    Document,

    /// <summary>Cylinder: stored data.</summary>
    Database
}

/// <summary>Side of a shape where a connection line attaches.</summary>
public enum ShapeAnchorSide
{
    Top,
    Right,
    Bottom,
    Left
}

/// <summary>A point relative to the shape's top-left corner.</summary>
public readonly record struct ShapePoint(double X, double Y);

/// <summary>A rectangle relative to the shape's top-left corner.</summary>
public readonly record struct ShapeRect(double X, double Y, double Width, double Height);

/// <summary>Stored data of a FlowShape card.</summary>
public sealed class FlowShapeData
{
    public FlowShapeKind Shape { get; set; } = FlowShapeKind.Process;

    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// Outline geometry of the flowchart shapes as path-markup strings (the SVG/WPF mini-language, invariant culture),
/// the inner area that holds the centred text, and the points where connection lines attach.
/// </summary>
public static class FlowShapeGeometry
{
    /// <summary>Outline for a shape filling <paramref name="width"/> × <paramref name="height"/>, inset by <paramref name="inset"/> for the stroke.</summary>
    public static string PathData(FlowShapeKind kind, double width, double height, double inset = 1)
    {
        double x0 = inset;
        double y0 = inset;
        double w = Math.Max(1, width - (2 * inset));
        double h = Math.Max(1, height - (2 * inset));
        double x1 = x0 + w;
        double y1 = y0 + h;
        return kind switch
        {
            FlowShapeKind.Decision =>
                $"M {N(x0 + (w / 2))},{N(y0)} L {N(x1)},{N(y0 + (h / 2))} L {N(x0 + (w / 2))},{N(y1)} L {N(x0)},{N(y0 + (h / 2))} Z",
            FlowShapeKind.Terminator => Terminator(x0, y0, w, h),
            FlowShapeKind.InputOutput =>
                $"M {N(x0 + Skew(w, h))},{N(y0)} L {N(x1)},{N(y0)} L {N(x1 - Skew(w, h))},{N(y1)} L {N(x0)},{N(y1)} Z",
            FlowShapeKind.Document => Document(x0, y0, w, h),
            FlowShapeKind.Database => Database(x0, y0, w, h),
            _ => $"M {N(x0)},{N(y0)} L {N(x1)},{N(y0)} L {N(x1)},{N(y1)} L {N(x0)},{N(y1)} Z"
        };
    }

    /// <summary>The area inside the outline where the text is centred.</summary>
    public static ShapeRect TextArea(FlowShapeKind kind, double width, double height)
    {
        const double pad = 8;
        ShapeRect area = kind switch
        {
            FlowShapeKind.Decision => new ShapeRect(width / 4, height / 4, width / 2, height / 2),
            FlowShapeKind.Terminator => new ShapeRect(Radius(width, height) * 0.6, pad, width - (Radius(width, height) * 1.2), height - (2 * pad)),
            FlowShapeKind.InputOutput => new ShapeRect(Skew(width, height) + pad, pad, width - (2 * (Skew(width, height) + pad)), height - (2 * pad)),
            FlowShapeKind.Document => new ShapeRect(pad, pad, width - (2 * pad), height - (2 * pad) - (2 * Wave(height))),
            FlowShapeKind.Database => new ShapeRect(pad, 2 * Rim(width, height) + (pad / 2), width - (2 * pad), height - (3 * Rim(width, height)) - pad),
            _ => new ShapeRect(pad, pad, width - (2 * pad), height - (2 * pad))
        };
        return area with { Width = Math.Max(0, area.Width), Height = Math.Max(0, area.Height) };
    }

    /// <summary>Where a connection line meets the outline on <paramref name="side"/>.</summary>
    public static ShapePoint Anchor(FlowShapeKind kind, double width, double height, ShapeAnchorSide side) => side switch
    {
        ShapeAnchorSide.Top => new ShapePoint(width / 2, 0),
        ShapeAnchorSide.Bottom => new ShapePoint(width / 2, kind == FlowShapeKind.Document ? height - Wave(height) : height),
        ShapeAnchorSide.Left => new ShapePoint(kind == FlowShapeKind.InputOutput ? Skew(width, height) / 2 : 0, height / 2),
        _ => new ShapePoint(kind == FlowShapeKind.InputOutput ? width - (Skew(width, height) / 2) : width, height / 2)
    };

    private static string Terminator(double x, double y, double w, double h)
    {
        double r = Radius(w, h);
        return $"M {N(x + r)},{N(y)} L {N(x + w - r)},{N(y)} A {N(r)},{N(r)} 0 0 1 {N(x + w - r)},{N(y + h)} " +
               $"L {N(x + r)},{N(y + h)} A {N(r)},{N(r)} 0 0 1 {N(x + r)},{N(y)} Z";
    }

    private static string Document(double x, double y, double w, double h)
    {
        double a = Wave(h);
        double baseline = y + h - a;
        return $"M {N(x)},{N(y)} L {N(x + w)},{N(y)} L {N(x + w)},{N(baseline)} " +
               $"Q {N(x + (w * 0.75))},{N(baseline - a)} {N(x + (w / 2))},{N(baseline)} T {N(x)},{N(baseline)} Z";
    }

    private static string Database(double x, double y, double w, double h)
    {
        double rx = w / 2;
        double ry = Rim(w, h);
        return $"M {N(x)},{N(y + ry)} A {N(rx)},{N(ry)} 0 0 1 {N(x + w)},{N(y + ry)} L {N(x + w)},{N(y + h - ry)} " +
               $"A {N(rx)},{N(ry)} 0 0 1 {N(x)},{N(y + h - ry)} Z " +
               $"M {N(x)},{N(y + ry)} A {N(rx)},{N(ry)} 0 0 0 {N(x + w)},{N(y + ry)}";
    }

    private static double Radius(double w, double h) => Math.Min(w, h) / 2;

    private static double Skew(double w, double h) => Math.Min(w * 0.2, h * 0.5);

    private static double Wave(double h) => h * 0.1;

    private static double Rim(double w, double h) => Math.Min(h * 0.12, w * 0.25);

    private static string N(double value) => InvariantNumber.Format(value, 2);
}

/// <summary>FlowShape element core: a flowchart symbol with centred editable text, switchable between the six shapes.</summary>
public sealed class FlowShapeCore : IElementCore
{
    private readonly FlowShapeData _data;

    public FlowShapeCore()
        : this(new FlowShapeData { Shape = FlowShapeKind.Process, Text = DefaultText(FlowShapeKind.Process) })
    {
    }

    public FlowShapeCore(FlowShapeData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _data.Text ??= string.Empty;
        if (!Enum.IsDefined(_data.Shape))
        {
            _data.Shape = FlowShapeKind.Process;
        }
    }

    /// <summary>All shapes in menu order.</summary>
    public static IReadOnlyList<FlowShapeKind> AllShapes { get; } = Enum.GetValues<FlowShapeKind>();

    /// <summary>Creates a shape with its default text.</summary>
    public static FlowShapeCore Create(FlowShapeKind kind) => new(new FlowShapeData { Shape = kind, Text = DefaultText(kind) });

    /// <summary>Loads a card's TextContent; non-JSON text becomes the label of a process box.</summary>
    public static FlowShapeCore FromJson(string? textContent)
    {
        if (ElementDataLoader.TryLoad(textContent, out FlowShapeData? data))
        {
            return new FlowShapeCore(data);
        }

        return string.IsNullOrWhiteSpace(textContent)
            ? new FlowShapeCore()
            : new FlowShapeCore(new FlowShapeData { Shape = FlowShapeKind.Process, Text = textContent.Trim() });
    }

    public string ToJson() => ElementJson.Serialize(_data);

    public FlowShapeKind Shape
    {
        get => _data.Shape;
        set => _data.Shape = Enum.IsDefined(value) ? value : FlowShapeKind.Process;
    }

    public string Text
    {
        get => _data.Text;
        set => _data.Text = value ?? string.Empty;
    }

    /// <summary>Switches to the next shape in <see cref="AllShapes"/> (wrapping) and returns it.</summary>
    public FlowShapeKind NextShape()
    {
        int index = (AllShapes.ToList().IndexOf(_data.Shape) + 1) % AllShapes.Count;
        _data.Shape = AllShapes[index];
        return _data.Shape;
    }

    public string PathData(double width, double height, double inset = 1) => FlowShapeGeometry.PathData(_data.Shape, width, height, inset);

    public ShapeRect TextArea(double width, double height) => FlowShapeGeometry.TextArea(_data.Shape, width, height);

    public ShapePoint Anchor(double width, double height, ShapeAnchorSide side) => FlowShapeGeometry.Anchor(_data.Shape, width, height, side);

    /// <summary>Readable name: "Process", "Decision", "Start / End", "Input / Output", "Document", "Database".</summary>
    public static string DisplayName(FlowShapeKind kind) => kind switch
    {
        FlowShapeKind.Decision => "Decision",
        FlowShapeKind.Terminator => "Start / End",
        FlowShapeKind.InputOutput => "Input / Output",
        FlowShapeKind.Document => "Document",
        FlowShapeKind.Database => "Database",
        _ => "Process"
    };

    /// <summary>Text a new shape starts with.</summary>
    public static string DefaultText(FlowShapeKind kind) => kind switch
    {
        FlowShapeKind.Decision => "Condition?",
        FlowShapeKind.Terminator => "Start",
        FlowShapeKind.InputOutput => "Read input",
        FlowShapeKind.Document => "Report",
        FlowShapeKind.Database => "Database",
        _ => "Process step"
    };

    /// <summary>Suggested card size (the diamond needs more room for the same text).</summary>
    public static (double Width, double Height) DefaultSize(FlowShapeKind kind) => kind switch
    {
        FlowShapeKind.Decision => (200, 140),
        FlowShapeKind.Terminator => (180, 80),
        FlowShapeKind.Database => (160, 130),
        _ => (190, 100)
    };

    /// <summary>The shape's text.</summary>
    public string ToPlainText() => _data.Text.Trim();

    /// <summary>The title heading and "**Decision:** text".</summary>
    public string ToMarkdown(string title) =>
        MarkdownText.Document(title, $"**{DisplayName(_data.Shape)}:** {MarkdownText.EscapeInline(MarkdownText.OneLine(_data.Text))}");
}
