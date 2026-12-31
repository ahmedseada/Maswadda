using System.Windows;
using System.Windows.Controls;

namespace Maswadda.App.Elements;

/// <summary>How the way between two stops of an app's pipeline is drawn. Its word and its hint say the same.</summary>
public enum DeployWayState
{
    /// <summary>Both ends have the same version. A click does it once more.</summary>
    Quiet,

    /// <summary>Something waits to move over it.</summary>
    Waiting,

    /// <summary>It goes on now.</summary>
    Running,

    /// <summary>It begins when the way before it is done.</summary>
    Next,

    /// <summary>There is nothing that could move yet.</summary>
    Blocked,

    /// <summary>The last try failed; what was at its end before is still there.</summary>
    Failed
}

/// <summary>A stop of an app's pipeline, or the way to the next one.</summary>
public enum DeployPlaceInLine
{
    None,
    Source,
    Publish,
    Published,
    Deploy,
    Live
}

/// <summary>Lays its children out in as many columns of the same width as fit, row by row. A row is as high as its highest child.</summary>
public sealed class DeployFlow : Panel
{
    public static readonly DependencyProperty ColumnFromProperty = DependencyProperty.Register(nameof(ColumnFrom), typeof(double), typeof(DeployFlow), new FrameworkPropertyMetadata(370d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(DeployFlow), new FrameworkPropertyMetadata(8d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The least width of a column when there are several.</summary>
    public double ColumnFrom
    {
        get => (double)GetValue(ColumnFromProperty);
        set => SetValue(ColumnFromProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? ColumnFrom : availableSize.Width;
        (int columns, double each) = Columns(width);
        double height = 0, row = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Measure(new Size(each, double.PositiveInfinity));
            row = i % columns == 0 ? InternalChildren[i].DesiredSize.Height : Math.Max(row, InternalChildren[i].DesiredSize.Height);
            if (i % columns == columns - 1 || i == InternalChildren.Count - 1)
            {
                height += row + (height > 0 ? Gap : 0);
            }
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int columns, double each) = Columns(finalSize.Width);
        double top = 0;
        for (int i = 0; i < InternalChildren.Count; i += columns)
        {
            UIElement[] row = [.. InternalChildren.Cast<UIElement>().Skip(i).Take(columns)];
            double height = row.Max(c => c.DesiredSize.Height);
            for (int at = 0; at < row.Length; at++)
            {
                row[at].Arrange(new Rect(at * (each + Gap), top, each, height));
            }

            top += height + Gap;
        }

        return finalSize;
    }

    private (int Count, double Each) Columns(double width)
    {
        int count = Math.Max(1, (int)((width + Gap) / (ColumnFrom + Gap)));
        return (count, Math.Max(0, (width - (Gap * (count - 1))) / count));
    }
}
