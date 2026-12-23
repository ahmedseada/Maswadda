using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>
/// The spectrogram of the audio popup: a click seeks the player to the time under the mouse, a drag selects a range
/// (shown as a band) for "Cut selection to new card", and a playhead follows playback. The time mapping lives in
/// <see cref="QuickPreviewViewModel.SpectrogramTimeAt"/> so it is unit-tested.
/// </summary>
public partial class AudioSpectrogramPanel : UserControl
{
    private const double DragThreshold = 3;

    private QuickPreviewViewModel? _viewModel;
    private Point? _pressPoint;
    private bool _isSelecting;

    public AudioSpectrogramPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as QuickPreviewViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateOverlay();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickPreviewViewModel.MediaPositionSeconds)
            or nameof(QuickPreviewViewModel.MediaDurationSeconds)
            or nameof(QuickPreviewViewModel.SpectrogramDurationSeconds)
            or nameof(QuickPreviewViewModel.SelectionStartSeconds)
            or nameof(QuickPreviewViewModel.SelectionEndSeconds)
            or nameof(QuickPreviewViewModel.IsSpectrogramVisible))
        {
            UpdateOverlay();
        }
    }

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(Surface);
        _isSelecting = false;
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressPoint is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point current = e.GetPosition(Surface);
        if (!_isSelecting && Math.Abs(current.X - start.X) < DragThreshold)
        {
            return;
        }

        _isSelecting = true;
        double left = Math.Clamp(Math.Min(start.X, current.X), 0, Surface.ActualWidth);
        double right = Math.Clamp(Math.Max(start.X, current.X), 0, Surface.ActualWidth);
        ShowBand(left, right);
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        Surface.ReleaseMouseCapture();
        if (_pressPoint is not { } start || _viewModel is null)
        {
            _pressPoint = null;
            return;
        }

        Point end = e.GetPosition(Surface);
        double width = Surface.ActualWidth;
        if (_isSelecting)
        {
            _viewModel.SetSpectrogramSelection(Math.Clamp(start.X, 0, width), Math.Clamp(end.X, 0, width), width);
        }
        else
        {
            _viewModel.SeekTo(_viewModel.SpectrogramTimeAt(Math.Clamp(end.X, 0, width), width).TotalSeconds);
        }

        _pressPoint = null;
        _isSelecting = false;
        UpdateOverlay();
        e.Handled = true;
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverlay();

    private void UpdateOverlay()
    {
        double width = Surface.ActualWidth;
        double height = Surface.ActualHeight;
        Playhead.Height = height;
        SelectionRect.Height = height;
        if (_viewModel is null || width <= 0)
        {
            return;
        }

        double duration = _viewModel.SpectrogramDurationSeconds;
        double ratio = duration > 0 ? Math.Clamp(_viewModel.MediaPositionSeconds / duration, 0, 1) : 0;
        Canvas.SetLeft(Playhead, Math.Max(0, (ratio * width) - 1));

        if (_isSelecting)
        {
            return;
        }

        if (_viewModel.SelectionStartSeconds is { } a && _viewModel.SelectionEndSeconds is { } b && duration > 0)
        {
            ShowBand(a / duration * width, b / duration * width);
        }
        else
        {
            SelectionRect.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowBand(double left, double right)
    {
        Canvas.SetLeft(SelectionRect, left);
        SelectionRect.Width = Math.Max(1, right - left);
        SelectionRect.Height = Surface.ActualHeight;
        SelectionRect.Visibility = Visibility.Visible;
    }
}
