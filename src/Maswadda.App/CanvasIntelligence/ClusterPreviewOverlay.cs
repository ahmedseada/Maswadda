using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Maswadda.Application.CanvasIntelligence;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>
/// Non-interactive overlay drawn above the canvas while an Organize proposal is open: a tinted frame and label per
/// group, a dashed ghost outline where each card would go, and a faint arrow from its current spot. Uses the same
/// world→screen mapping as the canvas (screen = world × zoom + pan).
/// </summary>
public sealed class ClusterPreviewOverlay : FrameworkElement
{
    public static readonly DependencyProperty PlanProperty = DependencyProperty.Register(
        nameof(Plan), typeof(OrganizerPlan), typeof(ClusterPreviewOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PanXProperty = DependencyProperty.Register(
        nameof(PanX), typeof(double), typeof(ClusterPreviewOverlay),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PanYProperty = DependencyProperty.Register(
        nameof(PanY), typeof(double), typeof(ClusterPreviewOverlay),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(ClusterPreviewOverlay),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public ClusterPreviewOverlay()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    public OrganizerPlan? Plan
    {
        get => (OrganizerPlan?)GetValue(PlanProperty);
        set => SetValue(PlanProperty, value);
    }

    public double PanX
    {
        get => (double)GetValue(PanXProperty);
        set => SetValue(PanXProperty, value);
    }

    public double PanY
    {
        get => (double)GetValue(PanYProperty);
        set => SetValue(PanYProperty, value);
    }

    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        OrganizerPlan? plan = Plan;
        if (plan is null)
        {
            return;
        }

        double zoom = Zoom <= 0 ? 1.0 : Zoom;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Point ToScreen(double x, double y) => new((x * zoom) + PanX, (y * zoom) + PanY);
        Rect ToScreenRect(Domain.ValueObjects.CanvasRect r) => new(ToScreen(r.X, r.Y), new Size(r.Width * zoom, r.Height * zoom));

        foreach (OrganizerGroup group in plan.Groups)
        {
            Color color = ParseColor(SpatialOrganizerService.ColorOf(group.Index));
            var fill = new SolidColorBrush(Color.FromArgb(22, color.R, color.G, color.B));
            var border = new Pen(new SolidColorBrush(Color.FromArgb(150, color.R, color.G, color.B)), 1.5);
            Rect frame = ToScreenRect(group.Frame);
            dc.DrawRoundedRectangle(fill, border, frame, 14 * zoom, 14 * zoom);

            string label = $"{group.Label}  ·  {group.ItemIds.Count.ToString(CultureInfo.CurrentCulture)}";
            var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace,
                Math.Clamp(18 * zoom, 10, 28), new SolidColorBrush(color), dpi)
            {
                MaxTextWidth = Math.Max(40, frame.Width - (24 * zoom)),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(text, new Point(frame.X + (16 * zoom), frame.Y + (14 * zoom)));
        }

        var arrowPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 100, 116, 139)), 1.0) { DashStyle = DashStyles.Dot };
        foreach (OrganizerPlacement placement in plan.Placements)
        {
            Color color = ParseColor(SpatialOrganizerService.ColorOf(placement.GroupIndex));
            var ghostPen = new Pen(new SolidColorBrush(Color.FromArgb(220, color.R, color.G, color.B)), 1.6) { DashStyle = DashStyles.Dash };
            var ghostFill = new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B));
            Rect to = ToScreenRect(placement.To);
            Rect from = ToScreenRect(placement.From);
            if (Math.Abs(from.X - to.X) > 1 || Math.Abs(from.Y - to.Y) > 1)
            {
                dc.DrawLine(arrowPen, Center(from), Center(to));
            }

            dc.DrawRoundedRectangle(ghostFill, ghostPen, to, 10 * zoom, 10 * zoom);
            if (to.Width > 40 && to.Height > 18)
            {
                var title = new FormattedText(placement.Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace,
                    Math.Clamp(12 * zoom, 8, 16), new SolidColorBrush(Color.FromArgb(230, color.R, color.G, color.B)), dpi)
                {
                    MaxTextWidth = Math.Max(20, to.Width - (16 * zoom)),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(title, new Point(to.X + (8 * zoom), to.Y + (6 * zoom)));
            }
        }

        dc.Pop();
    }

    private static Point Center(Rect r) => new(r.X + (r.Width / 2), r.Y + (r.Height / 2));

    private static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
