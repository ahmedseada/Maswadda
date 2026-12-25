using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>A pad that somebody else shares. The board inside gets no mouse, no keys and no drops, so no card in it can be used or changed.</summary>
public partial class SharedPadWindow : Window
{
    private readonly SharedPadViewModel _viewModel;
    private Point? _dragFrom;

    public SharedPadWindow(SharedPadViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Canvas.UseBackgrounds(viewModel.Backgrounds);
        DataContext = viewModel;
        Loaded += (_, _) => Stage.Focus();
        Closed += async (_, _) => await _viewModel.DisposeAsync();
    }

    /// <summary>The guest wants to try the link again.</summary>
    public event EventHandler? JoinAgain;

    private void OnLeave(object sender, RoutedEventArgs e) => Close();

    private void OnJoinAgain(object sender, RoutedEventArgs e)
    {
        JoinAgain?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void OnStageDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindButton(source))
        {
            return;
        }

        Stage.Focus();
        _dragFrom = e.GetPosition(Stage);
        Stage.CaptureMouse();
        Stage.Cursor = Cursors.SizeAll;
    }

    private void OnStageMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from)
        {
            return;
        }

        Point now = e.GetPosition(Stage);
        BoardViewModel board = _viewModel.Board;
        board.ApplyViewport(board.PanX + now.X - from.X, board.PanY + now.Y - from.Y, board.Zoom, persist: false);
        _dragFrom = now;
    }

    private void OnStageUp(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();

    private void OnStageLost(object sender, MouseEventArgs e)
    {
        _dragFrom = null;
        Stage.Cursor = null;
    }

    /// <summary>Over a card with more text than fits, the wheel scrolls it; everywhere else, and with Ctrl, it zooms.</summary>
    private void OnStageWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        Point at = e.GetPosition(Stage);
        if (Keyboard.Modifiers != ModifierKeys.Control && ScrollerAt(e.GetPosition(Canvas)) is { } scroller)
        {
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset - (e.Delta / 2.0));
            return;
        }

        BoardViewModel board = _viewModel.Board;
        board.ZoomAroundScreenPoint(board.Zoom * Math.Pow(1.15, e.Delta / 120.0), at);
    }

    private ScrollViewer? ScrollerAt(Point at)
    {
        for (DependencyObject? hit = VisualTreeHelper.HitTest(Canvas, at)?.VisualHit; hit is Visual && hit != Canvas; hit = VisualTreeHelper.GetParent(hit))
        {
            if (hit is ScrollViewer { ScrollableHeight: > 0 } scroller)
            {
                return scroller;
            }
        }

        return null;
    }

    private void OnStageMenu(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Point at = e.GetPosition(Canvas);
        BoardViewModel board = _viewModel.Board;
        if (!_viewModel.MayCopy || _viewModel.CardAt((at.X - board.PanX) / board.Zoom, (at.Y - board.PanY) / board.Zoom) is not { } card)
        {
            return;
        }

        var item = new MenuItem { Header = "Copy to my pad" };
        item.Click += async (_, _) => await _viewModel.CopyAsync([card]);
        new ContextMenu { Items = { item }, PlacementTarget = Stage, IsOpen = true }.Focus();
    }

    private void OnStageKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is Button || e.Key == Key.Tab || e.Key == Key.System)
        {
            return;
        }

        BoardViewModel board = _viewModel.Board;
        const double Step = 60;
        (double x, double y) = e.Key switch
        {
            Key.Left => (Step, 0d),
            Key.Right => (-Step, 0d),
            Key.Up => (0d, Step),
            Key.Down => (0d, -Step),
            _ => (0d, 0d)
        };
        if (x != 0 || y != 0)
        {
            board.ApplyViewport(board.PanX + x, board.PanY + y, board.Zoom, persist: false);
        }
        else if (e.Key == Key.Home)
        {
            board.FitToContent();
        }
        else if (e.Key is Key.Add or Key.OemPlus)
        {
            board.ZoomIn();
        }
        else if (e.Key is Key.Subtract or Key.OemMinus)
        {
            board.ZoomOut();
        }

        e.Handled = true;
    }

    private void OnStageText(object sender, TextCompositionEventArgs e) => e.Handled = true;

    private bool FindButton(DependencyObject source)
    {
        for (DependencyObject? at = source; at is not null && at != Stage; at = at is Visual ? VisualTreeHelper.GetParent(at) : null)
        {
            if (at is Button)
            {
                return true;
            }
        }

        return false;
    }
}
