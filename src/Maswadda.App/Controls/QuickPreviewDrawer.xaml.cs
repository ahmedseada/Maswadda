using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Web.WebView2.Core;

namespace Maswadda.App.Controls;

/// <summary>
/// Slide-over preview panel supporting Text, zoomable Image, Audio/Video (<see cref="MediaElement"/>),
/// and lazy-initialized PDF (<see cref="Microsoft.Web.WebView2.Wpf.WebView2"/>) with crash-safe fallbacks.
/// </summary>
public partial class QuickPreviewDrawer : UserControl
{
    private readonly DispatcherTimer _mediaTimer;
    private QuickPreviewViewModel? _viewModel;
    private bool _isDraggingSeek;
    private bool _isDraggingPopup;
    private Point _popupDragStart;
    private double _popupDragOriginX;
    private double _popupDragOriginY;
    private double _floatingWidth = 740;
    private double _floatingHeight = 560;
    private bool _webViewReady;
    private bool _webViewUnavailable;

    public QuickPreviewDrawer()
    {
        InitializeComponent();

        _mediaTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _mediaTimer.Tick += OnMediaTimerTick;

        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => StopMediaSafely();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PreviewTargetChanged -= OnPreviewTargetChanged;
            _viewModel.MediaSeekRequested -= OnMediaSeekRequested;
        }

        _viewModel = e.NewValue as QuickPreviewViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PreviewTargetChanged += OnPreviewTargetChanged;
            _viewModel.MediaSeekRequested += OnMediaSeekRequested;
        }
    }

    private void OnMediaSeekRequested(object? sender, double seconds)
    {
        try
        {
            if (PreviewMediaElement.Source is not null)
            {
                PreviewMediaElement.Position = TimeSpan.FromSeconds(Math.Max(0, seconds));
            }
        }
        catch
        {
            // Ignore seek failures on non-seekable streams.
        }
    }

    private async void OnPreviewTargetChanged(object? sender, EventArgs e)
    {
        try
        {
            StopMediaSafely();

            if (_viewModel is null || !_viewModel.IsOpen)
            {
                ClearPdfNavigation();
                return;
            }

            ApplyPopupWindowLayout();

            if (_viewModel.IsMediaPreview && !string.IsNullOrWhiteSpace(_viewModel.ResolvedPath))
            {
                await LoadMediaSafelyAsync(_viewModel.ResolvedPath);
            }
            else if (_viewModel.Kind == PreviewKind.Pdf && !string.IsNullOrWhiteSpace(_viewModel.ResolvedPath))
            {
                // The page is in the query too: the viewer does not move when only the part after "#" changes.
                string page = _viewModel.PdfPage is { } number ? $"?page={number}#page={number}" : string.Empty;
                await LoadWebViewUriAsync(new Uri(_viewModel.ResolvedPath, UriKind.Absolute).AbsoluteUri + page);
            }
            else if (_viewModel.Kind == PreviewKind.Web)
            {
                string raw = (_viewModel.BrowserUrl ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (!raw.Contains("://", StringComparison.Ordinal))
                    {
                        raw = $"https://{raw}";
                        _viewModel.BrowserUrl = raw;
                    }

                    await LoadWebViewUriAsync(raw);
                }
            }
        }
        catch (Exception ex)
        {
            _viewModel?.ReportWebViewFailure("Preview could not be initialized safely.", ex);
        }
    }

    private void OnToggleExpandClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.ToggleExpandCommand.Execute(null);
        ApplyPopupWindowLayout();
    }

    private void ApplyPopupWindowLayout()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.IsExpandedFullSize)
        {
            PopupWindowBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            PopupWindowBorder.VerticalAlignment = VerticalAlignment.Stretch;
            PopupWindowBorder.Width = double.NaN;
            PopupWindowBorder.Height = double.NaN;
            PopupWindowBorder.Margin = new Thickness(16);
            PopupTranslate.X = 0;
            PopupTranslate.Y = 0;
            PopupResizeThumb.Visibility = Visibility.Collapsed;
        }
        else
        {
            PopupWindowBorder.HorizontalAlignment = HorizontalAlignment.Center;
            PopupWindowBorder.VerticalAlignment = VerticalAlignment.Center;
            PopupWindowBorder.Width = _floatingWidth;
            PopupWindowBorder.Height = _floatingHeight;
            PopupWindowBorder.Margin = new Thickness(0);
            PopupResizeThumb.Visibility = Visibility.Visible;
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null || _viewModel.IsExpandedFullSize || e.OriginalSource is ButtonBase)
        {
            return;
        }

        _isDraggingPopup = true;
        _popupDragStart = e.GetPosition(PopupRootGrid);
        _popupDragOriginX = PopupTranslate.X;
        _popupDragOriginY = PopupTranslate.Y;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingPopup)
        {
            return;
        }

        Point pos = e.GetPosition(PopupRootGrid);
        PopupTranslate.X = _popupDragOriginX + (pos.X - _popupDragStart.X);
        PopupTranslate.Y = _popupDragOriginY + (pos.Y - _popupDragStart.Y);
    }

    private void OnHeaderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingPopup)
        {
            return;
        }

        _isDraggingPopup = false;
        ((UIElement)sender).ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnPopupResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_viewModel?.IsExpandedFullSize == true)
        {
            return;
        }

        _floatingWidth = Math.Clamp(PopupWindowBorder.ActualWidth + e.HorizontalChange, 400, Math.Max(460, ActualWidth - 40));
        _floatingHeight = Math.Clamp(PopupWindowBorder.ActualHeight + e.VerticalChange, 300, Math.Max(360, ActualHeight - 40));
        PopupWindowBorder.Width = _floatingWidth;
        PopupWindowBorder.Height = _floatingHeight;
        e.Handled = true;
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            _viewModel?.Close();
            e.Handled = true;
        }
    }

    private void OnWindowBorderMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private async void OnWebGoClick(object sender, RoutedEventArgs e) => await NavigateAddressBarAsync();

    private async void OnWebUrlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await NavigateAddressBarAsync();
        }
    }

    private async Task NavigateAddressBarAsync()
    {
        if (_viewModel is null)
        {
            return;
        }

        string url = (_viewModel.BrowserUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!url.Contains("://", StringComparison.Ordinal))
        {
            url = $"https://{url}";
            _viewModel.BrowserUrl = url;
        }

        await LoadWebViewUriAsync(url);
    }

    private void OnWebBackClick(object sender, RoutedEventArgs e)
    {
        if (_webViewReady && PdfWebView.CoreWebView2?.CanGoBack == true)
        {
            PdfWebView.CoreWebView2.GoBack();
        }
    }

    private void OnWebForwardClick(object sender, RoutedEventArgs e)
    {
        if (_webViewReady && PdfWebView.CoreWebView2?.CanGoForward == true)
        {
            PdfWebView.CoreWebView2.GoForward();
        }
    }

    private void OnWebRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_webViewReady && PdfWebView.CoreWebView2 is not null)
        {
            PdfWebView.CoreWebView2.Reload();
        }
    }

    private async Task LoadMediaSafelyAsync(string filePath)
    {
        try
        {
            bool isThere = await QuickDisk.FileExistsAsync(filePath);
            if (_viewModel is not { IsOpen: true, IsMediaPreview: true } || _viewModel.ResolvedPath != filePath)
            {
                return; // closed, or another file was opened meanwhile
            }

            if (!isThere)
            {
                _viewModel?.ReportMediaFailure("Media file could not be found on disk.");
                return;
            }

            PreviewMediaElement.Source = new Uri(filePath, UriKind.Absolute);
            if (_viewModel is { ShouldAutoPlayMedia: true } or { StartAtSeconds: not null })
            {
                PreviewMediaElement.Play();
                _viewModel.IsMediaPlaying = true;
                _mediaTimer.Start();
            }
            else if (_viewModel is not null)
            {
                PreviewMediaElement.Pause();
                _viewModel.IsMediaPlaying = false;
            }
        }
        catch (Exception ex)
        {
            StopMediaSafely();
            _viewModel?.ReportMediaFailure("Could not load media file in previewer.", ex);
        }
    }

    private void StopMediaSafely()
    {
        _mediaTimer.Stop();
        try
        {
            PreviewMediaElement.Stop();
            PreviewMediaElement.Close();
            PreviewMediaElement.Source = null;
        }
        catch
        {
            // Ignore media teardown exceptions.
        }

        if (_viewModel is not null)
        {
            _viewModel.IsMediaPlaying = false;
            _viewModel.MediaPositionSeconds = 0;
        }
    }

    private async Task LoadWebViewUriAsync(string uri)
    {
        if (_webViewUnavailable)
        {
            _viewModel?.ReportWebViewFailure(
                "Embedded preview requires Microsoft Edge WebView2 Runtime. Click 'Open in Default App' instead.");
            return;
        }

        try
        {
            if (!_webViewReady)
            {
                string userDataFolder = Path.Combine(MaswaddaStorageOptions.Default.DataDirectory, "WebView2");
                Directory.CreateDirectory(userDataFolder);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: userDataFolder);

                await PdfWebView.EnsureCoreWebView2Async(env);
                PdfWebView.CoreWebView2.SourceChanged += (_, _) =>
                {
                    if (_viewModel is not null && PdfWebView.CoreWebView2 is not null)
                    {
                        string current = PdfWebView.CoreWebView2.Source;
                        if (!string.Equals(current, "about:blank", StringComparison.OrdinalIgnoreCase))
                        {
                            _viewModel.BrowserUrl = current;
                        }
                    }
                };
                _webViewReady = true;
            }

            if (_viewModel?.IsOpen == true && _viewModel.IsWebViewHostVisible && PdfWebView.CoreWebView2 is not null)
            {
                PdfWebView.CoreWebView2.Navigate(uri);
            }
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            _webViewUnavailable = true;
            _viewModel?.ReportWebViewFailure(
                "Microsoft Edge WebView2 Runtime is not installed. Click 'Open in Default App' instead.",
                ex);
        }
        catch (Exception ex)
        {
            _viewModel?.ReportWebViewFailure(
                "Embedded browser preview could not start. Click 'Open in Default App' instead.",
                ex);
        }
    }

    private void ClearPdfNavigation()
    {
        try
        {
            if (_webViewReady && PdfWebView.CoreWebView2 is not null)
            {
                PdfWebView.CoreWebView2.Navigate("about:blank");
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel is not null && PreviewMediaElement.NaturalDuration.HasTimeSpan)
            {
                _viewModel.MediaDurationSeconds = PreviewMediaElement.NaturalDuration.TimeSpan.TotalSeconds;
            }

            if (_viewModel?.TakeStart() is { } start)
            {
                PreviewMediaElement.Position = TimeSpan.FromSeconds(start);
            }
        }
        catch
        {
            // Ignore non-critical duration read failures.
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        _mediaTimer.Stop();
        try
        {
            PreviewMediaElement.Stop();
        }
        catch
        {
            // Ignore.
        }

        if (_viewModel is not null)
        {
            _viewModel.IsMediaPlaying = false;
            _viewModel.MediaPositionSeconds = 0;
        }
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        StopMediaSafely();
        _viewModel?.ReportMediaFailure(
            "Unable to play this media file inside Maswadda. Use 'Open in Default App' instead.",
            e.ErrorException);
    }

    private void OnMediaTimerTick(object? sender, EventArgs e)
    {
        if (_isDraggingSeek || _viewModel is null)
        {
            return;
        }

        try
        {
            _viewModel.MediaPositionSeconds = PreviewMediaElement.Position.TotalSeconds;
        }
        catch
        {
            // Ignore transient media position read failures.
        }
    }

    private void OnPlayMediaClick(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewMediaElement.Play();
            if (_viewModel is not null)
            {
                _viewModel.IsMediaPlaying = true;
            }

            _mediaTimer.Start();
        }
        catch (Exception ex)
        {
            _viewModel?.ReportMediaFailure("Could not resume media playback.", ex);
        }
    }

    private void OnPauseMediaClick(object sender, RoutedEventArgs e)
    {
        try
        {
            PreviewMediaElement.Pause();
            if (_viewModel is not null)
            {
                _viewModel.IsMediaPlaying = false;
            }

            _mediaTimer.Stop();
        }
        catch
        {
            // Ignore.
        }
    }

    private void OnStopMediaClick(object sender, RoutedEventArgs e)
    {
        _mediaTimer.Stop();
        try
        {
            PreviewMediaElement.Stop();
        }
        catch
        {
            // Ignore.
        }

        if (_viewModel is not null)
        {
            _viewModel.IsMediaPlaying = false;
            _viewModel.MediaPositionSeconds = 0;
        }
    }

    private void OnSeekDragStarted(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void OnSeekDragCompleted(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        SeekToSliderValue();
    }

    private void OnSeekSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek)
        {
            SeekToSliderValue();
        }
    }

    private void SeekToSliderValue()
    {
        try
        {
            if (PreviewMediaElement.Source is not null)
            {
                PreviewMediaElement.Position = TimeSpan.FromSeconds(MediaSeekSlider.Value);
            }
        }
        catch
        {
            // Ignore seek failure on non-seekable streams.
        }
    }
}
