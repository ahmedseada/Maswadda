using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>
/// Boxes in lines as wide as the card allows, each joined to the next with an arrow. Its items are the lines, so the list draws only
/// those in sight, however long the process is.
/// </summary>
public sealed class StepFlow : ItemsControl
{
    public static readonly DependencyProperty StepsProperty = DependencyProperty.Register(
        nameof(Steps), typeof(IEnumerable), typeof(StepFlow), new PropertyMetadata(null, (d, e) => ((StepFlow)d).OnStepsChanged(e)));

    private const int BoxesAtOnce = 4;

    private readonly ObservableCollection<StepLine> _lines = [];
    private int _columns;
    private DispatcherOperation? _waiting;

    public StepFlow()
    {
        ItemsSource = _lines;
        Loaded += (_, _) => Listen(on: true);
        Unloaded += (_, _) => Listen(on: false);
    }

    public IEnumerable? Steps
    {
        get => (IEnumerable?)GetValue(StepsProperty);
        set => SetValue(StepsProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        int columns = StepLinePanel.ColumnsIn(constraint.Width);
        if (columns != _columns)
        {
            _columns = columns;
            Fill();
        }

        return base.MeasureOverride(constraint);
    }

    private void OnStepsChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyCollectionChanged before)
        {
            before.CollectionChanged -= OnRowsChanged;
        }

        if (IsLoaded)
        {
            Listen(on: true);
        }

        Fill();
    }

    private void Listen(bool on)
    {
        if (Steps is INotifyCollectionChanged rows)
        {
            rows.CollectionChanged -= OnRowsChanged;
            if (on)
            {
                rows.CollectionChanged += OnRowsChanged;
                FillOnce(DispatcherPriority.Background);
            }
        }
    }

    /// <summary>Many rows can come at once (a paste), so the lines are filled once after them, before anything takes the cursor.</summary>
    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => FillOnce(DispatcherPriority.DataBind);

    /// <summary>One filling waits at a time: two of them would add twice as many lines before the window can answer.</summary>
    private void FillOnce(DispatcherPriority priority)
    {
        if (_waiting is { Status: DispatcherOperationStatus.Pending } waiting)
        {
            if (waiting.Priority < priority)
            {
                waiting.Priority = priority;
            }

            return;
        }

        _waiting = Dispatcher.BeginInvoke(priority, () => Fill());
    }

    /// <summary>
    /// A large card shows dozens of boxes at once, so new lines come a few at a time, behind input: the window answers between them.
    /// </summary>
    private void Fill() => Fill(Math.Max(1, BoxesAtOnce / Math.Max(1, _columns)));

    /// <summary>Adds the lines that still wait, so that a row far below can be scrolled to. Only those in sight are drawn.</summary>
    internal void FillAll() => Fill(int.MaxValue);

    private void Fill(int room)
    {
        if (_columns == 0)
        {
            return;
        }

        object[][] lines = [.. (Steps?.Cast<object>() ?? []).Chunk(_columns)];
        for (int i = 0; i < lines.Length; i++)
        {
            if (i == _lines.Count)
            {
                if (room-- == 0)
                {
                    FillOnce(DispatcherPriority.Background);
                    return;
                }

                _lines.Add(new StepLine(isFirst: i == 0));
            }

            _lines[i].Columns = _columns;
            _lines[i].Fill(lines[i]);
        }

        while (_lines.Count > lines.Length)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }
    }
}

/// <summary>The boxes of one line.</summary>
public sealed class StepLine(bool isFirst) : ObservableObject, IRowGroup
{
    /// <summary>How many boxes a full line has.</summary>
    public int Columns
    {
        get;
        internal set => SetProperty(ref field, value);
    } = 1;

    public ObservableCollection<object> Boxes { get; } = [];

    public bool IsFirst => isFirst;

    IReadOnlyCollection<object> IRowGroup.Rows => Boxes;

    /// <summary>Changes only what differs, so a box that stays keeps its cursor.</summary>
    internal void Fill(object[] boxes)
    {
        for (int i = 0; i < boxes.Length; i++)
        {
            int at = Boxes.IndexOf(boxes[i]);
            if (at < 0)
            {
                Boxes.Insert(i, boxes[i]);
            }
            else if (at != i)
            {
                Boxes.Move(at, i);
            }
        }

        while (Boxes.Count > boxes.Length)
        {
            Boxes.RemoveAt(Boxes.Count - 1);
        }
    }
}

/// <summary>
/// One line of equal boxes with its arrows: across from box to box, and into the first box from the last one of the line above. A
/// right-to-left card mirrors all of it.
/// </summary>
public sealed class StepLinePanel : Panel
{
    private const double MinBox = 140;
    private const double MaxBox = 230;
    private const double Gap = 26;
    private const double Head = 4;
    private const double ScrollBarWidth = 10; // counted always, so that the bar never changes the number of columns

    public static readonly DependencyProperty ArrowBrushProperty = DependencyProperty.Register(
        nameof(ArrowBrush), typeof(Brush), typeof(StepLinePanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsFirstLineProperty = DependencyProperty.Register(
        nameof(IsFirstLine), typeof(bool), typeof(StepLinePanel), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(StepLinePanel), new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private double _box;

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public Brush? ArrowBrush
    {
        get => (Brush?)GetValue(ArrowBrushProperty);
        set => SetValue(ArrowBrushProperty, value);
    }

    public bool IsFirstLine
    {
        get => (bool)GetValue(IsFirstLineProperty);
        set => SetValue(IsFirstLineProperty, value);
    }

    private double Top => IsFirstLine ? 0 : Gap;

    /// <summary>How many boxes stand beside each other.</summary>
    public static int ColumnsIn(double width) => double.IsInfinity(width) ? 3 : Math.Max(1, (int)((width - ScrollBarWidth + Gap) / (MinBox + Gap)));

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? (MinBox + Gap) * Columns : availableSize.Width;
        _box = Columns == 1 ? width : Math.Clamp((width - (Gap * (Columns - 1))) / Columns, 0, MaxBox);
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(_box, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(Math.Min(width, (_box * InternalChildren.Count) + (Gap * Math.Max(0, InternalChildren.Count - 1))), Top + height + 1);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            InternalChildren[i].Arrange(new Rect(i * (_box + Gap), Top, _box, Math.Max(0, finalSize.Height - Top - 1)));
        }

        InvalidateVisual();
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ArrowBrush is null || InternalChildren.Count == 0)
        {
            return;
        }

        var pen = new Pen(ArrowBrush, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var lines = new StreamGeometry();
        using (StreamGeometryContext to = lines.Open())
        {
            double middle = Top + ((RenderSize.Height - Top) / 2);
            for (int i = 1; i < InternalChildren.Count; i++)
            {
                double right = i * (_box + Gap);
                Arrow(to, [new Point(right - Gap + 4, middle), new Point(right - 4, middle)], new Vector(1, 0));
            }

            if (!IsFirstLine)
            {
                double first = _box / 2;
                double last = ((Columns - 1) * (_box + Gap)) + first;
                Arrow(to, Columns == 1
                    ? [new Point(first, 4), new Point(first, Gap - 4)]
                    : [new Point(last, 3), new Point(last, (Gap / 2) - 2), new Point(first, (Gap / 2) - 2), new Point(first, Gap - 3)], new Vector(0, 1));
            }
        }

        lines.Freeze();
        dc.DrawGeometry(null, pen, lines);
    }

    private static void Arrow(StreamGeometryContext to, Point[] points, Vector way)
    {
        to.BeginFigure(points[0], isFilled: false, isClosed: false);
        to.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: true);
        Point tip = points[^1];
        var side = new Vector(way.Y, way.X);
        to.BeginFigure(tip - (way * Head) + (side * Head), isFilled: false, isClosed: false);
        to.PolyLineTo([tip, tip - (way * Head) - (side * Head)], isStroked: true, isSmoothJoin: true);
    }
}

/// <summary>The width of one of several things that share a row: the row's width by their count, but never below the parameter.</summary>
public sealed class ShareOfWidthConverter : IMultiValueConverter
{
    public static ShareOfWidthConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        double least = System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture);
        return values is [double width, int count] && count > 0 ? Math.Max(least, Math.Floor(width / count)) : least;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
