namespace Maswadda.App.ScreenTools;

/// <summary>A pixel of the screens together, as Windows counts them: a screen left of or above the main one has negative ones.</summary>
public readonly record struct PixelPoint(int X, int Y);

/// <summary>Real pixels of the screens, whatever their scaling is.</summary>
public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;

    public int Bottom => Top + Height;

    public PixelRect Grown(int by) => new(Left - by, Top - by, Width + (2 * by), Height + (2 * by));

    /// <summary>The part of it that is in <paramref name="other"/>.</summary>
    public PixelRect Within(PixelRect other)
    {
        int left = Math.Max(Left, other.Left);
        int top = Math.Max(Top, other.Top);
        return new PixelRect(left, top, Math.Max(0, Math.Min(Right, other.Right) - left), Math.Max(0, Math.Min(Bottom, other.Bottom) - top));
    }

    public bool Touches(PixelRect other) => Within(other) is { Width: > 0, Height: > 0 };

    public PixelPoint Clamp(PixelPoint point) => new(Math.Clamp(point.X, Left, Right - 1), Math.Clamp(point.Y, Top, Bottom - 1));
}

/// <summary>From one pixel to another. Both are part of what is measured, so an edge to edge drag over a screen has the size of the screen.</summary>
public readonly record struct PixelLine(PixelPoint From, PixelPoint To)
{
    public int Width => Math.Abs(To.X - From.X) + 1;

    public int Height => Math.Abs(To.Y - From.Y) + 1;

    public PixelRect Box => new(Math.Min(From.X, To.X), Math.Min(From.Y, To.Y), Width, Height);

    public bool IsPoint => From == To;
}

/// <summary>What the mouse and the arrow keys make of a measurement. It knows no window, so tests need no mouse.</summary>
public sealed class ScreenDrag(PixelRect screens)
{
    private PixelLine? _before;
    private (int X, int Y) _moved;

    public PixelLine? Line { get; private set; }

    public bool IsDragging { get; private set; }

    public void Down(PixelPoint at)
    {
        _before = Line;
        _moved = (0, 0);
        at = screens.Clamp(at);
        Line = new PixelLine(at, at);
        IsDragging = true;
    }

    public void Move(PixelPoint at)
    {
        if (IsDragging && Line is { } line)
        {
            Line = line with { To = screens.Clamp(new PixelPoint(at.X + _moved.X, at.Y + _moved.Y)) };
        }
    }

    /// <summary>A click without a way leaves the measurement before it.</summary>
    public void Up(PixelPoint at)
    {
        if (!IsDragging)
        {
            return;
        }

        Move(at);
        IsDragging = false;
        Line = Line is { IsPoint: false } ? Line : _before;
    }

    /// <summary>The end that is dragged goes on by single pixels, also while the button is down.</summary>
    public void Nudge(int x, int y)
    {
        if (Line is not { } line)
        {
            return;
        }

        PixelPoint to = screens.Clamp(new PixelPoint(line.To.X + x, line.To.Y + y));
        _moved = (_moved.X + to.X - line.To.X, _moved.Y + to.Y - line.To.Y);
        Line = line with { To = to };
    }

    /// <summary>Ends it: what is finished stays, a drag that is not does not count.</summary>
    public PixelLine? End() => IsDragging ? _before : Line;
}

/// <summary>Where the small windows of the screen tools go.</summary>
public static class ScreenPlaces
{
    private const int Gap = 18;

    /// <summary>Beside the pointer, on its screen, and never over the pointer.</summary>
    public static PixelPoint Beside(PixelPoint pointer, int width, int height, PixelRect screen)
    {
        int x = pointer.X + Gap + width <= screen.Right ? pointer.X + Gap : pointer.X - Gap - width;
        int y = pointer.Y + Gap + height <= screen.Bottom ? pointer.Y + Gap : pointer.Y - Gap - height;
        return new PixelPoint(Math.Max(screen.Left, x), Math.Max(screen.Top, y));
    }

    /// <summary>Below what is recorded, else above it, else inside at its lower edge.</summary>
    public static PixelPoint Bar(PixelRect area, int width, int height, PixelRect screen, int frame)
    {
        int gap = frame + 5;
        int x = Math.Clamp(area.Left + ((area.Width - width) / 2), screen.Left, Math.Max(screen.Left, screen.Right - width));
        int y = area.Bottom + gap + height <= screen.Bottom ? area.Bottom + gap
            : area.Top - gap - height >= screen.Top ? area.Top - gap - height
            : Math.Min(area.Bottom, screen.Bottom) - gap - height;
        return new PixelPoint(x, Math.Max(screen.Top, y));
    }
}
