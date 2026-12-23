using System.Windows;
using System.Windows.Media;

namespace Maswadda.App.CanvasLayer;

/// <summary>
/// A named canvas background pattern. The pattern is drawn as an opacity mask (opaque where the pattern is) so the
/// colour always comes from the active theme's <c>CanvasPatternBrush</c>: a theme switch recolours it with no rebuild.
/// </summary>
public sealed class CanvasBackgroundPreset
{
    private readonly Func<double, double> _worldTileSize;
    private readonly Func<double, Drawing?> _buildTile;

    internal CanvasBackgroundPreset(
        string id,
        string displayName,
        string description,
        bool followsGridSize,
        Func<double, double> worldTileSize,
        Func<double, Drawing?> buildTile,
        double swatchTilePixels)
    {
        Id = id;
        DisplayName = displayName;
        Description = description;
        FollowsGridSize = followsGridSize;
        _worldTileSize = worldTileSize;
        _buildTile = buildTile;
        IsSolid = buildTile(10) is null;
        SwatchMask = CreateMaskBrush(swatchTilePixels, new Rect(0, 0, swatchTilePixels, swatchTilePixels));
    }

    /// <summary>Persisted id (stored per pad in <c>boards.canvas_background</c>); never rename one.</summary>
    public string Id { get; }

    public string DisplayName { get; }

    public string Description { get; }

    /// <summary>True when the pattern cell equals the snap grid size, so it lines up with snapping.</summary>
    public bool FollowsGridSize { get; }

    public bool IsSolid { get; }

    /// <summary>Small frozen preview mask used by the background gallery swatches.</summary>
    public Brush? SwatchMask { get; }

    /// <summary>Size of one pattern tile in world units.</summary>
    public double WorldTileSize(double gridSize) => _worldTileSize(gridSize);

    /// <summary>
    /// Builds the tiling opacity mask. <paramref name="tilePixels"/> is the drawn size of one tile (the pattern is built at
    /// that size so strokes stay crisp); <paramref name="viewport"/> places the first tile. Leave <paramref name="freeze"/>
    /// off to move the tiles later by changing <see cref="TileBrush.Viewport"/> (panning).
    /// </summary>
    public DrawingBrush? CreateMaskBrush(double tilePixels, Rect viewport, bool freeze = true)
    {
        Drawing? tile = _buildTile(tilePixels);
        if (tile is null)
        {
            return null;
        }

        var brush = new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            Viewbox = new Rect(0, 0, tilePixels, tilePixels),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = viewport,
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };
        if (freeze)
        {
            brush.Freeze();
        }

        return brush;
    }

    public override string ToString() => DisplayName;
}

/// <summary>Registry of the built-in canvas backgrounds and the snap-grid overlay, shared by the canvas, PNG export, the Pad ▾ gallery and Settings.</summary>
public static class CanvasBackgroundPresets
{
    public const string DefaultId = "Doodle";

    /// <summary>Patterns are never drawn denser than this on screen; the tile doubles until it is at least this big.</summary>
    public const double MinimumTilePixels = 9.0;

    private static readonly Brush Ink = CreateInk();

    static CanvasBackgroundPresets()
    {
        All =
        [
            new CanvasBackgroundPreset(
                "Doodle", "Doodle", "Faint sketches of notes, media and links",
                followsGridSize: false, _ => 180.0, BuildDoodle, swatchTilePixels: 64),
            new CanvasBackgroundPreset(
                "Dots", "Dot grid", "A dot on every grid point",
                followsGridSize: true, g => g, BuildDots, swatchTilePixels: 11),
            new CanvasBackgroundPreset(
                "Grid", "Squares", "Square grid that matches the snap size",
                followsGridSize: true, g => g, BuildGrid, swatchTilePixels: 11),
            new CanvasBackgroundPreset(
                "GraphPaper", "Graph paper", "Fine squares with a bold line every five",
                followsGridSize: true, g => g * 5, BuildGraphPaper, swatchTilePixels: 40),
            new CanvasBackgroundPreset(
                "Lined", "Ruled lines", "Notebook lines for writing",
                followsGridSize: true, g => g, BuildLined, swatchTilePixels: 11),
            new CanvasBackgroundPreset(
                "Crosses", "Crosses", "Small plus marks on a wide grid",
                followsGridSize: true, g => g * 2, BuildCrosses, swatchTilePixels: 20),
            new CanvasBackgroundPreset(
                "Solid", "Plain", "No pattern, just the theme colour",
                followsGridSize: false, _ => 0, _ => null, swatchTilePixels: 10)
        ];
    }

    public static IReadOnlyList<CanvasBackgroundPreset> All { get; }

    /// <summary>Finds a preset by id (case-insensitive); unknown or empty ids fall back to Doodle so old boards always open.</summary>
    public static CanvasBackgroundPreset Resolve(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All.First(p => p.Id == DefaultId);

    /// <summary>
    /// On-screen tile size for a world tile at a zoom level: the world tile times the zoom, doubled until it is at least
    /// <see cref="MinimumTilePixels"/> so zoomed-out patterns thin out instead of turning into noise. Doubling keeps
    /// every drawn line on a real grid line.
    /// </summary>
    public static double ScreenTilePixels(double worldTile, double zoom)
    {
        if (worldTile <= 0 || zoom <= 0 || double.IsNaN(zoom))
        {
            return 0;
        }

        double pixels = worldTile * zoom;
        while (pixels < MinimumTilePixels)
        {
            pixels *= 2;
        }

        return pixels;
    }

    /// <summary>Viewport rectangle that keeps tiles anchored to world (0,0) while panning.</summary>
    public static Rect AnchoredViewport(double panX, double panY, double tilePixels)
    {
        if (tilePixels <= 0)
        {
            return Rect.Empty;
        }

        double offsetX = panX % tilePixels;
        double offsetY = panY % tilePixels;
        return new Rect(offsetX, offsetY, tilePixels, tilePixels);
    }

    /// <summary>Opacity mask of the snap grid overlay (one line per grid step), drawn while grid snapping is on.</summary>
    public static DrawingBrush CreateSnapGridMask(double tilePixels, Rect viewport, bool freeze = true)
    {
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(0.5, 0), new Point(0.5, tilePixels)));
        geometry.Children.Add(new LineGeometry(new Point(0, 0.5), new Point(tilePixels, 0.5)));
        var brush = new DrawingBrush(Tile(tilePixels, new GeometryDrawing(null, new Pen(Ink, 1.0), geometry)))
        {
            TileMode = TileMode.Tile,
            Viewbox = new Rect(0, 0, tilePixels, tilePixels),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = viewport,
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };
        if (freeze)
        {
            brush.Freeze();
        }

        return brush;
    }

    private static Brush CreateInk()
    {
        var brush = new SolidColorBrush(Colors.Black);
        brush.Freeze();
        return brush;
    }

    /// <summary>Wraps tile content with a transparent full-tile rectangle so the tile keeps its exact bounds.</summary>
    private static DrawingGroup Tile(double size, params Drawing[] content)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, size, size))));
        foreach (Drawing drawing in content)
        {
            group.Children.Add(drawing);
        }

        group.Freeze();
        return group;
    }

    private static Drawing BuildDots(double size)
    {
        // Dots sit on the grid intersections (the points cards snap to): a quarter dot in each tile corner.
        double radius = Math.Clamp(size * 0.07, 1.1, 2.2);
        var dots = new GeometryGroup();
        foreach (Point corner in new[] { new Point(0, 0), new Point(size, 0), new Point(0, size), new Point(size, size) })
        {
            dots.Children.Add(new EllipseGeometry(corner, radius, radius));
        }

        return Tile(size, new GeometryDrawing(Ink, null, dots));
    }

    private static Drawing BuildGrid(double size)
    {
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(0.5, 0), new Point(0.5, size)));
        geometry.Children.Add(new LineGeometry(new Point(0, 0.5), new Point(size, 0.5)));
        return Tile(size, new GeometryDrawing(null, new Pen(Ink, 1.0), geometry));
    }

    private static Drawing BuildGraphPaper(double size)
    {
        double cell = size / 5.0;
        var minor = new GeometryGroup();
        for (int i = 1; i < 5; i++)
        {
            double at = Math.Round(i * cell) + 0.5;
            minor.Children.Add(new LineGeometry(new Point(at, 0), new Point(at, size)));
            minor.Children.Add(new LineGeometry(new Point(0, at), new Point(size, at)));
        }

        var major = new GeometryGroup();
        major.Children.Add(new LineGeometry(new Point(0.75, 0), new Point(0.75, size)));
        major.Children.Add(new LineGeometry(new Point(0, 0.75), new Point(size, 0.75)));

        return Tile(
            size,
            new GeometryDrawing(null, new Pen(Ink, 0.6), minor),
            new GeometryDrawing(null, new Pen(Ink, 1.5), major));
    }

    private static Drawing BuildLined(double size)
    {
        var geometry = new LineGeometry(new Point(0, size - 0.5), new Point(size, size - 0.5));
        return Tile(size, new GeometryDrawing(null, new Pen(Ink, 1.0), geometry));
    }

    private static Drawing BuildCrosses(double size)
    {
        double arm = Math.Clamp(size * 0.09, 2.0, 4.5);
        double c = size / 2;
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(new Point(c - arm, c), new Point(c + arm, c)));
        geometry.Children.Add(new LineGeometry(new Point(c, c - arm), new Point(c, c + arm)));
        return Tile(size, new GeometryDrawing(null, new Pen(Ink, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry));
    }

    private static readonly string[] DoodleShapes =
    [
        "M 0,0 L 6,0 M 0,0 L 0,6 M 90,90 L 96,90 M 90,90 L 90,96",
        "M 18,22 L 42,22 L 42,46 L 18,46 Z M 23,29 L 37,29 M 23,35 L 34,35 M 23,41 L 31,41",
        "M 122,18 A 5,5 0 0 1 132,18 L 132,29 A 5,5 0 0 1 122,29 Z M 117,27 A 10,10 0 0 0 137,27 M 127,37 L 127,43 M 121,43 L 133,43",
        "M 72,62 L 100,62 L 100,84 L 72,84 Z M 76,80 L 84,71 L 90,77 L 94,73 L 98,80 M 80,68 A 2,2 0 1 1 80,68.1",
        "M 140,86 L 166,86 L 166,106 L 140,106 Z M 149,91 L 158,96 L 149,101 Z",
        "M 28,118 A 4,4 0 1 1 28,118.1 M 52,106 A 4,4 0 1 1 52,106.1 M 52,130 A 4,4 0 1 1 52,130.1 M 31,116 L 48,108 M 31,120 L 48,128",
        "M 116,130 L 132,130 L 138,136 L 138,158 L 116,158 Z M 132,130 L 132,136 L 138,136 M 121,143 L 133,143 M 121,149 L 130,149",
        "M 76,144 L 79,152 L 87,155 L 79,158 L 76,166 L 73,158 L 65,155 L 73,152 Z"
    ];

    private static Drawing BuildDoodle(double size)
    {
        // Authored on a 180-unit tile; strokes stay about 1.3 px whatever the drawn size.
        double scale = size / 180.0;
        double thickness = Math.Clamp(1.3 / Math.Max(scale, 0.01), 0.8, 3.0);
        var pen = new Pen(Ink, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var shapes = new DrawingGroup { Transform = new ScaleTransform(scale, scale) };
        foreach (string data in DoodleShapes)
        {
            shapes.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse(data)));
        }

        return Tile(size, shapes);
    }
}
