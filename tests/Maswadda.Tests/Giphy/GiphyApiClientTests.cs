using System.Net;
using Maswadda.Application.Giphy;
using Maswadda.Infrastructure.Giphy;
using Xunit;

namespace Maswadda.Tests.Giphy;

public sealed class GiphyApiClientTests
{
    private static GiphyApiClient CreateClient(FakeGiphyHttpHandler handler, string? key = "test-key-123") =>
        new(new FakeGiphyKeyStore(key), handler: handler);

    [Fact]
    public async Task SearchGifs_SendsPhraseRatingLanguageAndPaging_AndParsesRecordedResponse()
    {
        var handler = new FakeGiphyHttpHandler().Json("/v1/gifs/search", GiphyFixtures.Read("gifs-search.json"));
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.Gif, "  happy dance ", 0, 24, "PG-13", "ar"));

        Assert.True(result.IsSuccess);
        Uri request = Assert.Single(handler.Requests);
        Assert.Equal("api.giphy.com", request.Host);
        Assert.Equal("/v1/gifs/search", request.AbsolutePath);
        Assert.Contains("q=happy%20dance", request.Query);
        Assert.Contains("api_key=test-key-123", request.Query);
        Assert.Contains("rating=pg-13", request.Query);
        Assert.Contains("lang=ar", request.Query);
        Assert.Contains("limit=24", request.Query);
        Assert.Contains("offset=0", request.Query);

        GiphyPage page = result.Value!;
        Assert.Equal(2, page.Items.Count); // the entry without an id is skipped
        Assert.Equal(3421, page.TotalCount);
        Assert.True(page.HasMore(new GiphyQuery(GiphyMediaKind.Gif, "happy dance")));

        GiphyItem first = page.Items[0];
        Assert.Equal("l0MYt5jPR6QX5pnqM", first.Id);
        Assert.Equal(GiphyMediaKind.Gif, first.Kind);
        Assert.Equal("Happy Dance GIF by Dancing Cat", first.Title);
        Assert.Equal("dancingcat", first.Username);
        Assert.Equal("https://giphy.com/gifs/happy-dance-l0MYt5jPR6QX5pnqM", first.PageUrl!.ToString());
        Assert.False(first.HasSound);

        GiphyRendition small = first.Find("fixed_width_small", GiphyMediaFormat.Gif)!;
        Assert.Equal(100, small.Width);
        Assert.Equal(56, small.Height);
        Assert.Equal(110000, small.SizeBytes);
        Assert.NotNull(first.Find("original_mp4", GiphyMediaFormat.Mp4));
        Assert.Null(first.Find("480w_still", GiphyMediaFormat.Gif)); // stills are not animations
        Assert.Null(first.Find("preview_webp", GiphyMediaFormat.Gif)); // a WebP "url" is not a GIF

        Assert.Equal("Confetti celebration", page.Items[1].DisplayTitle); // empty title falls back to alt text
    }

    [Fact]
    public async Task TrendingStickers_UsesStickersEndpointWithoutPhraseOrLanguage()
    {
        var handler = new FakeGiphyHttpHandler().Json("/v1/stickers/trending", GiphyFixtures.Read("stickers-trending.json"));
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.Sticker, null, Offset: 48));

        Assert.True(result.IsSuccess);
        Uri request = Assert.Single(handler.Requests);
        Assert.Equal("/v1/stickers/trending", request.AbsolutePath);
        Assert.DoesNotContain("q=", request.Query);
        Assert.DoesNotContain("lang=", request.Query);
        Assert.Contains("offset=48", request.Query);
        Assert.Contains("rating=pg", request.Query);
        GiphyItem sticker = Assert.Single(result.Value!.Items);
        Assert.Equal(GiphyMediaKind.Sticker, sticker.Kind);
        Assert.Equal("stickerstudio", sticker.Username);
        Assert.False(result.Value.HasMore(new GiphyQuery(GiphyMediaKind.Sticker, null)));
    }

    [Fact]
    public async Task MissingKey_ExplainsHowToGetOne_WithoutCallingGiphy()
    {
        var handler = new FakeGiphyHttpHandler();
        using GiphyApiClient client = CreateClient(handler, key: null);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.Gif, "cat"));

        Assert.Equal(GiphyStatus.MissingKey, result.Status);
        Assert.Contains("developers.giphy.com", result.Message);
        Assert.Contains("paste it", result.Message);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "error-403.json", GiphyStatus.InvalidKey)]
    [InlineData(HttpStatusCode.Unauthorized, "error-403.json", GiphyStatus.InvalidKey)]
    [InlineData(HttpStatusCode.TooManyRequests, "error-429.json", GiphyStatus.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, "error-429.json", GiphyStatus.Failed)]
    public async Task HttpErrors_MapToClearStatuses(HttpStatusCode status, string fixture, GiphyStatus expected)
    {
        var handler = new FakeGiphyHttpHandler().Json("/v1/gifs/", GiphyFixtures.Read(fixture), status);
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.Gif, "cat"));

        Assert.Equal(expected, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        if (expected == GiphyStatus.Failed)
        {
            Assert.Contains("502", result.Message);
        }
    }

    [Fact]
    public async Task NetworkFailure_ReturnsOfflineMessage()
    {
        var handler = new FakeGiphyHttpHandler { ThrowNetworkError = true };
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.Gif, "cat"));

        Assert.Equal(GiphyStatus.NetworkError, result.Status);
        Assert.Equal(GiphyMessages.NetworkError, result.Message);
    }

    [Fact]
    public async Task VideoSticker_UsesClipsWithMp4AssetsWhenTheKeyIsApproved()
    {
        var handler = new FakeGiphyHttpHandler().Json("/v1/clips/search", GiphyFixtures.Read("clips-search.json"));
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.VideoSticker, "this is fine"));

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.Notice);
        GiphyItem clip = Assert.Single(result.Value.Items);
        Assert.True(clip.IsClip);
        Assert.True(clip.HasSound);
        Assert.Equal(GiphyMediaKind.VideoSticker, clip.Kind);
        Assert.Equal(4.2, clip.DurationSeconds!.Value, 3);
        GiphyRendition p480 = clip.Find("video_480p", GiphyMediaFormat.Mp4)!;
        Assert.Equal(854, p480.Width);
        Assert.Equal(480, p480.Height);
    }

    [Fact]
    public async Task VideoSticker_FallsBackToSilentGifMp4s_WhenClipsAreNotApproved_AndRemembersIt()
    {
        var handler = new FakeGiphyHttpHandler()
            .Json("/v1/clips/", GiphyFixtures.Read("error-403.json"), HttpStatusCode.Forbidden)
            .Json("/v1/gifs/search", GiphyFixtures.Read("gifs-search.json"));
        using GiphyApiClient client = CreateClient(handler);
        var query = new GiphyQuery(GiphyMediaKind.VideoSticker, "party");

        GiphyResult<GiphyPage> first = await client.GetPageAsync(query);
        GiphyResult<GiphyPage> second = await client.GetPageAsync(query with { Offset = 24 });

        Assert.True(first.IsSuccess);
        Assert.Equal(GiphyMessages.ClipsNotApproved, first.Value!.Notice);
        Assert.All(first.Value.Items, i => Assert.Equal(GiphyMediaKind.VideoSticker, i.Kind));
        Assert.All(first.Value.Items, i => Assert.False(i.HasSound));
        Assert.True(second.IsSuccess);
        Assert.Equal(1, handler.CountRequests("/v1/clips/")); // not retried once refused
        Assert.Equal(2, handler.CountRequests("/v1/gifs/search"));
    }

    [Fact]
    public async Task VideoSticker_WithARejectedKey_ReportsInvalidKey()
    {
        var handler = new FakeGiphyHttpHandler()
            .Json("/v1/clips/", GiphyFixtures.Read("error-403.json"), HttpStatusCode.Forbidden)
            .Json("/v1/gifs/", GiphyFixtures.Read("error-403.json"), HttpStatusCode.Forbidden);
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<GiphyPage> result = await client.GetPageAsync(new GiphyQuery(GiphyMediaKind.VideoSticker, "party"));

        Assert.Equal(GiphyStatus.InvalidKey, result.Status);
        Assert.Equal(GiphyMessages.InvalidKey, result.Message);
    }

    [Fact]
    public async Task Download_ReturnsBytes_AndRefusesOtherHostsAndOversizedFiles()
    {
        byte[] gif = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 1, 2, 3, 4];
        var handler = new FakeGiphyHttpHandler().Bytes("/media/", gif);
        using GiphyApiClient client = CreateClient(handler);

        GiphyResult<byte[]> ok = await client.DownloadAsync(new Uri("https://media2.giphy.com/media/x/giphy.gif"), 1024);
        GiphyResult<byte[]> otherHost = await client.DownloadAsync(new Uri("https://evil.example.com/media/x.gif"), 1024);
        GiphyResult<byte[]> plainHttp = await client.DownloadAsync(new Uri("http://media2.giphy.com/media/x/giphy.gif"), 1024);
        GiphyResult<byte[]> tooLarge = await client.DownloadAsync(new Uri("https://media2.giphy.com/media/x/giphy.gif"), 4);

        Assert.True(ok.IsSuccess);
        Assert.Equal(gif, ok.Value);
        Assert.Equal(GiphyStatus.Failed, otherHost.Status);
        Assert.Equal(GiphyStatus.Failed, plainHttp.Status);
        Assert.Equal(GiphyStatus.Failed, tooLarge.Status);
        Assert.Contains("too large", tooLarge.Message);
        Assert.Equal(2, handler.Requests.Count); // the two refused URLs never hit the network
    }

    [Theory]
    [InlineData("https://media0.giphy.com/media/a/giphy.gif", true)]
    [InlineData("https://i.giphy.com/a.gif", true)]
    [InlineData("https://giphy.com/a.gif", true)]
    [InlineData("https://giphy.com.evil.net/a.gif", false)]
    [InlineData("http://media0.giphy.com/a.gif", false)]
    public void OnlyHttpsGiphyHostsAreDownloadable(string url, bool expected) =>
        Assert.Equal(expected, GiphyApiClient.IsGiphyMediaUrl(new Uri(url)));

    [Fact]
    public void RequestUri_ClampsLimitAndOffset_AndCutsLongPhrases()
    {
        string longPhrase = new('x', 80);
        string uri = GiphyApiClient.BuildRequestUri("gifs", new GiphyQuery(GiphyMediaKind.Gif, longPhrase, Offset: 99999, Limit: 500, Rating: "nonsense", Language: "fr"), "k");

        Assert.Contains("limit=50", uri);
        Assert.Contains("offset=4999", uri);
        Assert.Contains("rating=pg", uri);
        Assert.Contains("lang=en", uri);
        Assert.Contains("q=" + new string('x', 50) + "&", uri);
    }
}
