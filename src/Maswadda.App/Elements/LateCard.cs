using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Controls;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>
/// Holds one card of the pad. Drawing a card takes about 15 ms, so a pad of hundreds would keep the window white for
/// seconds: the first cards are drawn at once and the others in turn, those on screen first, while the window answers. A
/// card that waits is an empty shape in its own place and size (after <see cref="Skeleton.Delay"/>). A card in a folded
/// panel is not drawn until the panel is unfolded; then it takes its turn, also when it was drawn before.
/// </summary>
public sealed class LateCard : Decorator
{
    /// <summary>Cards drawn at once when a pad opens. A new or pasted card never waits.</summary>
    public const int DrawnAtOnce = 12;

    private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(40);

    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        "Fill", typeof(Brush), typeof(LateCard), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    [ThreadStatic]
    private static Line? _line;

    private long _since = Stopwatch.GetTimestamp();
    private bool _isWaiting;

    public LateCard()
    {
        SetResourceReference(FillProperty, "SurfaceBrush");
        _isWaiting = !(_line ??= new Line(Dispatcher)).DrawNow();
        Loaded += (_, _) =>
        {
            if (IsPutAway)
            {
                PutAway();
            }
            else if (_isWaiting)
            {
                _line.Add(this);
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsPutAway)
            {
                PutAway();
            }
            else if (_isWaiting && IsVisible)
            {
                _since = Stopwatch.GetTimestamp();
                _line.Add(this);
            }
        };
        Unloaded += (_, _) => _line.Remove(this); // another pad was opened
    }

    /// <summary>The card is still an empty shape.</summary>
    public bool IsWaiting => _isWaiting;

    /// <summary>Draws every card that still waits, for a caller that needs the whole pad (the picture export).</summary>
    public static void DrawAll() => _line?.DrawAll();

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (_isWaiting && visualAdded is UIElement card)
        {
            card.Visibility = Visibility.Collapsed; // a collapsed control does not build its template
        }
    }

    protected override Size MeasureOverride(Size constraint) =>
        _isWaiting && DataContext is CanvasItemViewModel card ? new Size(card.Width, card.EffectiveHeight) : base.MeasureOverride(constraint);

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_isWaiting && Stopwatch.GetElapsedTime(_since) >= Skeleton.Delay)
        {
            drawingContext.DrawRoundedRectangle((Brush?)GetValue(FillProperty), null, new Rect(RenderSize), 10, 10);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private void Draw()
    {
        _isWaiting = false;
        Child?.ClearValue(VisibilityProperty);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private bool IsPutAway => DataContext is CanvasItemViewModel { IsHiddenInPanel: true };

    private void PutAway()
    {
        _line?.Remove(this);
        _isWaiting = true;
        if (Child is { } card)
        {
            card.Visibility = Visibility.Collapsed;
        }
    }

    private bool IsWanted => DataContext is CanvasItemViewModel { IsSelected: true } || IsOnScreen;

    private bool IsOnScreen =>
        PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root
        && TransformToAncestor(root).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(root.RenderSize));

    private sealed class Peer(LateCard owner) : FrameworkElementAutomationPeer(owner)
    {
        private LateCard Card => (LateCard)Owner;

        protected override string GetNameCore() =>
            Card.IsWaiting ? $"Loading {(Card.DataContext as CanvasItemViewModel)?.Title}".TrimEnd() : string.Empty;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override bool IsControlElementCore() => Card.IsWaiting;

        protected override bool IsContentElementCore() => Card.IsWaiting;
    }

    /// <summary>The waiting cards of one window thread.</summary>
    private sealed class Line(Dispatcher dispatcher)
    {
        private readonly List<LateCard> _waiting = [];
        private int _drawnNow;
        private bool _isRunning;
        private bool _areShapesShown;

        public bool DrawNow()
        {
            if (_drawnNow == 0)
            {
                dispatcher.BeginInvoke(DispatcherPriority.Background, () => _drawnNow = 0);
            }

            return ++_drawnNow <= DrawnAtOnce;
        }

        public void Add(LateCard card)
        {
            if (_waiting.Contains(card))
            {
                return;
            }

            _waiting.Add(card);
            if (!_isRunning)
            {
                _isRunning = true;
                _areShapesShown = false;
                Next();
            }
        }

        public void Remove(LateCard card) => _waiting.Remove(card);

        public void DrawAll()
        {
            foreach (LateCard card in _waiting)
            {
                card.Draw();
            }

            _waiting.Clear();
        }

        // Behind input and painting, so that the window answers between two slices.
        private void Next() => dispatcher.BeginInvoke(DispatcherPriority.Background, DrawSome);

        private void DrawSome()
        {
            long start = Stopwatch.GetTimestamp();
            var order = new Queue<LateCard>(_waiting.OrderByDescending(c => c.IsWanted));
            while (Stopwatch.GetElapsedTime(start) < Slice && order.TryDequeue(out LateCard? card))
            {
                if (_waiting.Remove(card))
                {
                    card.Draw();
                    card.UpdateLayout(); // builds the card now, so that the slice counts its time
                }
            }

            if (_waiting.Count == 0)
            {
                _isRunning = false;
                return;
            }

            if (!_areShapesShown && Stopwatch.GetElapsedTime(_waiting[0]._since) >= Skeleton.Delay)
            {
                _areShapesShown = true;
                _waiting.ForEach(c => c.InvalidateVisual());
            }

            Next();
        }
    }
}
