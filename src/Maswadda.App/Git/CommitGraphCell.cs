using System.Windows;
using System.Windows.Media;
using Maswadda.Application.Git;

namespace Maswadda.App.Git;

/// <summary>Draws one row of the commit graph. The rows have the same height and no space between them, so the lines meet.</summary>
public sealed class CommitGraphCell : FrameworkElement
{
    /// <summary>Lanes further right are not drawn: the message must keep its room.</summary>
    public const int MaxLanes = 16;

    private const double LaneWidth = 14;

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(GraphRow), typeof(CommitGraphCell),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    // Middle tones, to be seen on the light and the dark themes.
    private static readonly Pen[] Pens = [.. new[] { "#3B82F6", "#F97316", "#22A06B", "#D946A6", "#A07CF0", "#C99A1B", "#14A3B8", "#E5534B" }.Select(MakePen)];

    public GraphRow? Row
    {
        get => (GraphRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(Row?.LaneCount ?? 0, MaxLanes) * LaneWidth, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (Row is not { } row)
        {
            return;
        }

        double middle = ActualHeight / 2;
        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        foreach (GraphLine line in row.Lines)
        {
            var from = new Point(X(line.From), line.IsTop ? 0 : middle);
            var to = new Point(X(line.To), line.IsTop ? middle : ActualHeight);
            Pen pen = Pens[line.ColorLane % Pens.Length];
            if (line.From == line.To)
            {
                drawingContext.DrawLine(pen, from, to);
                continue;
            }

            double half = (from.Y + to.Y) / 2;
            var curve = new StreamGeometry();
            using (StreamGeometryContext context = curve.Open())
            {
                context.BeginFigure(from, isFilled: false, isClosed: false);
                context.BezierTo(new Point(from.X, half), new Point(to.X, half), to, isStroked: true, isSmoothJoin: true);
            }

            curve.Freeze();
            drawingContext.DrawGeometry(null, pen, curve);
        }

        Pen dot = Pens[row.Lane % Pens.Length];
        drawingContext.DrawEllipse(row.IsMerge ? (Brush)FindResource("SurfaceBrush") : dot.Brush, dot, new Point(X(row.Lane), middle), 3.5, 3.5);
        drawingContext.Pop();
    }

    private static double X(int lane) => (lane * LaneWidth) + (LaneWidth / 2);

    private static Pen MakePen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        var pen = new Pen(brush, 1.75);
        pen.Freeze();
        return pen;
    }
}
