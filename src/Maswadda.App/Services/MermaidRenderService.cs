using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Maswadda.Application.Elements;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace Maswadda.App.Services;

/// <summary>A rendered Mermaid diagram (a PNG of the SVG) or the render error reported by Mermaid.</summary>
public sealed record MermaidRenderResult(BitmapSource? Image, double Width, double Height, MermaidRenderMessage Message)
{
    public bool IsSuccess => Image is not null && Message.Kind == MermaidRenderMessageKind.Rendered;

    public static MermaidRenderResult Failure(string message) =>
        new(null, 0, 0, new MermaidRenderMessage(MermaidRenderMessageKind.Error, message, 0, 0, null));
}

/// <summary>
/// Renders Mermaid diagrams with WebView2 and the BUNDLED <c>Assets/Mermaid/mermaid.min.js</c> (mapped to the
/// <see cref="MermaidElementCore.AssetsVirtualHost"/> virtual host; no CDN, no network). One hidden WebView2 serves every
/// card: the diagram is rasterized to a PNG inside the page and shown as a normal WPF image, so cards zoom, pan, overlap
/// and export like any other card (an on-canvas WebView2 would float above everything and ignore the zoom).
/// UI thread only. Results are cached per source and theme.
/// </summary>
public sealed class MermaidRenderService : IDisposable
{
    private const int CacheSize = 48;
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(20);

    // Defines window.maswaddaRenderPng(id, source, dark, scale) in every page before its scripts run. The diagram is
    // rendered with SVG text labels (htmlLabels off) so it can be drawn onto a canvas and returned as a PNG data URL.
    private const string HelperScript = """
        window.maswaddaRenderPng = function (id, source, dark, scale) {
          function post(message) { message.id = id; window.chrome.webview.postMessage(JSON.stringify(message)); }
          if (typeof mermaid === 'undefined') { post({ type: 'error', message: 'The bundled Mermaid script could not be loaded.' }); return; }
          try {
            mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: dark ? 'dark' : 'default',
              htmlLabels: false, flowchart: { htmlLabels: false }, class: { htmlLabels: false }, state: { htmlLabels: false } });
          } catch (e) { }
          var host = document.createElement('div');
          host.style.position = 'absolute'; host.style.left = '-10000px'; host.style.top = '0';
          document.body.appendChild(host);
          var rid = 'maswadda-png-' + id;
          Promise.resolve()
            .then(function () { return mermaid.parse(source); })
            .then(function () { return mermaid.render(rid, source, host); })
            .then(function (result) {
              host.innerHTML = result.svg;
              var svg = host.querySelector('svg');
              if (!svg) { throw new Error('Mermaid produced no diagram.'); }
              var vb = svg.viewBox && svg.viewBox.baseVal;
              var rect = svg.getBoundingClientRect();
              var w = Math.max(1, Math.ceil(vb && vb.width ? vb.width : rect.width));
              var h = Math.max(1, Math.ceil(vb && vb.height ? vb.height : rect.height));
              svg.setAttribute('width', w); svg.setAttribute('height', h);
              svg.style.maxWidth = 'none';
              var xml = new XMLSerializer().serializeToString(svg);
              return new Promise(function (resolve, reject) {
                var img = new Image();
                img.onload = function () {
                  try {
                    var canvas = document.createElement('canvas');
                    canvas.width = Math.ceil(w * scale); canvas.height = Math.ceil(h * scale);
                    var ctx = canvas.getContext('2d');
                    ctx.scale(scale, scale);
                    ctx.drawImage(img, 0, 0, w, h);
                    resolve({ type: 'rendered', width: w, height: h, png: canvas.toDataURL('image/png') });
                  } catch (e) { reject(new Error('This diagram could not be turned into an image: ' + (e.message || e))); }
                };
                img.onerror = function () { reject(new Error('This diagram could not be turned into an image.')); };
                img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(xml);
              });
            })
            .then(function (message) { post(message); })
            .catch(function (e) {
              var stray = document.getElementById('d' + rid);
              if (stray) { stray.remove(); }
              post({ type: 'error', message: (e && (e.message || e.str)) || String(e) });
            })
            .finally(function () { host.remove(); });
        };
        """;

    private readonly MaswaddaStorageOptions _options;
    private readonly ILogger<MermaidRenderService> _logger;
    private readonly Dictionary<int, TaskCompletionSource<string>> _pending = [];
    private readonly LinkedList<(string Key, MermaidRenderResult Result)> _cache = new();
    private Task<CoreWebView2?>? _initialization;
    private CoreWebView2Controller? _controller;
    private int _nextId;
    private string? _unavailableReason;
    private bool _disposed;

    public MermaidRenderService(MaswaddaStorageOptions options, ILogger<MermaidRenderService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Renders <paramref name="source"/>; <paramref name="scale"/> is the PNG pixel density (2 = crisp at 200 %).</summary>
    public async Task<MermaidRenderResult> RenderAsync(string source, bool isDark, double scale = 2, CancellationToken ct = default)
    {
        string text = source ?? string.Empty;
        double safeScale = double.IsFinite(scale) ? Math.Clamp(scale, 1, 4) : 2;
        string key = $"{(isDark ? 'd' : 'l')}{safeScale:0.##}|{text}";
        if (TryGetCached(key, out MermaidRenderResult? cached))
        {
            return cached;
        }

        CoreWebView2? webView = await EnsureWebViewAsync();
        if (webView is null)
        {
            return MermaidRenderResult.Failure(_unavailableReason ?? "The Mermaid preview is not available.");
        }

        int id = ++_nextId;
        TaskCompletionSource<string> reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            string script = $"window.maswaddaRenderPng({id}, {JsonSerializer.Serialize(text)}, {(isDark ? "true" : "false")}, {safeScale.ToString(System.Globalization.CultureInfo.InvariantCulture)});";
            await webView.ExecuteScriptAsync(script);
            string json = await reply.Task.WaitAsync(RenderTimeout, ct);
            MermaidRenderResult result = ToResult(json);
            Remember(key, result);
            return result;
        }
        catch (TimeoutException)
        {
            return MermaidRenderResult.Failure("Rendering the diagram took too long.");
        }
        finally
        {
            _pending.Remove(id);
        }
    }

    private static MermaidRenderResult ToResult(string json)
    {
        MermaidRenderMessage message = MermaidElementCore.ParseRenderMessage(json);
        if (message.Kind != MermaidRenderMessageKind.Rendered)
        {
            return new MermaidRenderResult(null, 0, 0, message.Kind == MermaidRenderMessageKind.Unknown
                ? new MermaidRenderMessage(MermaidRenderMessageKind.Error, "The preview page sent an unexpected reply.", 0, 0, null)
                : message);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            string? png = doc.RootElement.TryGetProperty("png", out JsonElement value) ? value.GetString() : null;
            int comma = png?.IndexOf(',') ?? -1;
            if (png is null || comma < 0)
            {
                return MermaidRenderResult.Failure("The preview page returned no image.");
            }

            byte[] bytes = Convert.FromBase64String(png[(comma + 1)..]);
            BitmapImage image = new();
            using (MemoryStream stream = new(bytes))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }

            image.Freeze();
            return new MermaidRenderResult(image, message.Width, message.Height, message);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or NotSupportedException or IOException)
        {
            return MermaidRenderResult.Failure("The rendered diagram could not be decoded.");
        }
    }

    private Task<CoreWebView2?> EnsureWebViewAsync() => _initialization ??= InitializeAsync();

    private async Task<CoreWebView2?> InitializeAsync()
    {
        try
        {
            if (_disposed)
            {
                return null;
            }

            string script = Path.Combine(AppContext.BaseDirectory, MermaidElementCore.BundledScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(script))
            {
                _unavailableReason = "The bundled Mermaid script is missing from the app folder (Assets/Mermaid/mermaid.min.js).";
                return null;
            }

            Window? owner = System.Windows.Application.Current?.MainWindow;
            if (owner is null)
            {
                _unavailableReason = "The Mermaid preview starts once the main window is open.";
                _initialization = null;
                return null;
            }

            IntPtr hwnd = new WindowInteropHelper(owner).EnsureHandle();
            string userData = Path.Combine(_options.DataDirectory, "WebView2");
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userData);
            _controller = await environment.CreateCoreWebView2ControllerAsync(hwnd);
            _controller.IsVisible = false;
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, 1600, 1200);

            CoreWebView2 webView = _controller.CoreWebView2;
            webView.Settings.AreDevToolsEnabled = false;
            webView.Settings.AreDefaultContextMenusEnabled = false;
            webView.Settings.AreHostObjectsAllowed = false;
            webView.Settings.IsStatusBarEnabled = false;
            webView.Settings.IsWebMessageEnabled = true;
            webView.SetVirtualHostNameToFolderMapping(
                MermaidElementCore.AssetsVirtualHost,
                AppContext.BaseDirectory,
                CoreWebView2HostResourceAccessKind.DenyCors);
            webView.NewWindowRequested += (_, e) => e.Handled = true;
            webView.WebMessageReceived += OnWebMessageReceived;
            await webView.AddScriptToExecuteOnDocumentCreatedAsync(HelperScript);

            TaskCompletionSource<bool> loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNavigated(object? sender, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult(e.IsSuccess);
            webView.NavigationCompleted += OnNavigated;
            string page = new MermaidElementCore(new MermaidElementData { Source = string.Empty })
                .BuildPreviewHtml(new MermaidPreviewOptions(MermaidElementCore.BundledScriptUrl, IsDarkTheme: false));
            webView.NavigateToString(page);
            bool ok = await loaded.Task.WaitAsync(RenderTimeout);
            webView.NavigationCompleted -= OnNavigated;
            if (!ok)
            {
                _unavailableReason = "The Mermaid preview page could not be loaded.";
                return null;
            }

            return webView;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _unavailableReason = "The Mermaid preview needs the Microsoft Edge WebView2 Runtime, which is not installed.";
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The Mermaid renderer could not start.");
            _unavailableReason = "The Mermaid preview could not start: " + ex.Message;
            return null;
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try
        {
            json = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("id", out JsonElement idElement) &&
                idElement.TryGetInt32(out int id) &&
                _pending.TryGetValue(id, out TaskCompletionSource<string>? reply))
            {
                reply.TrySetResult(json);
            }
        }
        catch (JsonException)
        {
            // Messages without an id come from the page's own initial render: ignored.
        }
    }

    private bool TryGetCached(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MermaidRenderResult? result)
    {
        for (LinkedListNode<(string Key, MermaidRenderResult Result)>? node = _cache.First; node is not null; node = node.Next)
        {
            if (node.Value.Key == key)
            {
                _cache.Remove(node);
                _cache.AddFirst(node);
                result = node.Value.Result;
                return true;
            }
        }

        result = null;
        return false;
    }

    private void Remember(string key, MermaidRenderResult result)
    {
        if (!result.IsSuccess && result.Message.Line is null)
        {
            return; // transient failures are retried next time
        }

        _cache.AddFirst((key, result));
        while (_cache.Count > CacheSize)
        {
            _cache.RemoveLast();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (TaskCompletionSource<string> reply in _pending.Values)
        {
            reply.TrySetCanceled();
        }

        _pending.Clear();
        try
        {
            _controller?.Close();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignored error while closing the Mermaid renderer.");
        }

        _controller = null;
    }
}
