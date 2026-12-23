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
    private bool _isRightPanCandidate;
    private bool _rightPanMoved;
    private Point _rightPanStart;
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
            _board.CanvasBackgroundChanged -= OnBoardBackgroundChanged;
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
            _board.CanvasBackgroundChanged += OnBoardBackgroundChanged;
            _board.PropertyChanged += OnBoardPropertyChanged;
            _board.UpdateViewportSize(ActualWidth, ActualHeight);
            UpdateBackgroundBrush();
            UpdateTransformAndOverlay();
        }
    }

    private void OnBoardViewportChanged(object? sender, EventArgs e) =>
        UpdateTransformAndOverlay();

    private void OnBoardBackgroundChanged(object? sender, EventArgs e) =>
        UpdateBackgroundBrush();

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.PrimarySelectedItem) or nameof(BoardViewModel.IsPanToolActive))
        {
            UpdateContextualBarPosition();
            if (!_isPanning)
            {
                Cursor = (_board?.IsPanToolActive == true || _isSpaceHeld) ? Cursors.Hand : Cursors.Arrow;
            }
        }
    }

    public Rect ComputeExportBounds()
    {
        if (_board is null || _board.Items.Count == 0)
        {
            return new Rect(0, 0, Math.Max(800, ActualWidth), Math.Max(600, ActualHeight));
        }

        double minX = _board.Items.Min(i => i.X);
        double minY = _board.Items.Min(i => i.Y);
        double maxX = _board.Items.Max(i => i.X + i.Width);
        double maxY = _board.Items.Max(i => i.Y + i.EffectiveHeight);
        const double pad = 64.0;
        return new Rect(minX - pad, minY - pad, Math.Max(200, (maxX - minX) + pad * 2), Math.Max(150, (maxY - minY) + pad * 2));
    }

    public Visual GetExportVisual() => WorldCanvas;

    public Matrix BeginWorldExportTransform()
    {
        Matrix old = ViewportTransform.Matrix;
        ViewportTransform.Matrix = Matrix.Identity;
        WorldCanvas.UpdateLayout();
        return old;
    }

    public void EndWorldExportTransform(Matrix previous)
    {
        ViewportTransform.Matrix = previous;
        UpdateTransformAndOverlay();
    }

    private void UpdateBackgroundBrush()
    {
        if (PatternBackdrop is null || FeaturePatternBrush is null)
        {
            return;
        }

        string style = _board?.CanvasBackgroundStyle ?? "Doodle";
        if (string.Equals(style, "Solid", StringComparison.OrdinalIgnoreCase))
        {
            PatternBackdrop.Visibility = Visibility.Collapsed;
            return;
        }

        PatternBackdrop.Visibility = Visibility.Visible;
        FeaturePatternBrush.Drawing = BuildPatternDrawing(style);
        UpdateTransformAndOverlay();
    }

    private Drawing BuildPatternDrawing(string style)
    {
        var strokeBrush = TryFindResource("CanvasGridDotBrush") as Brush ?? Brushes.Gray;
        if (string.Equals(style, "Dots", StringComparison.OrdinalIgnoreCase))
        {
            var pen = new Pen(strokeBrush, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var grp = new DrawingGroup();
            for (int x = 15; x < 180; x += 30)
            {
                for (int y = 15; y < 180; y += 30)
                {
                    grp.Children.Add(new GeometryDrawing(strokeBrush, null, new EllipseGeometry(new Point(x, y), 1.4, 1.4)));
                }
            }
            return grp;
        }

        if (string.Equals(style, "Grid", StringComparison.OrdinalIgnoreCase))
        {
            var pen = new Pen(strokeBrush, 0.8);
            var geom = new GeometryGroup();
            for (int i = 0; i < 180; i += 30)
            {
                geom.Children.Add(new LineGeometry(new Point(i, 0), new Point(i, 180)));
                geom.Children.Add(new LineGeometry(new Point(0, i), new Point(180, i)));
            }

            return new GeometryDrawing(null, pen, geom);
        }

        if (string.Equals(style, "GraphPaper", StringComparison.OrdinalIgnoreCase))
        {
            var thinPen = new Pen(strokeBrush, 0.5);
            var majorPen = new Pen(strokeBrush, 1.3);
            var minorGeom = new GeometryGroup();
            for (int i = 0; i < 180; i += 18)
            {
                minorGeom.Children.Add(new LineGeometry(new Point(i, 0), new Point(i, 180)));
                minorGeom.Children.Add(new LineGeometry(new Point(0, i), new Point(180, i)));
            }

            var majorGeom = new GeometryGroup();
            majorGeom.Children.Add(new LineGeometry(new Point(0, 0), new Point(180, 0)));
            majorGeom.Children.Add(new LineGeometry(new Point(0, 0), new Point(0, 180)));

            var grp = new DrawingGroup();
            grp.Children.Add(new GeometryDrawing(null, thinPen, minorGeom));
            grp.Children.Add(new GeometryDrawing(null, majorPen, majorGeom));
            return grp;
        }

        // Default Doodle pattern
        return (TryFindResource("DefaultDoodleDrawing") as Drawing) ?? (_defaultDoodleDrawing ??= CreateDefaultDoodleDrawing(strokeBrush));
    }

    private Drawing? _defaultDoodleDrawing;

    private static DrawingGroup CreateDefaultDoodleDrawing(Brush strokeBrush)
    {
        var pen1 = new Pen(strokeBrush, 1.0);
        var pen2 = new Pen(strokeBrush, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var grp = new DrawingGroup();
        grp.Children.Add(new GeometryDrawing(null, pen1, Geometry.Parse("M 0,0 L 6,0 M 0,0 L 0,6 M 90,90 L 96,90 M 90,90 L 90,96")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 18,22 L 42,22 L 42,46 L 18,46 Z M 23,29 L 37,29 M 23,35 L 34,35 M 23,41 L 31,41")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 122,18 A 5,5 0 0 1 132,18 L 132,29 A 5,5 0 0 1 122,29 Z M 117,27 A 10,10 0 0 0 137,27 M 127,37 L 127,43 M 121,43 L 133,43")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 72,62 L 100,62 L 100,84 L 72,84 Z M 76,80 L 84,71 L 90,77 L 94,73 L 98,80 M 80,68 A 2,2 0 1 1 80,68.1")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 140,86 L 166,86 L 166,106 L 140,106 Z M 149,91 L 158,96 L 149,101 Z")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 28,118 A 4,4 0 1 1 28,118.1 M 52,106 A 4,4 0 1 1 52,106.1 M 52,130 A 4,4 0 1 1 52,130.1 M 31,116 L 48,108 M 31,120 L 48,128")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 116,130 L 132,130 L 138,136 L 138,158 L 116,158 Z M 132,130 L 132,136 L 138,136 M 121,143 L 133,143 M 121,149 L 130,149")));
        grp.Children.Add(new GeometryDrawing(null, pen2, Geometry.Parse("M 76,144 L 79,152 L 87,155 L 79,158 L 76,166 L 73,158 L 65,155 L 73,152 Z")));
        return grp;
    }

    private void OnPrimaryItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasItemViewModel.X)
            or nameof(CanvasItemViewModel.Y)
            or nameof(CanvasItemViewModel.Width)
            or nameof(CanvasItemViewModel.Height)
            or nameof(CanvasItemViewModel.EffectiveHeight)
            or nameof(CanvasItemViewModel.IsCollapsed))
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

        if (e.ChangedButton == MouseButton.Right)
        {
            _isRightPanCandidate = true;
            _rightPanMoved = false;
            _rightPanStart = e.GetPosition(this);
            _panLastScreen = _rightPanStart;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Middle)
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
            // Left-clicking empty canvas always deselects unless holding Ctrl/Shift, then starts marquee selection on drag.
            bool additive = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            if (!additive)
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

        if (_isRightPanCandidate)
        {
            if (!_rightPanMoved &&
                (Math.Abs(current.X - _rightPanStart.X) > 4 || Math.Abs(current.Y - _rightPanStart.Y) > 4))
            {
                _rightPanMoved = true;
                Cursor = Cursors.Hand;
            }

            if (_rightPanMoved)
            {
                double dx = current.X - _panLastScreen.X;
                double dy = current.Y - _panLastScreen.Y;
                _panLastScreen = current;
                _board.ApplyViewport(_board.PanX + dx, _board.PanY + dy, _board.Zoom, persist: false);
            }
            else
            {
                _panLastScreen = current;
            }

            return;
        }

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

        if (_isRightPanCandidate)
        {
            _isRightPanCandidate = false;
            ReleaseMouseCapture();
            Cursor = (_board.IsPanToolActive || _isSpaceHeld) ? Cursors.Hand : Cursors.Arrow;
            if (_rightPanMoved)
            {
                _board.ApplyViewport(_board.PanX, _board.PanY, _board.Zoom, persist: true);
                e.Handled = true;
            }

            _rightPanMoved = false;
            return;
        }

        if (_isPanning)
        {
            _isPanning = false;
            Cursor = (_board.IsPanToolActive || _isSpaceHeld) ? Cursors.Hand : Cursors.Arrow;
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
        if (e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _board is not null)
        {
            if (_board.FimCompletePrimaryCommand.CanExecute(null))
            {
                _board.FimCompletePrimaryCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBoxBase)
        {
            _isSpaceHeld = true;
            if (!_isPanning)
            {
                Cursor = Cursors.Hand;
            }
        }
    }

    private async void OnCardEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_board is null || sender is not TextBox tb || tb.DataContext is not CanvasItemViewModel item)
        {
            return;
        }

        if (e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            string text = tb.Text ?? string.Empty;
            int caret = Math.Clamp(tb.CaretIndex, 0, text.Length);
            string prefix = text[..caret];
            string suffix = text[caret..];
            await _board.CompleteFimAtCursorAsync(item, prefix, suffix);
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

    // WAVE2-MERGE (agent H): B1 turns these two into action descriptors (popover "React with a GIF", Image AI actions).
    private void OnContextReactWithGifClick(object sender, RoutedEventArgs e) =>
        ExecuteGiphyCommandForContext(sender, launcher => launcher.ReactWithGifCommand);

    private void OnContextMakeStickerClick(object sender, RoutedEventArgs e) =>
        ExecuteGiphyCommandForContext(sender, launcher => launcher.MakeStickerFromImageCommand);

    private void ExecuteGiphyCommandForContext(object sender, Func<Giphy.GiphyPickerLauncher, ICommand> commandSelector)
    {
        if (sender is not FrameworkElement { DataContext: CanvasItemViewModel item } ||
            Window.GetWindow(this)?.DataContext is not MainViewModel { GiphyPicker: { } launcher })
        {
            return;
        }

        if (!item.IsSelected)
        {
            _board?.SelectItem(item, additive: false);
        }

        ICommand cmd = commandSelector(launcher);
        if (cmd.CanExecute(item))
        {
            cmd.Execute(item);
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

    private void OnContextBorderColorClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryBorderColorCommand);

    private void OnContextToggleFoldClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TogglePrimaryFoldCommand);

    private void OnContextToggleTaskClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.TogglePrimaryTaskCommand);

    private void OnContextBulletMarkerClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryBulletMarkerCommand);

    private void OnContextLineNumbersOverrideClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.SetPrimaryCodeLineNumbersOverrideCommand);

    private void ExecuteBoardTagCommandForContext(object sender, Func<BoardViewModel, ICommand> commandSelector)
    {
        if (sender is FrameworkElement fe)
        {
            ExecuteBoardParameterCommandForContext(sender, commandSelector, fe.Tag as string ?? string.Empty);
        }
    }

    private void OnCardFoldClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            _board.ToggleItemFoldCommand.Execute(item);
            e.Handled = true;
        }
    }

    private void OnCardTaskCheckClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            _board.ToggleItemTaskDoneCommand.Execute(item);
            e.Handled = true;
        }
    }

    private async void OnCodeLanguageLostFocus(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            _board.SelectItem(item, additive: false);
            await ((AsyncRelayCommand<string>)_board.SetPrimaryCodeLanguageCommand).ExecuteAsync(item.CodeLanguage);
        }
    }

    private async void OnAddStructuredRowClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            item.AddStructuredRow(item.IsTaskListCard ? "New task" : "New item");
            await _board.SaveItemTextAsync(item);
        }
    }

    private async void OnRemoveStructuredRowClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is StructuredListRowViewModel row)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.RemoveStructuredRow(row);
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private async void OnStructuredRowTextLostFocus(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.CommitBulletRows();
                owner.CommitTaskListRows();
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private async void OnTaskListRowCheckClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.CommitTaskListRows();
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private void OnTreeExpandClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is TreeNodeRowViewModel node)
        {
            FindParentCardVm(fe)?.ToggleTreeNodeExpand(node);
            e.Handled = true;
        }
    }

    private async void OnAddTreeRootClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            item.AddTreeNode(null, "New Node");
            await _board.SaveItemTextAsync(item);
        }
    }

    private async void OnAddTreeChildClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is TreeNodeRowViewModel node)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.AddTreeNode(node, "Sub-node");
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private async void OnRemoveTreeNodeClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is TreeNodeRowViewModel node)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.RemoveTreeNode(node);
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private async void OnTreeNodeLostFocus(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe)
        {
            CanvasItemViewModel? owner = FindParentCardVm(fe);
            if (owner is not null)
            {
                owner.CommitTreeRows();
                await _board.SaveItemTextAsync(owner);
            }
        }
    }

    private void OnCardOpenExternalShortcutClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.OpenPrimaryExternalCommand);

    private void OnCardRevealShortcutClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.RevealPrimaryCommand);

    /// <summary>Folder shortcut card: opens an integrated-terminal tab in the folder (handled by the main window).</summary>
    private void OnOpenFolderInTerminalClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CanvasItemViewModel item })
        {
            Terminal.TerminalCommands.OpenFolder.Execute(item.ResolvedFilePath ?? item.TextContent, this);
            e.Handled = true;
        }
    }

    private void OnCardOpenPortalClick(object sender, RoutedEventArgs e)
    {
        if (_board is not null && sender is FrameworkElement fe && fe.DataContext is CanvasItemViewModel item)
        {
            _board.OpenPortalCommand.Execute(item);
        }
    }

    private void OnCardPreviewWebClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.PreviewPrimaryCommand);

    private static CanvasItemViewModel? FindParentCardVm(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.DataContext is CanvasItemViewModel cardVm)
            {
                return cardVm;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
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

    private void OnContextCleanAudioClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.CleanPrimaryAudioCommand);

    private void OnContextExportMp3Click(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.ExportPrimaryAudioAsMp3Command);

    private void OnContextOcrClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.OcrPrimaryItemCommand);

    private void OnContextOptimizeImageClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.CompactPrimaryImageCommand);

    private void OnContextVerifyCodeClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.VerifyPrimaryCodeSyntaxCommand);

    private void OnCardVerifyCodeSyntaxClick(object sender, RoutedEventArgs e)
    {
        ExecuteBoardCommandForContext(sender, b => b.VerifyPrimaryCodeSyntaxCommand);
        e.Handled = true;
    }

    private void OnContextAutoClassifyClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.AutoClassifySelectedCommand);

    private void OnContextTranslateClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardParameterCommandForContext(sender, b => b.TranslatePrimaryCardCommand, "AutoFlip");

    private void OnContextAutoTitleClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.AutoTitlePrimaryCardCommand);

    private void OnContextRewritePresetClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardTagCommandForContext(sender, b => b.RewritePrimaryAsCommand);

    private void OnRewriteMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } btn)
        {
            menu.PlacementTarget = btn;
            menu.DataContext = _board;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    private void OnContextBulletsClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SuggestBulletsForPrimaryCommand);

    private void OnContextSummarizeClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SummarizePrimaryTextCommand);

    private void OnContextBranchConversationClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.BranchConversationFromPrimaryCommand);

    private void OnContextSpeakCardClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SynthesizeSpeechFromPrimaryCommand);

    private void OnContextBatchEnrichClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.BatchEnrichSelectedCommand);

    private void OnContextSplitSilenceClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SplitPrimaryAudioBySilenceCommand);

    private void OnContextRectifyImageClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.RectifyPrimaryImageCommand);

    private void OnContextIsolateInkClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.IsolatePrimaryInkCommand);

    private void OnContextSplitRegionsClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.SplitPrimaryImageRegionsCommand);

    private void OnContextCutoutSubjectClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.CutoutPrimarySubjectCommand);

    private void OnContextClassifyGridClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.ClassifyPrimaryImageGridCommand);

    private void OnContextApplyPaletteClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.ApplyPrimaryImagePaletteCommand);

    private void OnContextNormalizeScanClick(object sender, RoutedEventArgs e) =>
        ExecuteBoardCommandForContext(sender, b => b.NormalizePrimaryScanCommand);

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

        string direction = (thumb.Tag as string ?? "SE").ToUpperInvariant();
        double zoom = Math.Max(ViewportState.MinZoom, _board.Zoom);
        double dx = e.HorizontalChange / zoom;
        double dy = e.VerticalChange / zoom;

        double rightEdge = item.X + item.Width;
        double bottomEdge = item.Y + item.Height;
        double newX = item.X;
        double newY = item.Y;
        double newW = item.Width;
        double newH = item.Height;

        if (direction.Contains('W'))
        {
            double candidateX = _board.IsGridSnapEnabled ? _board.SnapCoordinate(item.X + dx) : item.X + dx;
            double clampedX = Math.Min(candidateX, rightEdge - CanvasRect.MinWidth);
            newX = clampedX;
            newW = rightEdge - clampedX;
        }
        else if (direction.Contains('E'))
        {
            double candidateW = item.Width + dx;
            newW = _board.IsGridSnapEnabled
                ? Math.Max(CanvasRect.MinWidth, _board.SnapCoordinate(candidateW))
                : Math.Max(CanvasRect.MinWidth, candidateW);
        }

        if (direction.Contains('N'))
        {
            double candidateY = _board.IsGridSnapEnabled ? _board.SnapCoordinate(item.Y + dy) : item.Y + dy;
            double clampedY = Math.Min(candidateY, bottomEdge - CanvasRect.MinHeight);
            newY = clampedY;
            newH = bottomEdge - clampedY;
        }
        else if (direction.Contains('S'))
        {
            double candidateH = item.Height + dy;
            newH = _board.IsGridSnapEnabled
                ? Math.Max(CanvasRect.MinHeight, _board.SnapCoordinate(candidateH))
                : Math.Max(CanvasRect.MinHeight, candidateH);
        }

        item.UpdateBoundsFromResize(newX, newY, newW, newH, DateTimeOffset.UtcNow);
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
