using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Maswadda.App.Controls;

/// <summary>What a <see cref="Skeleton"/> draws.</summary>
public enum SkeletonShape
{
    /// <summary>Rows of a list: a title line and a longer line under it.</summary>
    Rows = 0,

    /// <summary>One line of text.</summary>
    Line = 1
}

/// <summary>
/// The grey shapes shown where content is still being read. Bind <see cref="IsLoading"/>; the shapes come only when the
/// wait is longer than <see cref="Delay"/>, so quick work does not flicker. They need a free window thread like all else:
/// move the slow work off it first.
/// </summary>
public sealed class Skeleton : FrameworkElement
{
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(150);

    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        nameof(IsLoading), typeof(bool), typeof(Skeleton), new PropertyMetadata(false, (d, _) => ((Skeleton)d).OnIsLoadingChanged()));

    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(
        nameof(Shape), typeof(SkeletonShape), typeof(Skeleton),
        new FrameworkPropertyMetadata(SkeletonShape.Rows, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(Skeleton),
        new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        "Fill", typeof(Brush), typeof(Skeleton), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double RowHeight = 46;
    private const double LineHeight = 14;

    private readonly DispatcherTimer _timer;

    public Skeleton()
    {
        SetResourceReference(FillProperty, "BorderStrongBrush");
        SetCurrentValue(AutomationProperties.NameProperty, "Loading");
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = Delay };
        _timer.Tick += (_, _) => Appear();
    }

    public bool IsLoading { get => (bool)GetValue(IsLoadingProperty); set => SetValue(IsLoadingProperty, value); }

    public SkeletonShape Shape { get => (SkeletonShape)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }

    /// <summary>How many rows.</summary>
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 240 : availableSize.Width;
        return Shape switch
        {
            SkeletonShape.Line => new Size(Math.Min(width, 240), LineHeight),
            _ => new Size(width, Count * RowHeight)
        };
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var fill = (Brush?)GetValue(FillProperty);
        if (Shape == SkeletonShape.Line)
        {
            Bar(0, 1, LineHeight - 4);
            return;
        }

        for (int i = 0; i < Count; i++)
        {
            Bar(i * RowHeight + 6, 0.35, 11);
            Bar(i * RowHeight + 24, 0.8, 9);
        }

        void Bar(double top, double share, double height) =>
            drawingContext.DrawRoundedRectangle(fill, null, new Rect(0, top, ActualWidth * share, height), 4, 4);
    }

    private void OnIsLoadingChanged()
    {
        _timer.Stop();
        if (IsLoading)
        {
            _timer.Start();
            return;
        }

        BeginAnimation(OpacityProperty, null);
        Visibility = Visibility.Collapsed;
    }

    private void Appear()
    {
        _timer.Stop();
        Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation) // "Animation effects" in Windows
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    // A plain element is not in the tree that screen readers read, so it needs a peer that says it is.
    private sealed class Peer(Skeleton owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(Skeleton);

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }
}
