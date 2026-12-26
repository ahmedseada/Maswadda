using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>
/// A pad that somebody else shares. Without control the board inside gets no mouse, no keys and no drops, so no card in it
/// can be used or changed. With control it is the normal board, without files, AI and everything that belongs to the owner.
/// </summary>
public partial class SharedPadWindow : Window
{
    private readonly SharedPadViewModel _viewModel;
    private readonly CardTyping _typing;
    private Point? _dragFrom;
    private bool _mayClose;
    private bool _isSaving;

    public SharedPadWindow(SharedPadViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        Canvas.UseBackgrounds(viewModel.Backgrounds);
        DataContext = viewModel;
        _typing = new CardTyping(Canvas, viewModel.TypeIn, FocusPad);
        viewModel.LeaveCards += _typing.Leave;
        Loaded += (_, _) => Stage.Focus();
        Closed += async (_, _) => await _viewModel.DisposeAsync();
    }

    /// <summary>The guest wants to try the link again.</summary>
    public event EventHandler? JoinAgain;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _mayClose)
        {
            return;
        }

        e.Cancel = true;
        if (_isSaving)
        {
            return;
        }

        _isSaving = true;
        bool isSaved = await _viewModel.SaveBeforeLeavingAsync();

        // The second try closes in any case.
        (_isSaving, _mayClose) = (false, true);
        if (isSaved)
        {
            Close();
        }
    }

    /// <summary>Out of a card's editor, to where the keys of the pad work.</summary>
    private void FocusPad()
    {
        if (!_viewModel.MayEdit || !Canvas.Focus())
        {
            Stage.Focus();
        }
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (ElementDefinition kind in SharedPadViewModel.Addable)
        {
            var item = new MenuItem { Header = kind.DisplayName };
            item.Click += async (_, _) => await _viewModel.AddAsync(kind.Type);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Pictures and files cannot be added as a guest", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void OnLeave(object sender, RoutedEventArgs e) => Close();

    private void OnJoinAgain(object sender, RoutedEventArgs e)
    {
        JoinAgain?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void OnStageDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.MayEdit || (e.OriginalSource is DependencyObject source && FindButton(source)))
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
        if (_viewModel.MayEdit)
        {
            return;
        }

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
        if (_viewModel.MayEdit)
        {
            return;
        }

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
        if (_viewModel.MayEdit)
        {
            e.Handled = OnEditKey(e);
            return;
        }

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

    /// <summary>The keys of the app's own board, as far as a guest may use them.</summary>
    private bool OnEditKey(KeyEventArgs e)
    {
        BoardViewModel board = _viewModel.Board;
        bool isTyping = Behaviors.VisualTreeQueries.IsTextInput(Keyboard.FocusedElement);
        if (e.Key == Key.Escape)
        {
            if (Variables.VariableOffer.Dismiss() || Elements.ChatInputBox.CloseList())
            {
                return true;
            }

            if (isTyping)
            {
                FocusPad();
                _ = board.CommitAllEditsAsync();
            }
            else
            {
                board.CancelConnectMode();
                board.ClearSelection();
            }

            return true;
        }

        if (isTyping)
        {
            return false;
        }

        ICommand? command = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.Z) => board.UndoCommand,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => board.RedoCommand,
            (ModifierKeys.None, Key.Delete) => board.DeleteSelectedCommand,
            (ModifierKeys.Control, Key.D) => board.DuplicateSelectedCommand,
            (ModifierKeys.Control, Key.A) => board.SelectAllCommand,
            (ModifierKeys.None, Key.F2) => board.RenamePrimaryCommand,
            (ModifierKeys.None, Key.Home) => board.FitToContentCommand,
            _ => null
        };
        if (command is not null)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            return true;
        }

        if ((Keyboard.Modifiers, e.Key) == (ModifierKeys.Control, Key.N))
        {
            _ = _viewModel.AddAsync(Domain.Enums.CanvasItemType.Text);
            return true;
        }

        return false;
    }

    private void OnStageText(object sender, TextCompositionEventArgs e) => e.Handled = !_viewModel.MayEdit;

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
