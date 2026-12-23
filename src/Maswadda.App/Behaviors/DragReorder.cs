using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Maswadda.App.Behaviors;

/// <summary>Where a dragged item lands relative to the element under the mouse.</summary>
public enum DropPlacement
{
    Before,
    After,
    Into
}

/// <summary>Which placements a drop target offers.</summary>
public enum DropMode
{
    /// <summary>Upper half = Before, lower half = After (a line is drawn between rows).</summary>
    Insert,

    /// <summary>The whole element is one target (it is outlined).</summary>
    Into,

    /// <summary>Top quarter = Before, bottom quarter = After, middle = Into; falls back to whatever the command accepts.</summary>
    InsertOrInto
}

/// <summary>What the drop command receives (also passed to CanExecute while dragging, to decide whether a drop is allowed).</summary>
public sealed record DropRequest(object Payload, object? Target, DropPlacement Placement);

/// <summary>
/// The one drag-and-drop / reorder behaviour, shared by pad rows, folder headers, section headers and the tab strip
/// (and reusable for any list: set <c>IsDragSource</c> on the items and <c>DropCommand</c> on the targets; set
/// <c>Orientation</c> to Horizontal on targets laid out in a row, so before/after follow left/right).
/// The payload is the source's <c>Payload</c> (or DataContext); the target object is the target's <c>DropTarget</c>
/// (or DataContext). While dragging, the command's CanExecute decides the cursor and the drop indicator:
/// a line between rows, or an outline around a folder or section.
/// </summary>
public static class DragReorder
{
    private const string PayloadFormat = "Maswadda.DragReorder.Payload";
    private const double AutoScrollMargin = 22;

    public static readonly DependencyProperty IsDragSourceProperty = DependencyProperty.RegisterAttached(
        "IsDragSource", typeof(bool), typeof(DragReorder), new PropertyMetadata(false, OnIsDragSourceChanged));

    public static readonly DependencyProperty PayloadProperty = DependencyProperty.RegisterAttached(
        "Payload", typeof(object), typeof(DragReorder), new PropertyMetadata(null));

    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.RegisterAttached(
        "DropCommand", typeof(ICommand), typeof(DragReorder), new PropertyMetadata(null, OnDropCommandChanged));

    public static readonly DependencyProperty DropModeProperty = DependencyProperty.RegisterAttached(
        "DropMode", typeof(DropMode), typeof(DragReorder), new PropertyMetadata(DropMode.Insert));

    public static readonly DependencyProperty DropTargetProperty = DependencyProperty.RegisterAttached(
        "DropTarget", typeof(object), typeof(DragReorder), new PropertyMetadata(null));

    /// <summary>Vertical (default): before/after = upper/lower half. Horizontal: before/after = left/right half.</summary>
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.RegisterAttached(
        "Orientation", typeof(Orientation), typeof(DragReorder), new PropertyMetadata(Orientation.Vertical));

    private static Point? _pressPoint;
    private static FrameworkElement? _pressedSource;
    private static DropIndicatorAdorner? _indicator;

    /// <summary>True from the moment a drag starts until it ends; click handlers use it to ignore the release.</summary>
    public static bool IsDragging { get; private set; }

    /// <summary>Raised when a drag starts / ends, so views can reveal drop zones (e.g. an empty Pinned pads section).</summary>
    public static event EventHandler? DragStarted;

    public static event EventHandler? DragEnded;

    public static bool GetIsDragSource(DependencyObject d) => (bool)d.GetValue(IsDragSourceProperty);
    public static void SetIsDragSource(DependencyObject d, bool value) => d.SetValue(IsDragSourceProperty, value);
    public static object? GetPayload(DependencyObject d) => d.GetValue(PayloadProperty);
    public static void SetPayload(DependencyObject d, object? value) => d.SetValue(PayloadProperty, value);
    public static ICommand? GetDropCommand(DependencyObject d) => (ICommand?)d.GetValue(DropCommandProperty);
    public static void SetDropCommand(DependencyObject d, ICommand? value) => d.SetValue(DropCommandProperty, value);
    public static DropMode GetDropMode(DependencyObject d) => (DropMode)d.GetValue(DropModeProperty);
    public static void SetDropMode(DependencyObject d, DropMode value) => d.SetValue(DropModeProperty, value);
    public static object? GetDropTarget(DependencyObject d) => d.GetValue(DropTargetProperty);
    public static void SetDropTarget(DependencyObject d, object? value) => d.SetValue(DropTargetProperty, value);
    public static Orientation GetOrientation(DependencyObject d) => (Orientation)d.GetValue(OrientationProperty);
    public static void SetOrientation(DependencyObject d, Orientation value) => d.SetValue(OrientationProperty, value);

    /// <summary>The placements to try, best first, for a mouse position inside a target of the given size.</summary>
    public static IReadOnlyList<DropPlacement> CandidatePlacements(DropMode mode, double y, double height)
    {
        DropPlacement half = y < height / 2 ? DropPlacement.Before : DropPlacement.After;
        return mode switch
        {
            DropMode.Into => [DropPlacement.Into],
            DropMode.InsertOrInto when y < height * 0.25 || y > height * 0.75 => [half, DropPlacement.Into],
            DropMode.InsertOrInto => [DropPlacement.Into, half],
            _ => [half]
        };
    }

    private static void OnIsDragSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.PreviewMouseLeftButtonDown -= OnSourcePreviewMouseLeftButtonDown;
        element.PreviewMouseMove -= OnSourcePreviewMouseMove;
        element.PreviewMouseLeftButtonUp -= OnSourcePreviewMouseLeftButtonUp;
        if (e.NewValue is true)
        {
            element.PreviewMouseLeftButtonDown += OnSourcePreviewMouseLeftButtonDown;
            element.PreviewMouseMove += OnSourcePreviewMouseMove;
            element.PreviewMouseLeftButtonUp += OnSourcePreviewMouseLeftButtonUp;
        }
    }

    private static void OnSourcePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement source || VisualTreeQueries.IsInsideInteractiveControl(e.OriginalSource as DependencyObject, source))
        {
            return;
        }

        _pressedSource = source;
        _pressPoint = e.GetPosition(source);
    }

    private static void OnSourcePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _pressedSource = null;
        _pressPoint = null;
    }

    private static void OnSourcePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressPoint is not { } start || !ReferenceEquals(sender, _pressedSource))
        {
            return;
        }

        FrameworkElement source = _pressedSource!;
        Vector moved = e.GetPosition(source) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressPoint = null;
        _pressedSource = null;
        object? payload = GetPayload(source) ?? source.DataContext;
        if (payload is null)
        {
            return;
        }

        IsDragging = true;
        DragStarted?.Invoke(source, EventArgs.Empty);
        try
        {
            DragDrop.DoDragDrop(source, new DataObject(PayloadFormat, payload), DragDropEffects.Move);
        }
        finally
        {
            IsDragging = false;
            HideIndicator(null);
            DragEnded?.Invoke(source, EventArgs.Empty);
        }
    }

    private static void OnDropCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        element.DragOver -= OnTargetDragOver;
        element.DragEnter -= OnTargetDragOver;
        element.DragLeave -= OnTargetDragLeave;
        element.Drop -= OnTargetDrop;
        element.AllowDrop = e.NewValue is ICommand;
        if (e.NewValue is ICommand)
        {
            element.DragOver += OnTargetDragOver;
            element.DragEnter += OnTargetDragOver;
            element.DragLeave += OnTargetDragLeave;
            element.Drop += OnTargetDrop;
        }
    }

    private static void OnTargetDragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            return;
        }

        DropRequest? request = ResolveRequest(target, e);
        e.Effects = request is null ? DragDropEffects.None : DragDropEffects.Move;
        if (request is null)
        {
            HideIndicator(target);
        }
        else
        {
            ShowIndicator(target, request.Placement);
        }

        AutoScroll(target, e);
        e.Handled = true;
    }

    private static void OnTargetDragLeave(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            return;
        }

        // DragLeave also bubbles up when the mouse just moves between the target's own children.
        Point p = e.GetPosition(target);
        if (p.X < 0 || p.Y < 0 || p.X > target.ActualWidth || p.Y > target.ActualHeight)
        {
            HideIndicator(target);
        }
    }

    private static void OnTargetDrop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            return;
        }

        DropRequest? request = ResolveRequest(target, e);
        HideIndicator(null);
        if (request is not null)
        {
            GetDropCommand(target)?.Execute(request);
            e.Effects = DragDropEffects.Move;
        }

        e.Handled = true;
    }

    private static DropRequest? ResolveRequest(FrameworkElement target, DragEventArgs e)
    {
        if (GetDropCommand(target) is not { } command || !e.Data.GetDataPresent(PayloadFormat) || e.Data.GetData(PayloadFormat) is not { } payload)
        {
            return null;
        }

        object? targetObject = GetDropTarget(target) ?? target.DataContext;
        Point position = e.GetPosition(target);
        bool horizontal = GetOrientation(target) == Orientation.Horizontal;
        foreach (DropPlacement placement in CandidatePlacements(
                     GetDropMode(target),
                     horizontal ? position.X : position.Y,
                     horizontal ? target.ActualWidth : target.ActualHeight))
        {
            var request = new DropRequest(payload, targetObject, placement);
            if (command.CanExecute(request))
            {
                return request;
            }
        }

        return null;
    }

    private static void ShowIndicator(FrameworkElement target, DropPlacement placement)
    {
        if (_indicator is not null && ReferenceEquals(_indicator.AdornedElement, target) && _indicator.Placement == placement)
        {
            return;
        }

        HideIndicator(null);
        if (AdornerLayer.GetAdornerLayer(target) is { } layer)
        {
            _indicator = new DropIndicatorAdorner(target, placement, GetOrientation(target) == Orientation.Horizontal);
            layer.Add(_indicator);
        }
    }

    private static void HideIndicator(FrameworkElement? onlyFor)
    {
        if (_indicator is null || (onlyFor is not null && !ReferenceEquals(_indicator.AdornedElement, onlyFor)))
        {
            return;
        }

        AdornerLayer.GetAdornerLayer(_indicator.AdornedElement)?.Remove(_indicator);
        _indicator = null;
    }

    private static void AutoScroll(FrameworkElement target, DragEventArgs e)
    {
        if (VisualTreeQueries.FindAncestor<ScrollViewer>(target) is not { } viewer)
        {
            return;
        }

        if (GetOrientation(target) == Orientation.Horizontal)
        {
            double x = e.GetPosition(viewer).X;
            if (x < AutoScrollMargin)
            {
                viewer.LineLeft();
            }
            else if (x > viewer.ActualWidth - AutoScrollMargin)
            {
                viewer.LineRight();
            }

            return;
        }

        double y = e.GetPosition(viewer).Y;
        if (y < AutoScrollMargin)
        {
            viewer.LineUp();
        }
        else if (y > viewer.ActualHeight - AutoScrollMargin)
        {
            viewer.LineDown();
        }
    }

    /// <summary>A line between rows or tabs (Before / After) or an outline around the target (Into), in the theme accent colour.</summary>
    private sealed class DropIndicatorAdorner : Adorner
    {
        private readonly bool _horizontal;

        public DropIndicatorAdorner(UIElement adornedElement, DropPlacement placement, bool horizontal)
            : base(adornedElement)
        {
            Placement = placement;
            _horizontal = horizontal;
            IsHitTestVisible = false;
        }

        public DropPlacement Placement { get; }

        protected override void OnRender(DrawingContext drawingContext)
        {
            Brush accent = (AdornedElement as FrameworkElement)?.TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
            Size size = AdornedElement.RenderSize;
            if (Placement == DropPlacement.Into)
            {
                Brush fill = accent.Clone();
                fill.Opacity = 0.14;
                fill.Freeze();
                var outline = new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2));
                drawingContext.DrawRoundedRectangle(fill, new Pen(accent, 1.6), outline, 7, 7);
                return;
            }

            var pen = new Pen(accent, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_horizontal)
            {
                double x = Placement == DropPlacement.Before ? 0 : size.Width;
                drawingContext.DrawEllipse(null, new Pen(accent, 1.8), new Point(x, 5), 3.2, 3.2);
                drawingContext.DrawLine(pen, new Point(x, 8.5), new Point(x, Math.Max(9, size.Height - 3)));
                return;
            }

            double y = Placement == DropPlacement.Before ? 0 : size.Height;
            drawingContext.DrawEllipse(null, new Pen(accent, 1.8), new Point(5, y), 3.2, 3.2);
            drawingContext.DrawLine(pen, new Point(8.5, y), new Point(Math.Max(9, size.Width - 3), y));
        }
    }
}
