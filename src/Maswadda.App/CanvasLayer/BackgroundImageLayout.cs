using System.Windows;

namespace Maswadda.App.CanvasLayer;

/// <summary>Where a background image is drawn for each fill mode. Shared by the live canvas and the PNG export.</summary>
public static class BackgroundImageLayout
{
    /// <summary>
    /// Destination rectangle of the image inside <paramref name="area"/> (for <see cref="BackgroundImageFit.Tile"/>: the
    /// first tile, anchored at the area's top-left). <paramref name="image"/> is the image's natural size.
    /// </summary>
    public static Rect Compute(Rect area, Size image, BackgroundImageFit fit)
    {
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0 || image.Width <= 0 || image.Height <= 0)
        {
            return Rect.Empty;
        }

        switch (fit)
        {
            case BackgroundImageFit.Stretch:
                return area;

            case BackgroundImageFit.Tile:
                return new Rect(area.X, area.Y, image.Width, image.Height);

            case BackgroundImageFit.Center:
                return Centered(area, image.Width, image.Height);

            case BackgroundImageFit.Fit:
            {
                double scale = Math.Min(area.Width / image.Width, area.Height / image.Height);
                return Centered(area, image.Width * scale, image.Height * scale);
            }

            default:
            {
                double scale = Math.Max(area.Width / image.Width, area.Height / image.Height);
                return Centered(area, image.Width * scale, image.Height * scale);
            }
        }
    }

    /// <summary>
    /// Layout for an image that pans and zooms with the cards: it lives in world space (one image centred on the world
    /// origin, or tiles anchored there) and is mapped to the screen through the current pan and zoom.
    /// </summary>
    public static Rect ComputeWorldAnchored(Size image, BackgroundImageFit fit, double panX, double panY, double zoom)
    {
        if (image.Width <= 0 || image.Height <= 0 || zoom <= 0)
        {
            return Rect.Empty;
        }

        Rect world = fit == BackgroundImageFit.Tile
            ? new Rect(0, 0, image.Width, image.Height)
            : new Rect(-image.Width / 2, -image.Height / 2, image.Width, image.Height);
        return new Rect(world.X * zoom + panX, world.Y * zoom + panY, world.Width * zoom, world.Height * zoom);
    }

    private static Rect Centered(Rect area, double width, double height) =>
        new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
}
