namespace Maswadda.Domain.ValueObjects;

/// <summary>Immutable spatial bounds of an item in board world coordinates.</summary>
public readonly record struct CanvasRect(double X, double Y, double Width, double Height)
{
    public const double MinWidth = 80.0;
    public const double MinHeight = 48.0;

    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + (Width / 2.0);
    public double CenterY => Y + (Height / 2.0);

    /// <summary>Creates a validated rectangle with clamped minimum dimensions.</summary>
    public static CanvasRect Create(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Canvas coordinates must be finite numbers.");
        }

        double safeWidth = double.IsFinite(width) ? Math.Max(MinWidth, width) : MinWidth;
        double safeHeight = double.IsFinite(height) ? Math.Max(MinHeight, height) : MinHeight;
        return new CanvasRect(x, y, safeWidth, safeHeight);
    }

    /// <summary>Returns a new rectangle shifted by the specified delta.</summary>
    public CanvasRect Translate(double dx, double dy) => Create(X + dx, Y + dy, Width, Height);

    /// <summary>Returns a new rectangle with updated dimensions.</summary>
    public CanvasRect Resize(double width, double height) => Create(X, Y, width, height);

    /// <summary>Creates a normalized rectangle from two arbitrary corner points.</summary>
    public static CanvasRect FromPoints(double x1, double y1, double x2, double y2)
    {
        double left = Math.Min(x1, x2);
        double top = Math.Min(y1, y2);
        return new CanvasRect(left, top, Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    /// <summary>Returns true when this rectangle overlaps <paramref name="other"/>.</summary>
    public bool Intersects(CanvasRect other) =>
        X <= other.Right &&
        Right >= other.X &&
        Y <= other.Bottom &&
        Bottom >= other.Y;
}
