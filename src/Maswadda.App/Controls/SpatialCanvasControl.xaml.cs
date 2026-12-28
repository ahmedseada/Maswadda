using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using System.Windows.Media.Effects;
using Maswadda.App.CanvasLayer;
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
        if (e.PropertyName is nameof(BoardViewModel.PrimarySelectedItem))
        {
            UpdateContextualBarPosition();
        }
        else if (e.PropertyName is nameof(BoardViewModel.IsGridSnapEnabled) or nameof(BoardViewModel.ActiveGridSize))
        {
            UpdateBackgroundBrush();
        }
    }

    public Rect ComputeExportBounds()
    {
        List<CanvasItemViewModel> shown = _board is null ? [] : [.. _board.ShownItems];
        if (shown.Count == 0)
        {
            return new Rect(0, 0, Math.Max(800, ActualWidth), Math.Max(600, ActualHeight));
        }

        double minX = shown.Min(i => i.X);
        double minY = shown.Min(i => i.Y);
        double maxX = shown.Max(i => i.X + i.Width);
        double maxY = shown.Max(i => i.Y + i.EffectiveHeight);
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

    // ---------------------------------------------------------------------------------------------------------
    // Canvas layer: background image (optional), theme veil, pattern and snap grid. Shapes come from
    // CanvasBackgroundPresets, layout from BackgroundImageLayout, colours from the theme.
    // ---------------------------------------------------------------------------------------------------------

    private BackgroundImageStore _backgroundImages = BackgroundImageStore.Default;
    private CanvasBackgroundPreset? _patternPreset;
    private DrawingBrush? _patternMask;
    private double _patternTilePixels;
    private double _patternGridSize;
    private DrawingBrush? _snapGridMask;
    private double _snapGridTilePixels;
    private ImageBrush? _imageBrush;
    private string? _imageKey;
    private string? _imageBeingRead;

    /// <summary>Where background pictures come from; a shared pad of somebody else has its own place for them.</summary>
    internal void UseBackgrounds(BackgroundImageStore store) => _backgroundImages = store;

    private CanvasBackgroundSpec CurrentSpec => CanvasBackgroundSpec.Parse(_board?.CanvasBackgroundStyle);

    /// <summary>Rebuilds the pattern, image and snap-grid layers (after a background, grid size, snap or zoom change).</summary>
    private void UpdateBackgroundBrush()
    {
        _patternPreset = null;
        _patternMask = null;
        _snapGridMask = null;
        _imageKey = null;
        _imageBrush = null;
        UpdateCanvasLayer();
    }

    /// <summary>Keeps every layer aligned to the view; masks and brushes are rebuilt only when their size or source changes.</summary>
    private void UpdateCanvasLayer()
    {
        if (PatternBackdrop is null || SnapGridOverlay is null || BackgroundImageLayer is null || _board is null)
        {
            return;
        }

        double zoom = Math.Max(ViewportState.MinZoom, _board.Zoom);
        double gridSize = _board.ActiveGridSize;
        CanvasBackgroundSpec spec = CurrentSpec;

        UpdateImageLayer(spec, zoom);

        CanvasBackgroundPreset preset = CanvasBackgroundPresets.Resolve(spec.PatternId);
        if (preset.IsSolid || !spec.ShowsPattern)
        {
            PatternBackdrop.OpacityMask = null;
            PatternBackdrop.Visibility = Visibility.Collapsed;
            _patternPreset = null;
            _patternMask = null;
        }
        else
        {
            double tilePixels = CanvasBackgroundPresets.ScreenTilePixels(preset.WorldTileSize(gridSize), zoom);
            Rect viewport = CanvasBackgroundPresets.AnchoredViewport(_board.PanX, _board.PanY, tilePixels);
            if (_patternMask is null
                || !ReferenceEquals(_patternPreset, preset)
                || Math.Abs(_patternTilePixels - tilePixels) > 0.01
                || Math.Abs(_patternGridSize - gridSize) > 0.01)
            {
                _patternMask = preset.CreateMaskBrush(tilePixels, viewport, freeze: false);
                _patternPreset = preset;
                _patternTilePixels = tilePixels;
                _patternGridSize = gridSize;
                PatternBackdrop.OpacityMask = _patternMask;
            }
            else
            {
                _patternMask.Viewport = viewport;
            }

            PatternBackdrop.Visibility = Visibility.Visible;
        }

        if (_board.IsGridSnapEnabled)
        {
            double snapPixels = CanvasBackgroundPresets.ScreenTilePixels(gridSize, zoom);
            Rect snapViewport = CanvasBackgroundPresets.AnchoredViewport(_board.PanX, _board.PanY, snapPixels);
            if (_snapGridMask is null || Math.Abs(_snapGridTilePixels - snapPixels) > 0.01)
            {
                _snapGridMask = CanvasBackgroundPresets.CreateSnapGridMask(snapPixels, snapViewport, freeze: false);
                _snapGridTilePixels = snapPixels;
                SnapGridOverlay.OpacityMask = _snapGridMask;
            }
            else
            {
                _snapGridMask.Viewport = snapViewport;
            }

            SnapGridOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            SnapGridOverlay.Visibility = Visibility.Collapsed;
            SnapGridOverlay.OpacityMask = null;
            _snapGridMask = null;
        }
    }

    /// <summary>The background picture; null while it is read, and the layers are drawn again when it is there.</summary>
    private ImageSource? LoadedBackground(string key)
    {
        ImageSource? image = BackgroundImageStore.Loaded(key);
        if (image is null && _imageBeingRead != key)
        {
            _imageBeingRead = key;
            _ = ReadBackgroundAsync(_backgroundImages, key);
        }

        return image;
    }

    private async Task ReadBackgroundAsync(BackgroundImageStore store, string key)
    {
        ImageSource? image = await Task.Run(() => store.Load(key));
        if (_imageBeingRead != key)
        {
            return;
        }

        _imageBeingRead = null;
        if (image is not null)
        {
            UpdateCanvasLayer();
        }
    }

    private void UpdateImageLayer(CanvasBackgroundSpec spec, double zoom)
    {
        ImageSource? image = spec.HasImage ? LoadedBackground(spec.ImageKey!) : null;
        if (image is null)
        {
            BackgroundImageLayer.Visibility = Visibility.Collapsed;
            BackgroundImageLayer.Fill = null;
            BackgroundDimLayer.Visibility = Visibility.Collapsed;
            _imageBrush = null;
            _imageKey = null;
            return;
        }

        if (_imageBrush is null || !string.Equals(_imageKey, spec.ImageKey, StringComparison.Ordinal))
        {
            _imageBrush = new ImageBrush(image) { ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            _imageKey = spec.ImageKey;
            BackgroundImageLayer.Fill = _imageBrush;
        }

        var natural = new Size(image.Width, image.Height);
        Rect destination = spec.MovesWithCanvas
            ? BackgroundImageLayout.ComputeWorldAnchored(natural, spec.Fit, _board!.PanX, _board.PanY, zoom)
            : BackgroundImageLayout.Compute(new Rect(0, 0, ActualWidth, ActualHeight), natural, spec.Fit);
        if (destination.IsEmpty)
        {
            BackgroundImageLayer.Visibility = Visibility.Collapsed;
            return;
        }

        _imageBrush.TileMode = spec.Fit == BackgroundImageFit.Tile ? TileMode.Tile : TileMode.None;
        _imageBrush.Viewport = destination;
        BackgroundImageLayer.Opacity = spec.Opacity;
        BackgroundImageLayer.Effect = spec.Blur > 0.1 ? new BlurEffect { Radius = spec.Blur, KernelType = KernelType.Gaussian } : null;
        BackgroundImageLayer.Visibility = Visibility.Visible;
        BackgroundDimLayer.Opacity = spec.Dim;
        BackgroundDimLayer.Visibility = spec.Dim > 0.005 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Draws the canvas layer in world coordinates over <paramref name="worldRect"/> for the PNG export: the theme colour,
    /// then (when <paramref name="includeBackground"/>) the pad's image, veil, pattern and the snap grid when snapping is on.
    /// </summary>
    public void RenderCanvasLayer(DrawingContext dc, Rect worldRect, bool includeBackground = true)
    {
        ArgumentNullException.ThrowIfNull(dc);
        Brush themeBackground = Background ?? Brushes.White;
        dc.DrawRectangle(themeBackground, null, worldRect);
        if (_board is null || !includeBackground)
        {
            return;
        }

        CanvasBackgroundSpec spec = CurrentSpec;
        if (spec.HasImage && _backgroundImages.Load(spec.ImageKey) is { } image)
        {
            var natural = new Size(image.Width, image.Height);
            Rect destination = spec.MovesWithCanvas
                ? BackgroundImageLayout.ComputeWorldAnchored(natural, spec.Fit, 0, 0, 1)
                : BackgroundImageLayout.Compute(worldRect, natural, spec.Fit);
            if (!destination.IsEmpty)
            {
                var brush = new ImageBrush(image)
                {
                    ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = destination,
                    Stretch = Stretch.Fill,
                    TileMode = spec.Fit == BackgroundImageFit.Tile ? TileMode.Tile : TileMode.None,
                    Opacity = spec.Opacity
                };
                dc.PushClip(new RectangleGeometry(worldRect));
                dc.DrawRectangle(brush, null, worldRect);
                dc.Pop();
            }

            if (spec.Dim > 0.005)
            {
                dc.PushOpacity(spec.Dim);
                dc.DrawRectangle(themeBackground, null, worldRect);
                dc.Pop();
            }
        }

        double gridSize = _board.ActiveGridSize;
        CanvasBackgroundPreset preset = CanvasBackgroundPresets.Resolve(spec.PatternId);
        if (!preset.IsSolid && spec.ShowsPattern)
        {
            double tile = preset.WorldTileSize(gridSize);
            DrawingBrush? mask = preset.CreateMaskBrush(tile, new Rect(0, 0, tile, tile));
            if (mask is not null)
            {
                dc.PushOpacityMask(mask);
                dc.DrawRectangle(TryFindResource("CanvasPatternBrush") as Brush ?? Brushes.Gray, null, worldRect);
                dc.Pop();
            }
        }

        if (_board.IsGridSnapEnabled)
        {
            dc.PushOpacityMask(CanvasBackgroundPresets.CreateSnapGridMask(gridSize, new Rect(0, 0, gridSize, gridSize)));
            dc.DrawRectangle(TryFindResource("CanvasSnapGridBrush") as Brush ?? Brushes.SteelBlue, null, worldRect);
            dc.Pop();
        }
    }

    private void OnPrimaryItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CanvasItemViewModel.X)
            or nameof(CanvasItemViewModel.Y)
            or nameof(CanvasItemViewModel.Width)
            or nameof(CanvasItemViewModel.Height)
            or nameof(CanvasItemViewModel.EffectiveHeight)
            or nameof(CanvasItemViewModel.IsCollapsed)
            or nameof(CanvasItemViewModel.IsEditing)
            or nameof(CanvasItemViewModel.IsRenamingTitle))
        {
            UpdateContextualBarPosition();
        }
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _board?.UpdateViewportSize(e.NewSize.Width, e.NewSize.Height);
        UpdateCanvasLayer();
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
        UpdateCanvasLayer();
        UpdateContextualBarPosition();
    }

    private void OnContextualBarSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateContextualBarPosition();

    private void UpdateContextualBarPosition()
    {
        CanvasItemViewModel? item = _board?.PrimarySelectedItem;
        if (item is null || _board is null)
        {
            ContextualBar.Visibility = Visibility.Collapsed;
            return;
        }

        item.PropertyChanged -= OnPrimaryItemPropertyChanged;
        item.PropertyChanged += OnPrimaryItemPropertyChanged;

        if (item.IsEditing || item.IsRenamingTitle)
        {
            ContextualBar.Visibility = Visibility.Collapsed;
            return;
        }

        ContextualBar.Visibility = Visibility.Visible;

        double barWidth = ContextualBar.ActualWidth > 0 ? ContextualBar.ActualWidth : 460;
        double barHeight = ContextualBar.ActualHeight > 0 ? ContextualBar.ActualHeight : 36;

        Point topLeft = WorldToScreen(new Point(item.X, item.Y));
        double targetX = topLeft.X;
        double targetY = topLeft.Y - barHeight - 10;

        if (targetY < 8)
        {
            Point bottomLeft = WorldToScreen(new Point(item.X, item.Y + item.EffectiveHeight));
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

        if (ElementChrome.IsInteractiveChild(e.OriginalSource as DependencyObject, this))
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
            Cursor = _isSpaceHeld ? Cursors.Hand : Cursors.Arrow;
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
        if (e.Key == Key.Space && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _board is { IsGuestPad: false })
        {
            if (_board.FimCompletePrimaryCommand.CanExecute(null))
            {
                _board.FimCompletePrimaryCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Space && !Behaviors.VisualTreeQueries.IsTextInput(Keyboard.FocusedElement))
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

        if (item.IsHeld)
        {
            e.Handled = true;
            Focus();
            return;
        }

        if (ElementChrome.IsInteractiveChild(e.OriginalSource as DependencyObject, cardElement))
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
                if (item is PanelElementViewModel { IsCollapsed: false })
                {
                    // Like a double-click on the pad beside it.
                    Point at = ScreenToWorld(e.GetPosition(this));
                    await _board.CreateTextNoteAtAsync(at.X - 110, at.Y - 44, enterEditMode: true, isMinimal: true);
                    return;
                }

                // Double-click runs the element's primary action (Edit, Preview, Open, Launch, …).
                _board.SelectItem(item, additive: false);
                item.ActivatePrimary();
                UpdateContextualBarPosition();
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
        _dragTargets = _board.WithTheirCards(_board.GetSelectedItems())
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
        MarkDropPanel(_board.PanelToMark([.. _dragTargets.Select(t => t.Item)], currentWorld.X, currentWorld.Y));
    }

    /// <summary>Shows which panel would take the dragged cards; null for none.</summary>
    private void MarkDropPanel(PanelElementViewModel? panel)
    {
        DropPanelBorder.Visibility = panel is null ? Visibility.Collapsed : Visibility.Visible;
        if (panel is null || _board is null)
        {
            return;
        }

        Point corner = WorldToScreen(new Point(panel.X, panel.Y));
        Canvas.SetLeft(DropPanelBorder, corner.X - 3);
        Canvas.SetTop(DropPanelBorder, corner.Y - 3);
        DropPanelBorder.Width = (panel.Width * _board.Zoom) + 6;
        DropPanelBorder.Height = (panel.EffectiveHeight * _board.Zoom) + 6;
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
        MarkDropPanel(null);

        List<(CanvasItemViewModel Item, double StartX, double StartY)> dragged = [.. _dragTargets];
        _dragTargets.Clear();

        if (_dragMovedBeyondThreshold)
        {
            try
            {
                Point at = ScreenToWorld(e.GetPosition(this));
                await _board.DropCardsAsync(dragged, at.X, at.Y);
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
        if (_board is null || e.OriginalSource is not Thumb thumb || thumb.DataContext is not CanvasItemViewModel item)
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
        if (_board is null || e.OriginalSource is not Thumb thumb || thumb.DataContext is not CanvasItemViewModel item)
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
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(AskPads.AnswerCards.DragFormat))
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
            else if (e.Data.GetData(AskPads.AnswerCards.DragFormat) is AskPads.DraggedAnswer answer)
            {
                await AskPads.AnswerCards.AddAsync(_board, null, answer.Title, answer.Text, ScreenToWorld(e.GetPosition(this)),
                    asTask: answer.CanBeTask && (e.KeyStates & DragDropKeyStates.ShiftKey) != 0);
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
}
