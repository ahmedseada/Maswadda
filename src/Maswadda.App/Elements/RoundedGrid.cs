using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Maswadda.App.Elements;

/// <summary>
/// A grid cut to round corners, for a picture that fills its card: a Border's corner radius draws round, but does not cut
/// what is inside it. On a frameless card the picture is the card, so it gets the card's own corners.
/// </summary>
public sealed class RoundedGrid : Grid
{
    /// <summary>The corner radius of <c>PART_Card</c> in ElementChrome.xaml.</summary>
    private const double CardRadius = 10;

    public static readonly DependencyProperty IsRoundedProperty = DependencyProperty.Register(
        nameof(IsRounded), typeof(bool), typeof(RoundedGrid), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double CornerRadius { get; set; }

    /// <summary>False leaves the corners as they are (a picture shown whole).</summary>
    public bool IsRounded
    {
        get => (bool)GetValue(IsRoundedProperty);
        set => SetValue(IsRoundedProperty, value);
    }

    protected override Geometry? GetLayoutClip(Size layoutSlotSize)
    {
        if (!IsRounded)
        {
            return base.GetLayoutClip(layoutSlotSize);
        }

        double radius = ElementChrome.GetIsBodyFrameless(this) ? CardRadius : CornerRadius;
        var clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);
        clip.Freeze();
        return clip;
    }
}
