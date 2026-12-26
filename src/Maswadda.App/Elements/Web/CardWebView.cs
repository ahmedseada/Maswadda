using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Controls;
using Maswadda.Application.Elements;
using Microsoft.Web.WebView2.Core;

namespace Maswadda.App.Elements;

/// <summary>What a card does with the page that <see cref="CardWebView"/> shows for it.</summary>
public interface ICardPage
{
    /// <summary>The page's last picture (an image file's bytes), or null.</summary>
    Task<byte[]?> LastPictureAsync();

    void KeepPicture(byte[] picture);

    /// <summary>The page has loaded; <paramref name="html"/> is what its scripts have made of it.</summary>
    void PageLoaded(string html, Uri address);

    /// <summary>The page cannot be shown; <paramref name="reason"/> is one plain line for the user.</summary>
    void PageFailed(string reason);
}

/// <summary>
/// A web page in a card. <see cref="LivePages"/> says when a <see cref="PageBrowser"/> is there; otherwise the page's last
/// picture is shown. While loaded it registers a snapshot with <see cref="CardSnapshotRegistry"/>, as RenderTargetBitmap
/// cannot see WebView2 content.
/// <para>
/// The page takes the mouse only while <see cref="IsActive"/> (its card is selected): before that, the pad is moved and zoomed
/// over it as over any card.
/// </para>
/// </summary>
public sealed class CardWebView : ContentControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(CardWebView), new PropertyMetadata(null, (d, _) => ((CardWebView)d).OnSourceChanged()));

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(ICardPage), typeof(CardWebView), new PropertyMetadata(null, (d, _) => ((CardWebView)d).OnSourceChanged()));

    public static readonly DependencyProperty ReloadProperty = DependencyProperty.Register(
        nameof(Reload), typeof(int), typeof(CardWebView), new PropertyMetadata(0, (d, _) => ((CardWebView)d).Navigate()));

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(CardWebView), new PropertyMetadata(false, (d, _) => ((CardWebView)d).OnIsActiveChanged()));

    public static readonly DependencyProperty IsSoundOnProperty = DependencyProperty.Register(
        nameof(IsSoundOn), typeof(bool), typeof(CardWebView), new PropertyMetadata(false, (d, _) => ((CardWebView)d).ApplySound()));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(CardWebView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>The smallest size on screen, and the smallest zoom, at which a page can be read.</summary>
    private const double ReadableWidth = 180;
    private const double ReadableHeight = 70;
    private const double ReadableZoom = 0.45;

    private const int MaxHtml = 4_000_000;

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(25);

    /// <summary>Time for scripts to fill the page before its text and picture are kept.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(900);

    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly ContentControl _host = new() { Focusable = false, Opacity = 0 };
    private readonly Skeleton _skeleton = new() { Margin = new Thickness(12, 8, 12, 8), Count = 4, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(12), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Border _shield = new() { Background = Brushes.Transparent };

    private PageBrowser? _browser;
    private IDisposable? _snapshot;
    private DispatcherTimer? _wait;
    private Rect _place;
    private bool _wasOver;
    private bool _isFirstPage;
    private bool _isOurStep;
    private bool _isStopping;
    private bool _isBroken;
    private int _load;
    private ulong _navigation;
    private readonly HashSet<ulong> _navigations = []; // of this card: a browser may still report the one before
    private string? _address;

    public CardWebView()
    {
        Focusable = false;
        IsTabStop = false;
        ClipToBounds = true;
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Content = new Grid { Children = { _picture, _host, _skeleton, _hint, _shield } };
        IsVisibleChanged += (_, _) => UpdateLifetime();
        Loaded += (_, _) => UpdateLifetime();
        Unloaded += (_, _) => UpdateLifetime();
    }

    /// <summary>Where the browser keeps its files, set by the app at its start. Without it no page is ever loaded (tests).</summary>
    public static string? DataFolder { get; set; }

    /// <summary>Opens an address in the user's browser.</summary>
    public static Action<Uri> OpenOutside { get; set; } = OpenInBrowser;

    /// <summary>The page address (http or https).</summary>
    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    public ICardPage? Page { get => (ICardPage?)GetValue(PageProperty); set => SetValue(PageProperty, value); }

    /// <summary>Another number goes back to <see cref="Source"/> and loads it again.</summary>
    public int Reload { get => (int)GetValue(ReloadProperty); set => SetValue(ReloadProperty, value); }

    /// <summary>True gives the mouse to the page.</summary>
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    public bool IsSoundOn { get => (bool)GetValue(IsSoundOnProperty); set => SetValue(IsSoundOnProperty, value); }

    /// <summary>Set here: the page plays something, heard or not.</summary>
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

    public bool IsLive => _browser is not null;

    internal bool IsStarting => _browser is { IsReady: false };

    /// <summary>The page's text can be seen.</summary>
    public bool IsShown => _host.Opacity > 0;

    public bool HasPicture => _picture.Source is not null;

    /// <summary>The page was loaded once, whether or not it gave a picture.</summary>
    internal bool HadTurn { get; private set; }

    /// <summary>Its site has not answered yet. It keeps its browser until then, or until it has waited long enough.</summary>
    internal bool IsWaiting => IsLive && !IsShown;

    /// <summary>The card was at the same place the last two times.</summary>
    internal bool IsStill { get; private set; }

    internal long LastSeen { get; private set; }

    internal long LastUsed { get; set; }

    public CoreWebView2? Core => _browser?.Core;

    /// <summary>A key pressed in a page belongs to the page, not to the pad's shortcuts.</summary>
    public static bool HasKeyboard(object? source)
    {
        DependencyObject? at = source as DependencyObject;
        while (at is Visual and not CardWebView)
        {
            at = VisualTreeHelper.GetParent(at);
        }

        return at is CardWebView;
    }

    // ---------------------------------------------------------------- when it is there

    private void UpdateLifetime()
    {
        if (IsLoaded && IsVisible)
        {
            LivePages.Add(this);
            _ = ShowLastPictureAsync();
        }
        else
        {
            LivePages.Remove(this);
            TearDown();
        }
    }

    /// <summary>Notes where the card is now. True when its page should be there.</summary>
    internal bool LookAtPlace(long now)
    {
        Rect place = Rect.Empty;
        double zoom = 0;
        bool isSeen = false;
        if (DataFolder is not null && PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root && root is not Window { WindowState: WindowState.Minimized } && IsDescendantOf(root))
        {
            GeneralTransform transform = TransformToAncestor(root);
            place = transform.TransformBounds(new Rect(RenderSize));
            zoom = ActualWidth > 0 ? place.Width / ActualWidth : 0;
            var seen = Rect.Intersect(place, new Rect(root.RenderSize));
            isSeen = seen is { IsEmpty: false, Width: > 20, Height: > 20 };
        }

        IsStill = place == _place;
        _place = place;
        bool isLarge = zoom >= ReadableZoom && place.Width >= ReadableWidth && place.Height >= ReadableHeight;
        bool isWanted = isSeen && (isLarge || IsActive) && HttpUrl.TryParse(Source, assumeHttps: true, out _);
        if (isWanted)
        {
            LastSeen = now;
        }

        if (isWanted && (IsActive || (IsMouseOver && _wasOver)))
        {
            LastUsed = now;
        }

        _wasOver = IsMouseOver;
        _skeleton.IsLoading = isSeen && isWanted && !HasPicture && !IsShown;
        _hint.Text = string.IsNullOrWhiteSpace(Source) ? "No address yet. Edit URL gives this card one." : isSeen && !isWanted && !HasPicture && !IsShown && place.Width >= ReadableWidth ? "Zoom in, or make the card larger, to load this page." : string.Empty;
        _hint.Visibility = _hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        return isWanted;
    }

    /// <summary>Closes the browsers that no card uses.</summary>
    public static void CloseSpareBrowsers() => PageBrowser.CloseSpare();

    internal async Task StartAsync()
    {
        if (IsLive || DataFolder is not { } folder)
        {
            return;
        }

        HadTurn = true;
        PageBrowser browser = PageBrowser.Take(this);
        _browser = browser;
        try
        {
            _host.Opacity = 0; // the browser is white until the page has something to show
            _host.Content = browser.Control;
            await browser.GetReadyAsync(folder);
            if (ReferenceEquals(_browser, browser))
            {
                Core!.Profile.PreferredColorScheme = IsDarkTheme() ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
                ApplySound();
                _snapshot = CardSnapshotRegistry.Register(this, CaptureAsync);
                Navigate();
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_browser, browser))
            {
                _isBroken = true;
                Fail(ex is WebView2RuntimeNotFoundException
                    ? "The page needs the Microsoft Edge WebView2 Runtime, which is not installed."
                    : $"The page could not start: {ex.Message}");
            }
        }
    }

    /// <summary>Takes the page's picture, then lets the browser go.</summary>
    internal async Task StopAsync()
    {
        if (_isStopping || IsStarting || _browser is not { } browser)
        {
            return;
        }

        _isStopping = true;
        try
        {
            if (IsShown)
            {
                await TakePictureAsync();
            }
        }
        finally
        {
            _isStopping = false;
        }

        if (ReferenceEquals(_browser, browser))
        {
            TearDown();
        }
    }

    private void TearDown()
    {
        _wait?.Stop();
        _snapshot?.Dispose();
        _snapshot = null;
        _host.Opacity = 0;
        IsPlaying = false;
        if (_browser is { } browser)
        {
            _browser = null;
            _host.Content = null;
            if (_isBroken)
            {
                browser.Close();
            }
            else
            {
                browser.GiveBack();
            }
        }

        _isBroken = false;
    }

    // ---------------------------------------------------------------- what the browser tells

    internal void OnStarting(CoreWebView2NavigationStartingEventArgs e)
    {
        // Ours counts as the user's too, so it is told apart by being asked for here.
        _isFirstPage = _isOurStep || (_isFirstPage && (!e.IsUserInitiated || e.IsRedirected));
        _isOurStep = false;
        _navigation = e.NavigationId;
        _navigations.Add(e.NavigationId);
        _address = e.Uri;
    }

    internal void OnContent(ulong navigation)
    {
        if (_navigations.Contains(navigation) && Core is { } core)
        {
            _ = ShowPageAsync(core);
        }
    }

    internal void OnCompleted(CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.NavigationId == _navigation && Core is { } core)
        {
            _ = OnLoadedAsync(core, e);
        }
    }

    /// <summary>A file came that the user did not ask for: from the page's own address there is no page at all.</summary>
    internal void OnFile(string address)
    {
        if (_isFirstPage && !IsShown && address == _address)
        {
            Fail("This address is a file, not a page. Open it in the browser to get it.");
        }
    }

    internal void OnBroken()
    {
        _isBroken = true;
        Fail("The page stopped working.");
    }

    private static void OpenInBrowser(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No default browser: nothing to open.
        }
    }

    private bool IsDarkTheme() =>
        TryFindResource("SurfaceBrush") is SolidColorBrush { Color: var c } && (0.299 * c.R) + (0.587 * c.G) + (0.114 * c.B) < 128;

    private void ApplySound()
    {
        if (Core is { } core)
        {
            core.IsMuted = !IsSoundOn;
        }
    }

    private void OnIsActiveChanged()
    {
        _shield.Visibility = IsActive ? Visibility.Collapsed : Visibility.Visible;
        LastUsed = IsActive ? Stopwatch.GetTimestamp() : LastUsed;
    }

    // ---------------------------------------------------------------- loading

    private void OnSourceChanged()
    {
        _picture.Source = null;
        HadTurn = false;
        if (IsLoaded && IsVisible)
        {
            _ = ShowLastPictureAsync();
        }

        Navigate();
    }

    private void Navigate()
    {
        _load++; // what still comes from the page before is not this one's
        if (Core is not { } core)
        {
            return;
        }

        if (!HttpUrl.TryParse(Source, assumeHttps: true, out Uri? uri))
        {
            TearDown();
            return;
        }

        _isOurStep = true;
        _navigation = 0;
        _navigations.Clear();
        _host.Opacity = 0;
        _wait ??= NewWait();
        _wait.Stop();
        _wait.Start();
        core.Navigate(uri.AbsoluteUri);

        DispatcherTimer NewWait()
        {
            var timer = new DispatcherTimer { Interval = LongestWait };
            timer.Tick += (_, _) => Fail("The site took too long to answer.");
            return timer;
        }
    }

    private async Task ShowPageAsync(CoreWebView2 core)
    {
        _wait?.Stop();
        int load = _load;
        await Task.Delay(60); // for its first drawing; before it, the browser is white
        if (ReferenceEquals(Core, core) && load == _load)
        {
            if (_isFirstPage)
            {
                // "Back" must not lead to the page of a card that had this browser before.
                await core.CallDevToolsProtocolMethodAsync("Page.resetNavigationHistory", "{}");
            }

            _host.Opacity = 1;
        }
    }

    private async Task OnLoadedAsync(CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!_isFirstPage || !ReferenceEquals(Core, core) || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled
            || (e.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted && IsShown))
        {
            return; // the user's own way through the site, a load that another one replaced, or a file that was refused
        }

        // A site that asks for a check first (403, 429, 503) shows it in its page and goes on by itself.
        if (e.HttpStatusCode is >= 400 and not (403 or 429 or 503))
        {
            Fail(e.HttpStatusCode switch
            {
                401 => "The site wants a sign-in for this page.",
                404 or 410 => "The site has no page at this address now.",
                _ => $"The site could not give the page (answer {e.HttpStatusCode})."
            });
            return;
        }

        if (!e.IsSuccess && e.HttpStatusCode is 0)
        {
            int load = _load;
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted)
            {
                await Task.Delay(400); // a file ends like this too, and is announced a moment later
                if (!ReferenceEquals(Core, core) || load != _load)
                {
                    return;
                }
            }

            Fail(ReasonFor(e.WebErrorStatus));
            return;
        }

        if (!IsShown)
        {
            await ShowPageAsync(core); // some pages never tell that their content is there
        }

        int shown = _load;
        await Task.Delay(Settle);
        try
        {
            if (!ReferenceEquals(Core, core) || !_isFirstPage || shown != _load)
            {
                return;
            }

            if (e.IsSuccess && Uri.TryCreate(core.Source, UriKind.Absolute, out Uri? address) && Page is { } page)
            {
                string json = await core.ExecuteScriptAsync($"document.documentElement.outerHTML.slice(0, {MaxHtml})");
                string? html = await Task.Run(() => JsonSerializer.Deserialize<string>(json));
                if (!string.IsNullOrEmpty(html) && shown == _load)
                {
                    page.PageLoaded(html, address);
                }
            }

            await TakePictureAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException)
        {
            // The browser went away while it was asked: the page is loaded again when the card is seen.
        }
    }

    private static string ReasonFor(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved or CoreWebView2WebErrorStatus.Disconnected => "You are offline, or there is no such site.",
        CoreWebView2WebErrorStatus.Timeout => "The site took too long to answer.",
        CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.ConnectionAborted => "The site could not be reached.",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.CertificateIsInvalid
            or CoreWebView2WebErrorStatus.CertificateRevoked or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "The site's security certificate is not valid.",
        _ => "The page could not be loaded."
    };

    private void Fail(string reason)
    {
        TearDown();
        Page?.PageFailed(reason);
    }

    // ---------------------------------------------------------------- pictures of the page

    private async Task ShowLastPictureAsync()
    {
        if (HasPicture || Page is not { } page || DataFolder is null)
        {
            return;
        }

        string? source = Source;
        byte[]? kept = await page.LastPictureAsync();
        ImageSource? picture = kept is null ? null : await Task.Run(() => Decode(kept));
        if (!HasPicture && source == Source)
        {
            _picture.Source = picture;
        }
    }

    private async Task TakePictureAsync()
    {
        int load = _load;
        if (await CaptureBytesAsync() is { } taken && await Task.Run(() => Decode(taken)) is { } picture && load == _load)
        {
            _picture.Source = picture;
            Page?.KeepPicture(taken);
        }
    }

    private async Task<ImageSource?> CaptureAsync(CancellationToken ct)
    {
        byte[]? taken = IsShown ? await CaptureBytesAsync() : null;
        ct.ThrowIfCancellationRequested();
        return taken is null ? null : await Task.Run(() => Decode(taken), ct);
    }

    private async Task<byte[]?> CaptureBytesAsync()
    {
        if (Core is not { } core)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            return stream.Length > 0 ? stream.ToArray() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static BitmapImage? Decode(byte[] bytes)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
