using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Maswadda.App.Elements;

/// <summary>A grid cut to round bottom corners: a Border's corner radius draws round, but does not cut what is inside it.</summary>
public sealed class BottomRoundedGrid : Grid
{
    public double CornerRadius { get; set; }

    protected override Geometry GetLayoutClip(Size layoutSlotSize)
    {
        // The rectangle starts above the grid, so its round top corners fall outside.
        var clip = new RectangleGeometry(new Rect(0, -CornerRadius, ActualWidth, ActualHeight + CornerRadius), CornerRadius, CornerRadius);
        clip.Freeze();
        return clip;
    }
}
