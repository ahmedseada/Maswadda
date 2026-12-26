using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Maswadda.Tests.Elements;

/// <summary>A small web site on this computer, for tests of Link cards. It never leaves the computer.</summary>
internal sealed class LinkSite : IDisposable
{
    private const string Head = "<!doctype html><html lang='en'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width'>";

    public const string Article = Head + """
        <title>Rivers and cities</title><meta property="og:title" content="Rivers and cities"><meta property="og:description" content="How water shapes a town.">
        <meta property="og:image" content="/picture.png"><style>body{font:16px sans-serif;margin:16px;background:#fff;color:#222}nav{background:#eee}</style></head>
        <body><nav><a href="/">Home</a> <a href="/shop">Shop</a></nav>
        <main><h1>Rivers &amp; cities</h1>
        <p>Every old town stands at a <strong>river</strong>, and the <a href="/bridges?a=1&amp;b=2">bridges</a> came <em>later</em>. Water rose 1<sup>2</sup> m.</p>
        <figure><img src="/picture.png" alt="A bridge" width="400" height="200"><figcaption>The old bridge</figcaption></figure>
        <h2>What a river gives</h2><ul><li>Water<ul><li>to drink</li><li>to wash</li></ul></li><li>A road</li></ul>
        <ol start="3"><li>Third</li><li>Fourth</li></ol>
        <blockquote><p>No river, no town.</p></blockquote>
        <div style="display:none">hidden words</div><div class="cookie-banner">Accept cookies</div>
        <script>document.write('')</script></main><footer>Copyright</footer></body></html>
        """;

    public const string Script = Head + """
        <title>Built by script</title></head><body><div id="app"></div>
        <script>setTimeout(() => { app.innerHTML = '<main><h1>Made here</h1><p>This text did not come from the server.</p></main>'; }, 200);</script></body></html>
        """;

    public const string Arabic = """
        <!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><title>دليل القهوة</title><meta name="description" content="طرق تحضيرها بالهيل"></head>
        <body><main><h1>دليل القهوة</h1><p>تُحمَّص الحبوب ثم تُطحن، ويُضاف <strong>الهيل</strong> قبل الغليان.</p>
        <ul><li>قهوة خفيفة</li><li>قهوة ثقيلة</li></ul><table><tr><th>النوع</th><th>الدقائق</th></tr><tr><td>خفيفة</td><td>٣</td></tr></table>
        <pre><code class="language-bash">brew --minutes 3</code></pre></main></body></html>
        """;

    public const string Tables = Head + """
        <title>Tables and code</title></head><body><article><h1>Tables and code</h1>
        <table><caption>Speeds</caption><thead><tr><th>Name</th><th>Value</th><th>Unit</th></tr></thead>
        <tbody><tr><td rowspan="2">Train</td><td>300</td><td>km/h</td></tr><tr><td>83</td><td>m/s</td></tr><tr><td colspan="2">a | b</td><td>*</td></tr></tbody></table>
        <pre><code class="hljs language-csharp">var x = 1;
        if (x &lt; 2)
        {
            return "`a`";
        }</code></pre><p>Call <code>List&lt;int&gt;</code> once. 5 &gt; 3 * 1_000</p></article></body></html>
        """;

    public const string PopUps = Head + """
        <title>Pop-ups</title></head><body><button id="b" onclick="window.open('/other')">open</button>
        <video id="v" autoplay muted loop src="/film.mp4"></video><a id="d" href="/file.zip" download>get</a>
        <script>
        window.open('/ad'); alert('hello'); location.assign('mailto:a@b.c');
        const f = document.createElement('a'); f.href = '/file.zip'; f.download = 'x'; f.click();
        navigator.geolocation.getCurrentPosition(() => document.title = 'located', e => document.title = 'refused ' + e.code);
        </script></body></html>
        """;

    private readonly HttpListener _listener = new();

    public LinkSite()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Root = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }

        _listener.Prefixes.Add(Root);
        _listener.Start();
        _ = ServeAsync();
    }

    public string Root { get; }

    public ConcurrentQueue<string> Asked { get; } = [];

    /// <summary>More pages, by path without the first slash.</summary>
    public ConcurrentDictionary<string, string> Pages { get; } = new()
    {
        ["article"] = Article, ["script"] = Script, ["arabic"] = Arabic, ["tables"] = Tables, ["popups"] = PopUps
    };

    public byte[] Picture { get; set; } = [];

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        string path = context.Request.Url!.AbsolutePath.TrimStart('/');
        Asked.Enqueue(path);
        try
        {
            if (path == "never")
            {
                return; // the connection stays open without an answer
            }

            if (path == "slow")
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
            }

            byte[]? body = path switch
            {
                "picture.png" => Picture,
                "file.zip" => [0x50, 0x4B, 3, 4],
                "slow" => Encoding.UTF8.GetBytes(Article),
                _ => Pages.TryGetValue(path, out string? page) ? Encoding.UTF8.GetBytes(page) : null
            };
            context.Response.StatusCode = body is null ? 404 : 200;
            context.Response.ContentType = path switch { "picture.png" => "image/png", "file.zip" => "application/zip", _ => "text/html; charset=utf-8" };
            await context.Response.OutputStream.WriteAsync(body ?? Encoding.UTF8.GetBytes("<h1>nothing here</h1>"));
            context.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            // The browser went away.
        }
    }
}
