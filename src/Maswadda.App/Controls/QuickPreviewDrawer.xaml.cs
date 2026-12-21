using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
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
        }

        _viewModel = e.NewValue as QuickPreviewViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PreviewTargetChanged += OnPreviewTargetChanged;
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

            if (_viewModel.IsMediaPreview && !string.IsNullOrWhiteSpace(_viewModel.ResolvedPath))
            {
                LoadMediaSafely(_viewModel.ResolvedPath);
            }
            else if (_viewModel.Kind == PreviewKind.Pdf && !string.IsNullOrWhiteSpace(_viewModel.ResolvedPath))
            {
                await LoadPdfSafelyAsync(_viewModel.ResolvedPath);
            }
        }
        catch (Exception ex)
        {
            _viewModel?.ReportWebViewFailure("Preview could not be initialized safely.", ex);
        }
    }

    private void LoadMediaSafely(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                _viewModel?.ReportMediaFailure("Media file could not be found on disk.");
                return;
            }

            PreviewMediaElement.Source = new Uri(filePath, UriKind.Absolute);
            if (_viewModel?.ShouldAutoPlayMedia == true)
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

    private async Task LoadPdfSafelyAsync(string pdfPath)
    {
        if (!File.Exists(pdfPath))
        {
            _viewModel?.ReportWebViewFailure("PDF file was not found on disk.");
            return;
        }

        if (_webViewUnavailable)
        {
            _viewModel?.ReportWebViewFailure(
                "PDF preview requires Microsoft Edge WebView2 Runtime. Open in Default App instead.");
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
                _webViewReady = true;
            }

            if (_viewModel?.IsOpen == true && _viewModel.Kind == PreviewKind.Pdf && PdfWebView.CoreWebView2 is not null)
            {
                PdfWebView.CoreWebView2.Navigate(new Uri(pdfPath, UriKind.Absolute).AbsoluteUri);
            }
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            _webViewUnavailable = true;
            _viewModel?.ReportWebViewFailure(
                "Microsoft Edge WebView2 Runtime is not installed. Click 'Open in Default App' to view this PDF.",
                ex);
        }
        catch (Exception ex)
        {
            _viewModel?.ReportWebViewFailure(
                "Embedded PDF preview could not start. Click 'Open in Default App' to view this PDF.",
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
