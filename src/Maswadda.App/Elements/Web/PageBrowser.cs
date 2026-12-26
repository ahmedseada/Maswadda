using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Maswadda.App.Elements;

/// <summary>
/// One browser (WebView2) that cards take in turns. It is never thrown away: each new WebView2CompositionControl costs the app
/// about 37 MB that its Dispose does not give back, while one that is used again costs nothing more. The composition variant
/// follows the pad's zoom and order instead of floating above it.
/// <para>
/// The page is a stranger: it gets no objects, messages, permissions, windows or downloads of ours, and its sound and films
/// wait for the user.
/// </para>
/// </summary>
internal sealed class PageBrowser
{
    private const string Blank = "about:blank";

    // Muted films may start by themselves in every browser, so what starts before the user has touched the page is paused.
    private const string NoAutoplay =
        "addEventListener('play', e => { if (!navigator.userActivation.hasBeenActive && e.target instanceof HTMLMediaElement) e.target.pause(); }, true);";

    [ThreadStatic]
    private static Task<CoreWebView2Environment>? _environment;

    [ThreadStatic]
    private static Stack<PageBrowser>? _spare;

    private Task? _ready;
    private long _lastClick;

    private PageBrowser()
    {
        Control.PreviewMouseDown += (_, _) => _lastClick = Stopwatch.GetTimestamp();
        Control.PreviewTouchDown += (_, _) => _lastClick = Stopwatch.GetTimestamp();
        Control.PreviewKeyDown += (_, _) => _lastClick = Stopwatch.GetTimestamp();
    }

    public WebView2CompositionControl Control { get; } = new() { DefaultBackgroundColor = System.Drawing.Color.White };

    /// <summary>The card that shows it now; what happens in the page is told to it.</summary>
    public CardWebView? Owner { get; private set; }

    public bool IsReady => _ready is { IsCompletedSuccessfully: true };

    public CoreWebView2? Core => IsReady ? Control.CoreWebView2 : null;

    /// <summary>By the user's own hand, which a page cannot pretend.</summary>
    public bool WasJustClicked => _lastClick > 0 && Stopwatch.GetElapsedTime(_lastClick) < TimeSpan.FromSeconds(5);

    public static PageBrowser Take(CardWebView owner)
    {
        PageBrowser browser = _spare is { Count: > 0 } ? _spare.Pop() : new PageBrowser();
        browser.Owner = owner;
        browser._lastClick = 0;
        return browser;
    }

    /// <summary>Starts the browser; its control must be in a window. Asking again waits for the same start.</summary>
    public async Task GetReadyAsync(string folder)
    {
        await (_ready ??= StartAsync(folder));
        Control.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    /// <summary>For the next card. The page is left, so that nothing of it goes on.</summary>
    public void GiveBack()
    {
        Owner = null;
        if (Core is { } core)
        {
            core.IsMuted = true;
            core.Navigate(Blank);
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        }

        (_spare ??= []).Push(this);
    }

    /// <summary>For one that broke.</summary>
    public void Close()
    {
        Owner = null;
        Control.Dispose();
    }

    public static void CloseSpare()
    {
        while (_spare is { Count: > 0 })
        {
            _spare.Pop().Close();
        }
    }

    private async Task StartAsync(string folder)
    {
        // The same folder and options as the popup's viewer, so that both share one browser process.
        if (_environment is null or { IsFaulted: true } or { IsCanceled: true })
        {
            Directory.CreateDirectory(folder);
            _environment = CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: folder);
        }

        await Control.EnsureCoreWebView2Async(await _environment);
        CoreWebView2 core = Control.CoreWebView2;
        CoreWebView2Settings settings = core.Settings;
        settings.IsStatusBarEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;

        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && WasJustClicked && Owner is not null)
            {
                OpenIfWeb(e.Uri);
            }
        };
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            e.Handled = true;
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
            if (WasJustClicked)
            {
                OpenIfWeb(e.DownloadOperation.Uri);
            }
            else
            {
                Owner?.OnFile(e.DownloadOperation.Uri);
            }
        };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        core.IsDocumentPlayingAudioChanged += (_, _) => Owner?.SetCurrentValue(CardWebView.IsPlayingProperty, core.IsDocumentPlayingAudio);
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            {
                Owner?.OnStarting(e);
            }
            else if (e.Uri != Blank)
            {
                e.Cancel = true; // a mail address or another program's; the page stays
            }
        };
        core.DOMContentLoaded += (_, e) => Owner?.OnContent(e.NavigationId);
        core.NavigationCompleted += (_, e) => Owner?.OnCompleted(e);
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                _environment = null;
            }

            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                Control.Dispatcher.BeginInvoke(OnBroken);
            }
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(NoAutoplay);
    }

    private void OnBroken()
    {
        if (Owner is { } owner)
        {
            owner.OnBroken();
        }
        else if (_spare?.Contains(this) == true)
        {
            _spare = new Stack<PageBrowser>(_spare.Where(b => b != this));
            Close();
        }
    }

    private static void OpenIfWeb(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https")
        {
            CardWebView.OpenOutside(uri!);
        }
    }
}
