using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>
/// ViewModel for a mind-map Bezier edge linking two <see cref="CanvasItemViewModel"/> cards.
/// Recomputes curve anchors live whenever either card moves or resizes.
/// </summary>
public sealed class ConnectionViewModel : ObservableObject, IDisposable
{
    private static readonly DoubleCollection DashedPattern = new([6.0, 4.0]);

    private Point _startPoint;
    private Point _endPoint;
    private Point _controlPoint1;
    private Point _controlPoint2;
    private Point _midPoint;
    private bool _isSelected;
    private bool _isHovered;
    private bool _isHidden;
    private int _disposed;

    static ConnectionViewModel()
    {
        DashedPattern.Freeze();
    }

    public ConnectionViewModel(
        CanvasConnection model,
        CanvasItemViewModel source,
        CanvasItemViewModel target)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));

        Source.PropertyChanged += OnEndpointPropertyChanged;
        Target.PropertyChanged += OnEndpointPropertyChanged;

        RecomputeGeometry();
    }

    public CanvasConnection Model { get; }
    public Guid Id => Model.Id;
    public CanvasItemViewModel Source { get; }
    public CanvasItemViewModel Target { get; }
    public string? Label => Model.Label;
    public ConnectionStyle Style => Model.Style;
    public DoubleCollection? StrokeDashArray => Style == ConnectionStyle.Dashed ? DashedPattern : null;

    public Point StartPoint
    {
        get => _startPoint;
        private set => SetProperty(ref _startPoint, value);
    }

    public Point EndPoint
    {
        get => _endPoint;
        private set => SetProperty(ref _endPoint, value);
    }

    public Point ControlPoint1
    {
        get => _controlPoint1;
        private set => SetProperty(ref _controlPoint1, value);
    }

    public Point ControlPoint2
    {
        get => _controlPoint2;
        private set => SetProperty(ref _controlPoint2, value);
    }

    public Point MidPoint
    {
        get => _midPoint;
        private set
        {
            if (SetProperty(ref _midPoint, value))
            {
                OnPropertyChanged(nameof(MidX));
                OnPropertyChanged(nameof(MidY));
            }
        }
    }

    public double MidX => _midPoint.X - 11.0;
    public double MidY => _midPoint.Y - 11.0;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Both ends are in the same folded panel.</summary>
    public bool IsHidden
    {
        get => _isHidden;
        private set => SetProperty(ref _isHidden, value);
    }

    public bool IsHovered
    {
        get => _isHovered;
        set => SetProperty(ref _isHovered, value);
    }

    private void OnEndpointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasItemViewModel.X)
            or nameof(CanvasItemViewModel.Y)
            or nameof(CanvasItemViewModel.Width)
            or nameof(CanvasItemViewModel.Height)
            or nameof(CanvasItemViewModel.EffectiveHeight)
            or nameof(CanvasItemViewModel.IsHiddenInPanel)
            or null)
        {
            RecomputeGeometry();
        }
    }

    public void RecomputeGeometry()
    {
        // A card in a folded panel is not there; its lines end at the panel.
        (CanvasItemViewModel source, CanvasItemViewModel target) = (Source.DrawnAs, Target.DrawnAs);
        IsHidden = source == target;
        if (IsHidden)
        {
            return;
        }

        double srcCenterX = source.X + (source.Width / 2.0);
        double srcCenterY = source.Y + (source.EffectiveHeight / 2.0);
        double tgtCenterX = target.X + (target.Width / 2.0);
        double tgtCenterY = target.Y + (target.EffectiveHeight / 2.0);

        double dx = tgtCenterX - srcCenterX;
        double dy = tgtCenterY - srcCenterY;

        Point start;
        Point end;
        Point c1;
        Point c2;

        if (Math.Abs(dx) >= Math.Abs(dy))
        {
            // Horizontal exit/entry anchors.
            bool goingRight = dx >= 0;
            start = new Point(goingRight ? source.X + source.Width : source.X, srcCenterY);
            end = new Point(goingRight ? target.X : target.X + target.Width, tgtCenterY);

            if (Style == ConnectionStyle.Straight)
            {
                c1 = start;
                c2 = end;
            }
            else
            {
                double offset = Math.Max(60.0, Math.Abs(end.X - start.X) * 0.45);
                double dir = goingRight ? 1.0 : -1.0;
                c1 = new Point(start.X + (dir * offset), start.Y);
                c2 = new Point(end.X - (dir * offset), end.Y);
            }
        }
        else
        {
            // Vertical exit/entry anchors.
            bool goingDown = dy >= 0;
            start = new Point(srcCenterX, goingDown ? source.Y + source.EffectiveHeight : source.Y);
            end = new Point(tgtCenterX, goingDown ? target.Y : target.Y + target.EffectiveHeight);

            if (Style == ConnectionStyle.Straight)
            {
                c1 = start;
                c2 = end;
            }
            else
            {
                double offset = Math.Max(60.0, Math.Abs(end.Y - start.Y) * 0.45);
                double dir = goingDown ? 1.0 : -1.0;
                c1 = new Point(start.X, start.Y + (dir * offset));
                c2 = new Point(end.X, end.Y - (dir * offset));
            }
        }

        StartPoint = start;
        EndPoint = end;
        ControlPoint1 = c1;
        ControlPoint2 = c2;

        // Evaluate cubic Bezier at t = 0.5 for delete badge / label placement.
        double midX = (0.125 * start.X) + (0.375 * c1.X) + (0.375 * c2.X) + (0.125 * end.X);
        double midY = (0.125 * start.Y) + (0.375 * c1.Y) + (0.375 * c2.Y) + (0.125 * end.Y);
        MidPoint = new Point(midX, midY);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Source.PropertyChanged -= OnEndpointPropertyChanged;
        Target.PropertyChanged -= OnEndpointPropertyChanged;
    }
}
