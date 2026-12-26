using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Web;
using Maswadda.Tests.TestDoubles;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Link page previews: the HTML parser on recorded pages, the HTTP fetcher and vault cache through a recorded handler
/// (no real network), and the Link card (fetch only on create / URL edit / Refresh, cache on load, offline errors).
/// </summary>
public sealed class LinkPreviewTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01];

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaLinkTests_{Guid.NewGuid():N}");

    public LinkPreviewTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    // ------------------------------------------------------------------ parser (recorded pages)

    [Fact]
    public void Parser_OpenGraphArticle_PrefersOgTags_ResolvesAgainstBase_AndRanksBitmapIconsFirst()
    {
        LinkPageMetadata page = LinkPageParser.Parse(Fixture("opengraph-article.html"), new Uri("https://news.example.com/world/rivers-and-cities"));

        Assert.Equal("Rivers & Cities: How Water Shapes Urban Life", page.Title);
        Assert.Equal("A long read on rivers, bridges and the people who live by them – with maps.", page.Description);
        Assert.Equal("Example News", page.SiteName);
        Assert.Equal("https://news.example.com/images/rivers-hero.jpg?w=1200", page.ImageUrl);
        Assert.Equal("https://news.example.com/world/rivers-and-cities", page.CanonicalUrl);

        // PNG icons first (32 px before 16 px), then apple-touch, then the SVG; mask-icon never; /favicon.ico last.
        Assert.Equal(
            [
                "https://news.example.com/favicon-32x32.png",
                "https://news.example.com/favicon-16x16.png",
                "https://news.example.com/apple-touch-icon.png",
                "https://news.example.com/favicon.svg",
                "https://news.example.com/favicon.ico"
            ],
            page.FaviconUrls);
    }

    [Fact]
    public void Parser_TwitterCardsInArabic_DecodesEntities_AndHandlesProtocolRelativeImages()
    {
        LinkPageMetadata page = LinkPageParser.Parse(Fixture("twitter-arabic.html"), new Uri("https://blog.example.org/coffee/guide"));

        Assert.Equal("دليل القهوة العربية", page.Title);
        Assert.Equal("تاريخ القهوة وطرق تحضيرها \"بالهيل\".", page.Description);
        Assert.Equal("مدونة القهوة", page.SiteName);
        Assert.Equal("https://cdn.example.org/img/coffee.png", page.ImageUrl);
        Assert.Equal("https://blog.example.org/coffee/favicon.ico", page.FaviconUrls[0]);
        Assert.Equal("https://blog.example.org/favicon.ico", page.FaviconUrls[^1]);
    }

    [Fact]
    public void Parser_PlainPage_FallsBackToTheTitleTag_AndTheSiteFavicon()
    {
        LinkPageMetadata page = LinkPageParser.Parse(Fixture("plain-title.html"), new Uri("http://example.com/"));

        Assert.Equal("Example Domain", page.Title);
        Assert.Null(page.Description);
        Assert.Null(page.ImageUrl);
        Assert.Equal(["http://example.com/favicon.ico"], page.FaviconUrls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<<<not html at all>>>")]
    [InlineData("<meta property=\"og:title\" content=\"\"><title></title>")]
    [InlineData("<meta property=og:image content=javascript:alert(1)>")]
    public void Parser_NeverThrows_AndIgnoresEmptyOrUnsafeValues(string html)
    {
        LinkPageMetadata page = LinkPageParser.Parse(html, new Uri("https://x.test/a"));
        Assert.Null(page.Title);
        Assert.Null(page.ImageUrl);
        Assert.Equal("https://x.test/favicon.ico", page.FaviconUrls.Single());
    }

    [Fact]
    public void Parser_SniffsDeclaredCharsets()
    {
        Assert.Equal("windows-1256", LinkPageParser.SniffCharset("<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1256\">"));
        Assert.Equal("utf-8", LinkPageParser.SniffCharset("<meta charset=\"utf-8\">"));
        Assert.Null(LinkPageParser.SniffCharset("<title>none</title>"));
    }

    // ------------------------------------------------------------------ fetcher + vault cache (recorded responses)

    [Fact]
    public async Task Fetch_StoresTitleDescriptionFaviconAndImage_InTheVaultCache()
    {
        var handler = new RecordedHandler()
            .Html("https://news.example.com/world/rivers-and-cities", Fixture("opengraph-article.html"))
            .Bytes("https://news.example.com/favicon-32x32.png", "image/png", Png)
            .Bytes("https://news.example.com/images/rivers-hero.jpg?w=1200", "image/jpeg", Jpeg);
        using HttpLinkPreviewService service = Service(handler);

        LinkPreview preview = await service.FetchAsync("https://news.example.com/world/rivers-and-cities");

        Assert.Equal("Rivers & Cities: How Water Shapes Urban Life", preview.Title);
        Assert.Equal("Example News", preview.SiteName);
        Assert.Equal("https://news.example.com/favicon-32x32.png", preview.FaviconUrl);
        Assert.EndsWith("favicon.png", preview.FaviconFile);
        Assert.EndsWith("image.jpg", preview.ImageFile);
        Assert.True(File.Exists(preview.FaviconFile));
        Assert.StartsWith(Path.Combine(_root, "Data", "Vault", HttpLinkPreviewService.CacheFolderName), preview.ImageFile);

        // The cache answers without the network.
        handler.Clear();
        LinkPreview? cached = service.TryLoadCached("https://news.example.com/world/rivers-and-cities");
        Assert.NotNull(cached);
        Assert.Equal(preview.Title, cached!.Title);
        Assert.Equal(preview.ImageFile, cached.ImageFile);
        Assert.Null(service.TryLoadCached("https://never-fetched.example.com/"));
    }

    [Fact]
    public async Task Fetch_SkipsSvgAndBrokenIcons_RefreshReplacesTheCache_AndDirectImagesPreviewThemselves()
    {
        var handler = new RecordedHandler()
            .Html("https://site.test/", "<title>One</title><link rel=icon href=/a.svg type=image/svg+xml><link rel=icon href=/missing.png>")
            .Bytes("https://site.test/a.svg", "image/svg+xml", Encoding.UTF8.GetBytes("<svg/>"))
            .Bytes("https://site.test/favicon.ico", "image/x-icon", [0, 0, 1, 0, 1, 0]);
        using HttpLinkPreviewService service = Service(handler);

        LinkPreview first = await service.FetchAsync("https://site.test/");
        Assert.Equal("https://site.test/favicon.ico", first.FaviconUrl);
        Assert.EndsWith("favicon.ico", first.FaviconFile);

        handler.Html("https://site.test/", "<title>Two</title>");
        LinkPreview second = await service.FetchAsync("https://site.test/");
        Assert.Equal("Two", second.Title);
        Assert.Equal("Two", service.TryLoadCached("https://site.test/")!.Title);

        handler.Bytes("https://img.test/cat.png", "image/png", Png);
        LinkPreview image = await service.FetchAsync("https://img.test/cat.png");
        Assert.Equal("cat.png", image.Title);
        Assert.EndsWith("image.png", image.ImageFile);
    }

    [Fact]
    public async Task Fetch_ExplainsFailures_InPlainLanguage()
    {
        var offlineHandler = new RecordedHandler().Throw("https://down.test/", new HttpRequestException("no route", new SocketException((int)SocketError.NetworkUnreachable)));
        using (HttpLinkPreviewService offline = Service(offlineHandler, networkAvailable: false))
        {
            LinkPreviewException ex = await Assert.ThrowsAsync<LinkPreviewException>(() => offline.FetchAsync("https://down.test/"));
            Assert.Equal(LinkPreviewFailure.Offline, ex.Failure);
            Assert.Contains("offline", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        var handler = new RecordedHandler()
            .Throw("https://nowhere.test/", new HttpRequestException("dns", new SocketException((int)SocketError.HostNotFound)))
            .Status("https://gone.test/", HttpStatusCode.NotFound)
            .Throw("https://slow.test/", new TaskCanceledException("timeout"));
        using HttpLinkPreviewService service = Service(handler);

        LinkPreviewException dns = await Assert.ThrowsAsync<LinkPreviewException>(() => service.FetchAsync("https://nowhere.test/"));
        Assert.Equal(LinkPreviewFailure.Offline, dns.Failure);
        Assert.Contains("DNS", dns.Message);

        LinkPreviewException notFound = await Assert.ThrowsAsync<LinkPreviewException>(() => service.FetchAsync("https://gone.test/"));
        Assert.Equal(LinkPreviewFailure.HttpError, notFound.Failure);
        Assert.Contains("404", notFound.Message);

        LinkPreviewException slow = await Assert.ThrowsAsync<LinkPreviewException>(() => service.FetchAsync("https://slow.test/"));
        Assert.Equal(LinkPreviewFailure.Timeout, slow.Failure);

        LinkPreviewException bad = await Assert.ThrowsAsync<LinkPreviewException>(() => service.FetchAsync("ftp://files.test/x"));
        Assert.Equal(LinkPreviewFailure.InvalidUrl, bad.Failure);
        Assert.Null(service.TryLoadCached("https://gone.test/"));
    }

    // ------------------------------------------------------------------ the Link card

    [Fact]
    public async Task Card_FetchesOnlyWhenAsked_ReadsTheCacheOnLoad_AndAdoptsThePageTitle()
    {
        var previews = new FakeLinkPreviews();
        previews.Cached["https://cached.test/"] = new LinkPreview { Url = "https://cached.test/", Title = "From cache", FetchedAt = DateTimeOffset.UtcNow };
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(linkPreviews: previews);
        await fixture.LoadPadAsync("Links", Link("https://cached.test/", "cached.test"), Link("https://plain.test/", "plain.test"));

        // Loading a pad never touches the network: cached cards show their preview, others offer "Fetch preview".
        Assert.Equal(0, previews.FetchCount);
        LinkElementViewModel cached = Card(fixture, "https://cached.test/");
        LinkElementViewModel plain = Card(fixture, "https://plain.test/");
        await Eventually.TrueAsync(() => cached.HasPreview); // the saved preview is read in the background
        Assert.Equal("From cache", cached.PageTitle);
        Assert.True(plain.ShowEmptyHint);

        // Refresh (the user's action) fetches; the auto title (the host) follows the page title and is saved.
        previews.Next = url => new LinkPreview { Url = url, Title = "Plain Site", Description = "About plain", FetchedAt = DateTimeOffset.UtcNow };
        await plain.RefreshPreviewAsync();
        Assert.Equal(1, previews.FetchCount);
        Assert.Equal("Plain Site", plain.PageTitle);
        Assert.Equal("About plain", plain.PageDescription);
        Assert.Equal("Plain Site", plain.Title);
        Assert.Equal("Plain Site", (await fixture.Items.GetByIdAsync(plain.Id))!.Title);

        // A title the user typed is never replaced.
        plain.Title = "My name for it";
        await fixture.Board.SaveItemTitleAsync(plain);
        previews.Next = url => new LinkPreview { Url = url, Title = "Renamed Upstream", FetchedAt = DateTimeOffset.UtcNow };
        await plain.RefreshPreviewAsync();
        Assert.Equal("My name for it", plain.Title);
        Assert.Equal("Renamed Upstream", plain.PageTitle);
    }

    [Fact]
    public async Task Card_ShowsOfflineErrors_AndEditUrlSavesThenFetchesTheNewPage()
    {
        var previews = new FakeLinkPreviews
        {
            Next = _ => throw new LinkPreviewException(LinkPreviewFailure.Offline, "You are offline: no network connection. Connect, then press Refresh.")
        };
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(linkPreviews: previews);
        await fixture.LoadPadAsync("Links", Link("https://old.test/", "old.test"));
        LinkElementViewModel link = Card(fixture, "https://old.test/");

        // The page tells its own trouble in the card, so only the other views add a message.
        await link.RefreshPreviewAsync();
        Assert.DoesNotContain("Link Preview", fixture.Notifications.Published);
        await link.SetViewAsync(LinkView.Summary);
        await link.RefreshPreviewAsync();
        Assert.True(link.HasPreviewError);
        Assert.Contains("offline", link.PreviewError, StringComparison.OrdinalIgnoreCase);
        Assert.False(link.IsFetching);
        Assert.Contains("Link Preview", fixture.Notifications.Published);

        // Edit URL: Enter (CommitEditsAsync) normalizes, saves, clears the old preview and fetches the new page.
        previews.Next = url => new LinkPreview { Url = url, Title = "New Page", FetchedAt = DateTimeOffset.UtcNow };
        link.EditUrlCommand.Execute(null);
        Assert.True(link.IsEditing);
        link.EditableUrl = "new.test/path";
        await link.CommitEditsAsync();
        Assert.False(link.IsEditing);
        Assert.Equal("https://new.test/path", link.Url);
        Assert.Equal("https://new.test/path", (await fixture.Items.GetByIdAsync(link.Id))!.TextContent);
        Assert.Equal("https://new.test/path", previews.LastUrl);
        Assert.Equal("New Page", link.PageTitle);
        Assert.False(link.HasPreviewError);

        // Something that is not a web address is refused and the link stays as it was.
        link.EditUrlCommand.Execute(null);
        link.EditableUrl = "javascript:alert(1)";
        await link.CommitEditsAsync();
        Assert.Equal("https://new.test/path", link.Url);
        Assert.Contains("Edit URL", fixture.Notifications.Published);
    }

    [Fact]
    public async Task Card_Actions_EditUrl_Refresh_OpenInBrowser()
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(linkPreviews: new FakeLinkPreviews());
        await fixture.LoadPadAsync("Links", Link("https://a.test/", "a.test"));
        LinkElementViewModel link = Card(fixture, "https://a.test/");
        ElementActionContext context = fixture.Board.CreateActionContext();

        IReadOnlyList<ActionDescriptor> menu = link.GetActions(context, ActionPlacement.ContextMenu);
        // Edit is an in-place (popover) action; Open is in the context menu.
        Assert.Equal("Edit URL", link.GetActions(context, ActionPlacement.Popover).Single(a => a.Id == "card.edit").Label);
        Assert.DoesNotContain(menu, a => a.Id == "card.edit");
        Assert.Equal("Open in Browser", menu.Single(a => a.Id == "card.openExternal").Label);
        Assert.Contains(link.GetActions(context, ActionPlacement.Popover), a => a.Id == "link.refresh");
    }

    [Fact]
    public async Task Card_ArabicPagesReadFromTheRight()
    {
        var previews = new FakeLinkPreviews();
        previews.Cached["https://ar.test/"] = new LinkPreview { Url = "https://ar.test/", Title = "دليل القهوة", Description = "طرق تحضيرها \"بالهيل\"." };
        previews.Cached["https://en.test/"] = new LinkPreview { Url = "https://en.test/", Title = "Coffee guide", Description = "Ways to make it." };
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync(linkPreviews: previews);
        await fixture.LoadPadAsync("Links", Link("https://ar.test/", "a"), Link("https://en.test/", "b"));

        await Eventually.TrueAsync(() => Card(fixture, "https://ar.test/").HasPreview && Card(fixture, "https://en.test/").HasPreview);
        Assert.Equal(FlowDirection.RightToLeft, Card(fixture, "https://ar.test/").PageDirection);
        Assert.Equal(FlowDirection.LeftToRight, Card(fixture, "https://en.test/").PageDirection);
    }

    // ------------------------------------------------------------------ the three views

    [Theory]
    [InlineData(null, LinkView.Page)]
    [InlineData("""{"linkLivePage":true}""", LinkView.Page)]
    [InlineData("""{"linkLivePage":true,"linkView":"summary"}""", LinkView.Page)]
    [InlineData("""{"linkView":"reader"}""", LinkView.Reader)]
    [InlineData("""{"linkView":"Summary"}""", LinkView.Summary)]
    [InlineData("""{"linkView":"something newer"}""", LinkView.Page)]
    public void View_ComesFromTheCard_AndIsThePageWithoutAChoice(string? metadata, LinkView expected) =>
        Assert.Equal(expected, LinkViews.Of(CardMetadata.Parse(metadata)));

    [Fact]
    public async Task View_IsChosenInOneUndoStep_AndKept()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Links");
        await h.Items.SaveAsync(Link("https://a.test/", "a.test")(pad.Id));
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        LinkElementViewModel link = Shown();
        Assert.True(link.ShowsPage);

        ActionDescriptor show = link.GetActions(((IElementHost)h.Board).CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Id == "link.view");
        Assert.Equal(["Page", "Reader", "Summary"], show.Children.Select(c => c.Label));
        Assert.Equal([true, false, false], show.Children.Select(c => c.IsChecked));

        await ((AsyncRelayCommand<string>)link.SetViewCommand).ExecuteAsync("summary");
        Assert.True(link.ShowsSummary);
        Assert.Equal(LinkView.Summary, LinkViews.Of(CardMetadata.Parse((await h.Items.GetByIdAsync(link.Id))!.Metadata)));

        Assert.True(await h.Board.UndoAsync());
        Assert.True(Shown().ShowsPage);
        Assert.True(await h.Board.RedoAsync());
        Assert.True(Shown().ShowsSummary);

        LinkElementViewModel Shown() => h.Board.Items.OfType<LinkElementViewModel>().Single();
    }

    [Fact]
    public async Task Reader_IsKeptWithThePage_AndReadWithoutTheNetwork()
    {
        const string Url = "https://town.test/old";
        var handler = new RecordedHandler().Html(Url, LinkSite.Article);
        using HttpLinkPreviewService service = Service(handler);
        Assert.Null(service.TryLoadReader(Url));

        await service.FetchAsync(Url);
        Assert.StartsWith("# Rivers \\& cities", service.TryLoadReader(Url), StringComparison.Ordinal);

        // What the browser saw is newer, and a download that has only the scripts of a page does not replace it.
        service.KeepReader(Url, "<main><h1>Made by script</h1></main>", new Uri(Url));
        service.KeepPagePicture(Url, Jpeg);
        handler.Html(Url, "<title>App</title><div id='app'>Loading</div>");
        await service.FetchAsync(Url);
        using HttpLinkPreviewService later = Service(new RecordedHandler(), networkAvailable: false);
        Assert.Equal("# Made by script", later.TryLoadReader(Url));
        Assert.Equal(Jpeg, later.TryLoadPagePicture(Url));
        Assert.Null(later.KeepReader(Url, "<body></body>", new Uri(Url)));
        Assert.Equal("# Made by script", later.TryLoadReader(Url));
    }

    [Fact]
    public async Task ReaderPictures_AreKept_ButAPageOnTheWebCannotAskThisNetwork()
    {
        const string Url = "https://town.test/old";
        const string Picture = "https://pictures.test/a.png";
        var handler = new RecordedHandler().Bytes(Picture, "image/png", Png).Bytes("http://192.168.1.1/a.png", "image/png", Png).Bytes("http://localhost:8080/a.png", "image/png", Png);
        using HttpLinkPreviewService service = Service(handler);

        string file = Assert.IsType<string>(await service.ReaderPictureAsync(Url, Picture));
        Assert.Equal(Png, await File.ReadAllBytesAsync(file));
        handler.Clear();
        Assert.Equal(file, await service.ReaderPictureAsync(Url, Picture));

        handler.Bytes("http://192.168.1.1/a.png", "image/png", Png).Bytes("http://localhost:8080/a.png", "image/png", Png);
        Assert.Null(await service.ReaderPictureAsync(Url, "http://192.168.1.1/a.png"));
        Assert.Null(await service.ReaderPictureAsync(Url, "http://localhost:8080/a.png"));
        Assert.Null(await service.ReaderPictureAsync(Url, "file:///c:/a.png"));
        Assert.NotNull(await service.ReaderPictureAsync("http://localhost:8080/page", "http://localhost:8080/a.png"));
    }

    /// <summary>Without the Windows SDK projection the live page threw while WPF measured the card, so it stayed empty.</summary>
    [Fact]
    public void LivePage_TheAppBringsWhatTheBrowserControlNeedsToDraw()
    {
        string platform = typeof(CardWebView).Assembly.GetCustomAttribute<TargetPlatformAttribute>()!.PlatformName;
        Assert.StartsWith("Windows10.0.", platform);

        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(() => new WebView2CompositionControl().Measure(new Size(300, 200))));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static Func<Guid, CanvasItem> Link(string url, string title) => boardId =>
        CanvasItem.Create(boardId, CanvasItemType.Link, title, CanvasRect.Create(0, 0, 340, 280), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: url);

    private static LinkElementViewModel Card(SqliteBoardFixture fixture, string url) =>
        Assert.IsType<LinkElementViewModel>(fixture.Board.Items.Single(i => i.TextContent == url));

    private HttpLinkPreviewService Service(RecordedHandler handler, bool networkAvailable = true) =>
        new(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") }, handler, isNetworkAvailable: () => networkAvailable);

    private static string Fixture(string name) => File.ReadAllText(RepoPaths.Fixture("LinkPages/" + name));

    /// <summary>Serves recorded responses by URL; anything else is a 404. Never touches the network.</summary>
    private sealed class RecordedHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

        public RecordedHandler Html(string url, string html) =>
            Add(url, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") });

        public RecordedHandler Bytes(string url, string mediaType, byte[] bytes) =>
            Add(url, () =>
            {
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

        public RecordedHandler Status(string url, HttpStatusCode status) =>
            Add(url, () => new HttpResponseMessage(status) { ReasonPhrase = status.ToString(), Content = new StringContent(string.Empty) });

        public RecordedHandler Throw(string url, Exception error) => Add(url, () => throw error);

        public void Clear() => _routes.Clear();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            HttpResponseMessage response = _routes.TryGetValue(url, out Func<HttpResponseMessage>? route)
                ? route()
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) };
            response.RequestMessage = request;
            return Task.FromResult(response);
        }

        private RecordedHandler Add(string url, Func<HttpResponseMessage> route)
        {
            _routes[url] = route;
            return this;
        }
    }

    private sealed class FakeLinkPreviews : ILinkPreviewService
    {
        public Dictionary<string, LinkPreview> Cached { get; } = new(StringComparer.Ordinal);

        public Func<string, LinkPreview> Next { get; set; } = url => new LinkPreview { Url = url, Title = url, FetchedAt = DateTimeOffset.UtcNow };

        public int FetchCount { get; private set; }

        public string? LastUrl { get; private set; }

        public LinkPreview? TryLoadCached(string url) => Cached.GetValueOrDefault(url);

        public Task<LinkPreview> FetchAsync(string url, CancellationToken ct = default)
        {
            FetchCount++;
            LastUrl = url;
            return Task.FromResult(Next(url));
        }
    }
}
