using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.CanvasLayer;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Maswadda.App.Elements;

/// <summary>
/// A live web page inside a card. The WebView2 is created only while the control is visible (so a card with the
/// feature off costs nothing) and uses the composition variant, which follows the canvas zoom and z-order instead
/// of floating above it. While loaded it registers a snapshot with <see cref="CardSnapshotRegistry"/> so the PNG
/// export shows the page (RenderTargetBitmap cannot see WebView2 content). Usage in an element template:
/// <c>&lt;elements:CardWebView Source="{Binding Url}"/&gt;</c>.
/// </summary>
public sealed class CardWebView : ContentControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(CardWebView), new PropertyMetadata(null, (d, _) => ((CardWebView)d).Navigate()));

    private static Task<CoreWebView2Environment>? _environment;

    private WebView2CompositionControl? _web;
    private IDisposable? _snapshot;
    private bool _starting;

    public CardWebView()
    {
        Focusable = false;
        IsVisibleChanged += (_, _) => UpdateLifetime();
        Loaded += (_, _) => UpdateLifetime();
        Unloaded += (_, _) => TearDown();
    }

    /// <summary>The page address (http or https).</summary>
    public string? Source
    {
        get => (string?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static Task<CoreWebView2Environment> SharedEnvironmentAsync()
    {
        // Same user-data folder and options as the popup's viewer, so both share one browser process.
        return _environment ??= Create();

        static Task<CoreWebView2Environment> Create()
        {
            string userDataFolder = Path.Combine(MaswaddaStorageOptions.Default.DataDirectory, "WebView2");
            Directory.CreateDirectory(userDataFolder);
            return CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: userDataFolder);
        }
    }

    private void UpdateLifetime()
    {
        if (IsLoaded && IsVisible)
        {
            _ = StartAsync();
        }
        else if (!IsVisible)
        {
            TearDown();
        }
    }

    private async Task StartAsync()
    {
        if (_web is not null || _starting)
        {
            return;
        }

        _starting = true;
        try
        {
            CoreWebView2Environment environment = await SharedEnvironmentAsync();
            if (!IsLoaded || !IsVisible)
            {
                return;
            }

            var web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.White };
            Content = web;
            await web.EnsureCoreWebView2Async(environment);
            if (!ReferenceEquals(Content, web))
            {
                web.Dispose();
                return;
            }

            web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _web = web;
            _snapshot = CardSnapshotRegistry.Register(this, CaptureAsync);
            Navigate();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The live page needs the Microsoft Edge WebView2 Runtime. Install it, or turn off \"Live Page on Card\".");
        }
        catch (Exception ex)
        {
            ShowMessage($"The live page could not start: {ex.Message}");
        }
        finally
        {
            _starting = false;
        }
    }

    private void Navigate()
    {
        if (_web?.CoreWebView2 is not { } core || string.IsNullOrWhiteSpace(Source) ||
            !Application.Elements.HttpUrl.TryParse(Source, assumeHttps: true, out Uri? uri))
        {
            return;
        }

        if (!string.Equals(core.Source, uri.AbsoluteUri, StringComparison.Ordinal))
        {
            core.Navigate(uri.AbsoluteUri);
        }
    }

    private async Task<ImageSource?> CaptureAsync(CancellationToken ct)
    {
        if (_web?.CoreWebView2 is not { } core)
        {
            return null;
        }

        using var stream = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        ct.ThrowIfCancellationRequested();
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void ShowMessage(string message)
    {
        TearDown();
        Content = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void TearDown()
    {
        _snapshot?.Dispose();
        _snapshot = null;
        if (_web is not null)
        {
            WebView2CompositionControl web = _web;
            _web = null;
            Content = null;
            web.Dispose();
        }
    }
}
