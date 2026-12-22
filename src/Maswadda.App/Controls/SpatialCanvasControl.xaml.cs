using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Controls;

/// <summary>
/// Interactive infinite spatial canvas supporting cursor-anchored wheel zoom, middle/Space+left pan,
/// marquee multi-selection, lockstep multi-item drag, corner resize, Explorer drop, and floating contextual tools.
/// </summary>
public partial class SpatialCanvasControl : UserControl
{
    private BoardViewModel? _board;
    private bool _isPanning;
    private bool _isSpaceHeld;
    private Point _panLastScreen;

    private bool _isMarqueeSelecting;
    private Point _marqueeStartScreen;

    private bool _isDraggingItems;
    private bool _dragMovedBeyondThreshold;
    private Point _dragStartWorld;
    private List<(CanvasItemViewModel Item, double StartX, double StartY)> _dragTargets = [];
    private FrameworkElement? _dragCaptureElement;

    public SpatialCanvasControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => UpdateTransformAndOverlay();
    }

    private BoardViewModel? Board => _board;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_board is not null)
        {
            _board.ViewportChanged -= OnBoardViewportChanged;
            _board.PropertyChanged -= OnBoardPropertyChanged;
            if (_board.PrimarySelectedItem is not null)
            {
                _board.PrimarySelectedItem.PropertyChanged -= OnPrimaryItemPropertyChanged;
            }
        }

        _board = e.NewValue as BoardViewModel;

        if (_board is not null)
        {
            _board.ViewportChanged += OnBoardViewportChanged;
            _board.PropertyChanged += OnBoardPropertyChanged;
            _board.UpdateViewportSize(ActualWidth, ActualHeight);
            UpdateTransformAndOverlay();
        }
    }

    private void OnBoardViewportChanged(object? sender, EventArgs e) =>
        UpdateTransformAndOverlay();

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.PrimarySelectedItem))
        {
            UpdateContextualBarPosition();
        }
    }

    private void OnPrimaryItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasItemViewModel.X)
            or nameof(CanvasItemViewModel.Y)
            or nameof(CanvasItemViewModel.Width)
            or nameof(CanvasItemViewModel.Height))
        {
            UpdateContextualBarPosition();
        }
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _board?.UpdateViewportSize(e.NewSize.Width, e.NewSize.Height);
        UpdateContextualBarPosition();
    }

    private void UpdateTransformAndOverlay()
    {
        if (_board is null)
        {
            return;
        }

        double zoom = _board.Zoom;
        double panX = _board.PanX;
        double panY = _board.PanY;

        ViewportTransform.Matrix = new Matrix(zoom, 0, 0, zoom, panX, panY);

        double patternSize = Math.Max(90.0, 180.0 * zoom);
        double offsetX = panX % patternSize;
        double offsetY = panY % patternSize;
        FeaturePatternBrush.Viewport = new Rect(offsetX, offsetY, patternSize, patternSize);

        UpdateContextualBarPosition();
    }

    private void OnContextualBarSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateContextualBarPosition();

    private void UpdateContextualBarPosition()
    {
        CanvasItemViewModel? item = _board?.PrimarySelectedItem;
        if (item is null || _board is null || item.IsEditing || item.IsRenamingTitle)
        {
            ContextualBar.Visibility = Visibility.Collapsed;
            return;
        }

        item.PropertyChanged -= OnPrimaryItemPropertyChanged;
        item.PropertyChanged += OnPrimaryItemPropertyChanged;

        ContextualBar.Visibility = Visibility.Visible;

        double barWidth = ContextualBar.ActualWidth > 0 ? ContextualBar.ActualWidth : 460;
        double barHeight = ContextualBar.ActualHeight > 0 ? ContextualBar.ActualHeight : 36;

        Point topLeft = WorldToScreen(new Point(item.X, item.Y));
        double targetX = topLeft.X;
        double targetY = topLeft.Y - barHeight - 10;

        if (targetY < 8)
        {
            Point bottomLeft = WorldToScreen(new Point(item.X, item.Y + item.Height));
            targetY = bottomLeft.Y + 10;
        }

        double maxX = Math.Max(8, ActualWidth - barWidth - 8);
        double maxY = Math.Max(8, ActualHeight - barHeight - 8);

        Canvas.SetLeft(ContextualBar, Math.Clamp(targetX, 8, maxX));
        Canvas.SetTop(ContextualBar, Math.Clamp(targetY, 8, maxY));
    }

    private Point ScreenToWorld(Point screenPoint)
    {
        if (_board is null)
        {
            return screenPoint;
        }

        double zoom = Math.Max(ViewportState.MinZoom, _board.Zoom);
        return new Point(
            (screenPoint.X - _board.PanX) / zoom,
            (screenPoint.Y - _board.PanY) / zoom);
    }

    private Point WorldToScreen(Point worldPoint)
    {
        if (_board is null)
        {
            return worldPoint;
        }

        return new Point(
            (worldPoint.X * _board.Zoom) + _board.PanX,
            (worldPoint.Y * _board.Zoom) + _board.PanY);
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        double step = 1.0 + _board.ActiveZoomStep;
        double factor = e.Delta > 0 ? step : (1.0 / step);
        Point cursor = e.GetPosition(this);
        _board.ZoomAroundScreenPoint(_board.Zoom * factor, cursor);
        e.Handled = true;
    }

    private async void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        if (IsInteractiveChild(e.OriginalSource as DependencyObject, stopAt: this))
        {
            return;
        }

        Focus();

        if (e.ChangedButton == MouseButton.Middle ||
            (e.ChangedButton == MouseButton.Left && _isSpaceHeld))
        {
            _isPanning = true;
            _panLastScreen = e.GetPosition(this);
            Cursor = Cursors.Hand;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            Point world = ScreenToWorld(e.GetPosition(this));
            try
            {
                await _board.CreateTextNoteAtAsync(world.X - 110, world.Y - 44, enterEditMode: true, isMinimal: true);
            }
            catch
            {
                // Defensive UI guard: BoardViewModel logs & reports faults.
            }

            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            // Background left-drag starts marquee selection.
            if (Keyboard.Modifiers != ModifierKeys.Control && Keyboard.Modifiers != ModifierKeys.Shift)
            {
                _board.ClearSelection();
            }

            _isMarqueeSelecting = true;
            _marqueeStartScreen = e.GetPosition(this);
            Canvas.SetLeft(MarqueeBorder, _marqueeStartScreen.X);
            Canvas.SetTop(MarqueeBorder, _marqueeStartScreen.Y);
            MarqueeBorder.Width = 0;
            MarqueeBorder.Height = 0;
            MarqueeBorder.Visibility = Visibility.Visible;
            CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        Point current = e.GetPosition(this);

        if (_isPanning)
        {
            double dx = current.X - _panLastScreen.X;
            double dy = current.Y - _panLastScreen.Y;
            _panLastScreen = current;
            _board.ApplyViewport(_board.PanX + dx, _board.PanY + dy, _board.Zoom, persist: false);
            return;
        }

        if (_isMarqueeSelecting)
        {
            double left = Math.Min(_marqueeStartScreen.X, current.X);
            double top = Math.Min(_marqueeStartScreen.Y, current.Y);
            double width = Math.Abs(current.X - _marqueeStartScreen.X);
            double height = Math.Abs(current.Y - _marqueeStartScreen.Y);

            Canvas.SetLeft(MarqueeBorder, left);
            Canvas.SetTop(MarqueeBorder, top);
            MarqueeBorder.Width = width;
            MarqueeBorder.Height = height;
        }
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            Cursor = _isSpaceHeld ? Cursors.Hand : Cursors.Arrow;
            ReleaseMouseCapture();
            _board.ApplyViewport(_board.PanX, _board.PanY, _board.Zoom, persist: true);
            e.Handled = true;
            return;
        }

        if (_isMarqueeSelecting)
        {
            _isMarqueeSelecting = false;
            MarqueeBorder.Visibility = Visibility.Collapsed;
            ReleaseMouseCapture();

            Point endScreen = e.GetPosition(this);
            if (Math.Abs(endScreen.X - _marqueeStartScreen.X) > 4 ||
                Math.Abs(endScreen.Y - _marqueeStartScreen.Y) > 4)
            {
                Point p1 = ScreenToWorld(_marqueeStartScreen);
                Point p2 = ScreenToWorld(endScreen);
                CanvasRect marquee = CanvasRect.FromPoints(p1.X, p1.Y, p2.X, p2.Y);
                bool additive = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                _board.SelectItemsInMarquee(marquee, additive);
            }

            e.Handled = true;
        }
    }

    private void OnCanvasKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBoxBase)
        {
            _isSpaceHeld = true;
            if (!_isPanning)
            {
                Cursor = Cursors.Hand;
            }
        }
    }

    private void OnCanvasKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            _isSpaceHeld = false;
            if (!_isPanning)
            {
                Cursor = Cursors.Arrow;
            }
        }
    }

    private void OnCardMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement cardElement || cardElement.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        if (!item.IsSelected)
        {
            _board.SelectItem(item, additive: false);
        }
    }

    private void ExecuteBoardCommandForContext(object sender, Func<BoardViewModel, ICommand> commandSelector)
    {
        if (_board is null)
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item && !item.IsSelected)
        {
            _board.SelectItem(item, additive: false);
        }

        ICommand cmd = commandSelector(_board);
        if (cmd.CanExecute(null))
        {
            cmd.Execute(null);
        }
    }

    private void OnContextPreviewClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.PreviewPrimaryCommand);

    private void OnContextEditClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.EditPrimaryCommand);

    private void OnContextRenameClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.RenamePrimaryCommand);

    private void OnContextAlignLeftClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardParameterCommandForContext(sender, b => b.SetPrimaryAlignmentCommand, "Left");

    private void OnContextAlignCenterClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardParameterCommandForContext(sender, b => b.SetPrimaryAlignmentCommand, "Center");

    private void OnContextAlignRightClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardParameterCommandForContext(sender, b => b.SetPrimaryAlignmentCommand, "Right");

    private void OnContextAlignJustifyClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardParameterCommandForContext(sender, b => b.SetPrimaryAlignmentCommand, "Justify");

    private void OnContextToggleBoldClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TogglePrimaryBoldCommand);

    private void OnContextToggleItalicClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TogglePrimaryItalicCommand);

    private void OnContextFontFamilyClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryFontFamilyCommand);

    private void OnContextFontSizeClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryFontSizeCommand);

    private void OnContextTextColorClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryTextColorCommand);

    private void OnContextBgColorClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryBackgroundColorCommand);

    private void ExecuteBoardTagCommandForContext(object sender, Func<BoardViewModel, ICommand> commandSelector)
    {
        if (sender is FrameworkElement fe)
        {
            ExecuteBoardParameterCommandForContext(sender, commandSelector, fe.Tag as string ?? string.Empty);
        }
    }

    private void ExecuteBoardParameterCommandForContext(object sender, Func<BoardViewModel, ICommand> commandSelector, object parameter)
    {
        if (_board is null)
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item && !item.IsSelected)
        {
            _board.SelectItem(item, additive: false);
        }

        ICommand cmd = commandSelector(_board);
        if (cmd.CanExecute(parameter))
        {
            cmd.Execute(parameter);
        }
    }

    private void OnContextOpenExternalClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.OpenPrimaryExternalCommand);

    private void OnContextRevealClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.RevealPrimaryCommand);

    private void OnContextEmbedClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.EmbedPrimaryCommand);

    private void OnContextConnectClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.StartConnectFromPrimaryCommand);

    private void OnContextToggleMinimalClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TogglePrimaryMinimalCommand);

    private void OnContextBringToFrontClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.BringPrimaryToFrontCommand);

    private void OnContextSendToBackClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SendPrimaryToBackCommand);

    private void OnContextTranscribeClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TranscribePrimaryAudioCommand);

    private void OnContextOcrClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.OcrPrimaryItemCommand);

    private void OnContextBulletsClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SuggestBulletsForPrimaryCommand);

    private void OnContextSummarizeClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SummarizePrimaryTextCommand);

    private void OnContextFimClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.FimCompletePrimaryCommand);

    private void OnContextDeleteClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.DeleteSelectedCommand);

    private async void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement cardElement || cardElement.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        if (_isSpaceHeld)
        {
            return;
        }

        if (IsInteractiveChild(e.OriginalSource as DependencyObject, stopAt: cardElement))
        {
            return;
        }

        e.Handled = true;
        Focus();

        try
        {
            if (_board.IsConnectMode)
            {
                await _board.HandleConnectClickAsync(item);
                return;
            }

            if (e.ClickCount == 2)
            {
                _board.SelectItem(item, additive: false);
                if (item.IsTextCard || item.CanEditCaption)
                {
                    item.IsEditing = true;
                    UpdateContextualBarPosition();
                }

                if (!item.IsTextCard && item.CanPreviewInApp && _board.OpenPreviewOnDoubleClick)
                {
                    item.IsEditing = false;
                    _board.PreviewPrimaryCommand.Execute(null);
                }

                return;
            }

            bool ctrlHeld = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrlHeld)
            {
                _board.SelectItem(item, additive: true);
            }
            else if (!item.IsSelected)
            {
                _board.SelectItem(item, additive: false);
            }

            if (item.IsSelected)
            {
                BeginCardDrag(cardElement, item, e);
            }
        }
        catch
        {
            // Defensive UI guard: BoardViewModel logs and reports faults via NotificationCenter.
        }
    }

    private void BeginCardDrag(FrameworkElement cardElement, CanvasItemViewModel clickedItem, MouseButtonEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        _dragStartWorld = ScreenToWorld(e.GetPosition(this));
        _dragTargets = _board.GetSelectedItems()
            .Select(vm => (vm, vm.X, vm.Y))
            .ToList();

        if (_dragTargets.Count == 0)
        {
            _dragTargets.Add((clickedItem, clickedItem.X, clickedItem.Y));
        }

        _isDraggingItems = true;
        _dragMovedBeyondThreshold = false;
        _dragCaptureElement = cardElement;
        cardElement.CaptureMouse();
    }

    private void OnCardMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingItems || _board is null || _dragTargets.Count == 0)
        {
            return;
        }

        Point currentWorld = ScreenToWorld(e.GetPosition(this));
        double rawDx = currentWorld.X - _dragStartWorld.X;
        double rawDy = currentWorld.Y - _dragStartWorld.Y;

        if (!_dragMovedBeyondThreshold)
        {
            if (Math.Abs(rawDx) < 3.0 && Math.Abs(rawDy) < 3.0)
            {
                return;
            }

            _dragMovedBeyondThreshold = true;
        }

        (CanvasItemViewModel anchor, double anchorStartX, double anchorStartY) = _dragTargets[0];
        double snappedAnchorX = _board.SnapCoordinate(anchorStartX + rawDx);
        double snappedAnchorY = _board.SnapCoordinate(anchorStartY + rawDy);
        double effectiveDx = snappedAnchorX - anchorStartX;
        double effectiveDy = snappedAnchorY - anchorStartY;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((CanvasItemViewModel vm, double startX, double startY) in _dragTargets)
        {
            vm.UpdatePositionFromDrag(startX + effectiveDx, startY + effectiveDy, now);
        }

        UpdateContextualBarPosition();
    }

    private async void OnCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingItems || _board is null)
        {
            return;
        }

        _isDraggingItems = false;
        _dragCaptureElement?.ReleaseMouseCapture();
        _dragCaptureElement = null;

        List<CanvasItemViewModel> moved = _dragTargets.Select(t => t.Item).ToList();
        _dragTargets.Clear();

        if (_dragMovedBeyondThreshold && moved.Count > 0)
        {
            try
            {
                await _board.SaveMovedItemsAsync(moved);
            }
            catch
            {
                // Handled inside BoardViewModel.
            }
        }

        _dragMovedBeyondThreshold = false;
    }

    private void OnResizeThumbDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement thumb || thumb.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        double zoom = Math.Max(ViewportState.MinZoom, _board.Zoom);
        double deltaW = e.HorizontalChange / zoom;
        double deltaH = e.VerticalChange / zoom;

        double targetW = _board.IsGridSnapEnabled
            ? Math.Max(CanvasRect.MinWidth, _board.SnapCoordinate(item.Width + deltaW))
            : Math.Max(CanvasRect.MinWidth, item.Width + deltaW);
        double targetH = _board.IsGridSnapEnabled
            ? Math.Max(CanvasRect.MinHeight, _board.SnapCoordinate(item.Height + deltaH))
            : Math.Max(CanvasRect.MinHeight, item.Height + deltaH);

        item.UpdateSizeFromResize(targetW, targetH, DateTimeOffset.UtcNow);
        UpdateContextualBarPosition();
        e.Handled = true;
    }

    private async void OnResizeThumbDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement thumb || thumb.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        try
        {
            await _board.SaveResizedItemAsync(item);
        }
        catch
        {
            // Handled inside BoardViewModel.
        }
        finally
        {
            e.Handled = true;
        }
    }

    private void OnNoteBodyEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.CaretIndex = tb.Text?.Length ?? 0;
            });
        }
    }

    private async void OnCardTextLostFocus(object sender, RoutedEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement fe || fe.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        try
        {
            item.IsEditing = false;
            if (item.IsMinimal && string.IsNullOrWhiteSpace(item.TextContent))
            {
                await _board.DiscardEmptyMinimalNoteAsync(item);
            }
            else
            {
                await _board.SaveItemTextAsync(item);
            }

            UpdateContextualBarPosition();
        }
        catch
        {
            // Handled inside BoardViewModel.
        }
    }

    private void OnCardHeaderTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            _board?.SelectItem(item, additive: false);
            item.IsRenamingTitle = true;
            e.Handled = true;
        }
    }

    private void OnCardTitleEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private async void OnCardTitleLostFocus(object sender, RoutedEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement fe || fe.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        try
        {
            item.IsRenamingTitle = false;
            await _board.SaveItemTitleAsync(item);
            UpdateContextualBarPosition();
        }
        catch
        {
            // Handled inside BoardViewModel.
        }
    }

    private async void OnCardTitleKeyDown(object sender, KeyEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement fe || fe.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        try
        {
            if (e.Key == Key.Enter)
            {
                item.IsRenamingTitle = false;
                await _board.SaveItemTitleAsync(item);
                UpdateContextualBarPosition();
                Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                item.Title = item.Model.Title;
                item.IsRenamingTitle = false;
                UpdateContextualBarPosition();
                Focus();
                e.Handled = true;
            }
        }
        catch
        {
            // Handled inside BoardViewModel.
        }
    }

    private void OnConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_board is null || sender is not FrameworkElement fe || fe.DataContext is not ConnectionViewModel conn)
        {
            return;
        }

        _board.ClearSelection();
        _board.SelectedConnection = conn;
        e.Handled = true;
    }

    private void OnConnectionMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            conn.IsHovered = true;
        }
    }

    private void OnConnectionMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            conn.IsHovered = false;
        }
    }

    private void OnCanvasDragOver(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }
        catch
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void OnCanvasDrop(object sender, DragEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                Point world = ScreenToWorld(e.GetPosition(this));
                await _board.ImportFilesAtAsync(files, world.X, world.Y, copyToVault: null);
            }
        }
        catch (Exception)
        {
            // Defensive guard; BoardViewModel surfaces any persistence faults via NotificationCenter.
        }
        finally
        {
            e.Handled = true;
        }
    }

    private static bool IsInteractiveChild(DependencyObject? source, DependencyObject stopAt)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is ButtonBase or TextBoxBase or Thumb)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
