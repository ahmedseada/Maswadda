using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Behaviors;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Controls;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>A card whose body is a terminal. The session belongs to <see cref="TerminalCardSessions"/>.</summary>
public interface ITerminalCard : INotifyPropertyChanged
{
    Guid Id { get; }

    /// <summary>What the card shows; null before the user started it.</summary>
    TerminalSession? Session { get; }

    /// <summary>The empty terminal is a place to click that starts it. False when the card has a start of its own.</summary>
    bool HasStartPlace { get; }

    /// <summary>The columns and rows that the view has room for.</summary>
    (int Columns, int Rows) GridSize { get; set; }

    double TextSize { get; set; }

    /// <summary>True once after the user started it: the view then gives it the keyboard.</summary>
    bool TakeKeyboardWish();
}

/// <summary>
/// The body of a Terminal card and of an SSH card: the terminal of the panel (<see cref="TerminalSurface"/>), or a place to click that starts the shell.
/// A session has one size, so of several views of a card only the newest shows it.
/// </summary>
public partial class TerminalCardView : UserControl
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(200);

    [ThreadStatic]
    private static List<TerminalCardView>? _views;

    private readonly DispatcherTimer _look = new(DispatcherPriority.Background) { Interval = LookEvery };
    private ITerminalCard? _card;
    private IDisposable? _snapshot;

    public TerminalCardView()
    {
        InitializeComponent();
        AnsiTerminalControl view = Surface.View;
        view.WheelNeedsKeyboard = true;
        RenderOptions.SetEdgeMode(view, EdgeMode.Aliased); // no seams between coloured cells when the pad is zoomed
        view.SizeChanged += (_, _) => TellSize();
        _look.Tick += (_, _) => Look();
        Loaded += (_, _) => UpdateLifetime();
        Unloaded += (_, _) => UpdateLifetime();
        IsVisibleChanged += (_, _) => UpdateLifetime();
        DataContextChanged += (_, _) => UpdateLifetime();
    }

    /// <summary>The terminal, for tests.</summary>
    public TerminalSurface Terminal => Surface;

    private void UpdateLifetime()
    {
        ITerminalCard? wanted = IsLoaded && IsVisible ? DataContext as ITerminalCard : null;
        if (wanted == _card)
        {
            return;
        }

        List<TerminalCardView> views = _views ??= [];
        if (_card is { } before)
        {
            views.Remove(this);
            before.PropertyChanged -= OnCardChanged;
            KeepTextSize();
            _snapshot?.Dispose();
            _snapshot = null;
            _look.Stop();
            Surface.View.Attach(null);
            _card = null;
            NewestOf(before.Id)?.Show();
        }

        if (wanted is not null)
        {
            TerminalCardView? other = NewestOf(wanted.Id);
            _card = wanted;
            views.Add(this);
            wanted.PropertyChanged += OnCardChanged;
            _snapshot = CardSnapshotRegistry.Register(Surface, _ => Task.FromResult<ImageSource?>(Blank())); // what it shows is private
            other?.Show();
            Show();
        }
    }

    private static TerminalCardView? NewestOf(Guid card) => _views?.LastOrDefault(v => v._card?.Id == card);

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ITerminalCard.Session))
        {
            Show();
        }
    }

    private void Show()
    {
        if (_card is not { } card)
        {
            return;
        }

        TerminalSession? session = card.Session;
        bool isElsewhere = session is not null && NewestOf(card.Id) != this;
        Start.Visibility = session is null && card.HasStartPlace ? Visibility.Visible : Visibility.Collapsed;
        Elsewhere.Visibility = isElsewhere ? Visibility.Visible : Visibility.Collapsed;
        bool isHere = session is not null && !isElsewhere;
        Surface.Visibility = isHere ? Visibility.Visible : Visibility.Hidden;
        if (!isHere)
        {
            KeepTextSize();
            Surface.View.Attach(null);
            _look.Stop();
            return;
        }

        if (Surface.View.Session is null)
        {
            Surface.View.TerminalFontSize = card.TextSize;
        }

        Look();
        Surface.View.Attach(session);
        _look.Start();
        if (card.TakeKeyboardWish())
        {
            Surface.FocusTerminal();
        }
    }

    private void KeepTextSize()
    {
        if (_card is { } card && Surface.View.Session is not null)
        {
            card.TextSize = Surface.View.TerminalFontSize;
        }
    }

    private void TellSize()
    {
        if (_card is { } card && NewestOf(card.Id) == this && Surface.View.ComputeGridSize() is { } size)
        {
            card.GridSize = size;
        }
    }

    /// <summary>Output for a card outside the window, or in a minimized one, is kept and not drawn.</summary>
    private void Look()
    {
        bool isSeen = PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root && root is not Window { WindowState: WindowState.Minimized }
            && TransformToAncestor(root).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(root.RenderSize));
        Surface.View.IsSeen = isSeen || Surface.View.IsKeyboardFocused;
    }

    /// <summary>The panel's key gives the keyboard back to the pad.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Oem3 && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) == ModifierKeys.Control)
        {
            e.Handled = true;
            if (VisualTreeQueries.FindAncestor<SpatialCanvasControl>(this)?.Focus() != true)
            {
                Keyboard.ClearFocus(); // in the preview, or in a window of its own
            }
        }
        else if (e.Key == Key.Enter && e.IsRepeat && Start.IsKeyboardFocused)
        {
            e.Handled = true; // the Enter that added the card is still held
        }
    }

    private DrawingImage Blank()
    {
        var picture = new DrawingImage(new GeometryDrawing(TryFindResource("CanvasBackgroundBrush") as Brush ?? Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 100, 100))));
        picture.Freeze();
        return picture;
    }
}
