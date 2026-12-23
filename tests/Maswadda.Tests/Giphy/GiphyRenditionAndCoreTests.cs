using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Infrastructure.Giphy;
using Xunit;

namespace Maswadda.Tests.Giphy;

public sealed class GiphyRenditionAndCoreTests
{
    private static GiphyPage ParseFixture(string name, GiphyMediaKind kind, bool clips = false) =>
        GiphyJsonParser.ParsePage(GiphyFixtures.Read(name), new GiphyQuery(kind, "x"), clips);

    [Fact]
    public void Preview_PrefersTheSmall100pxAnimatedGif()
    {
        GiphyItem item = ParseFixture("gifs-search.json", GiphyMediaKind.Gif).Items[0];

        GiphyRendition preview = GiphyRenditionSelector.SelectPreview(item)!;

        Assert.Equal("fixed_width_small", preview.Name);
        Assert.Equal(GiphyMediaFormat.Gif, preview.Format);
    }

    [Fact]
    public void Insert_TakesTheOriginalGif_WhenItFitsTheSizeCap()
    {
        GiphyItem item = ParseFixture("gifs-search.json", GiphyMediaKind.Gif).Items[0];

        GiphyRendition chosen = GiphyRenditionSelector.SelectForInsert(item)!;

        Assert.Equal("original", chosen.Name);
        Assert.Equal(GiphyMediaFormat.Gif, chosen.Format);
        Assert.Equal(".gif", chosen.FileExtension);
    }

    [Fact]
    public void Insert_FallsBackToDownsizedMedium_WhenTheOriginalIsTooLarge()
    {
        GiphyItem item = ParseFixture("gifs-search.json", GiphyMediaKind.Gif).Items[1]; // original 9.8 MB, large 7.9 MB

        GiphyRendition chosen = GiphyRenditionSelector.SelectForInsert(item)!;

        Assert.Equal("downsized_medium", chosen.Name);
        Assert.True(chosen.SizeBytes <= GiphyRenditionSelector.DefaultMaxInsertBytes);
    }

    [Fact]
    public void Insert_ForAClip_Takes480pMp4()
    {
        GiphyItem clip = ParseFixture("clips-search.json", GiphyMediaKind.VideoSticker, clips: true).Items[0];

        GiphyRendition chosen = GiphyRenditionSelector.SelectForInsert(clip)!;

        Assert.Equal("video_480p", chosen.Name);
        Assert.Equal(".mp4", chosen.FileExtension);
        Assert.Equal("video/mp4", chosen.MimeType);
    }

    [Fact]
    public void Insert_ForVideoStickerWithoutClips_TakesTheGifsMp4()
    {
        GiphyItem item = ParseFixture("gifs-search.json", GiphyMediaKind.VideoSticker).Items[0];

        GiphyRendition chosen = GiphyRenditionSelector.SelectForInsert(item)!;

        Assert.Equal("original_mp4", chosen.Name);
        Assert.Equal(GiphyMediaFormat.Mp4, chosen.Format);
    }

    [Fact]
    public void Insert_ReturnsNull_WhenNoRenditionOfTheNeededFormatExists()
    {
        var mp4Only = new GiphyItem("z", GiphyMediaKind.Gif, "t", null, null, null, null,
            [new GiphyRendition("original_mp4", GiphyMediaFormat.Mp4, new Uri("https://media.giphy.com/z.mp4"), 10, 10, 10)]);

        Assert.Null(GiphyRenditionSelector.SelectForInsert(mp4Only));
        Assert.Null(GiphyRenditionSelector.SelectPreview(mp4Only));
    }

    [Theory]
    [InlineData(480, 270, GiphyMediaKind.Gif, 320, 225)]
    [InlineData(270, 480, GiphyMediaKind.Gif, 189, 356)]
    [InlineData(480, 480, GiphyMediaKind.Sticker, 300, 300)]
    [InlineData(0, 0, GiphyMediaKind.Sticker, 300, 300)]
    public void CardSize_KeepsAspectRatio_AndAddsChromeExceptForStickers(int w, int h, GiphyMediaKind kind, double expectedW, double expectedH)
    {
        (double width, double height) = GiphyCardSizing.Fit(w, h, kind);

        Assert.Equal(expectedW, width);
        Assert.Equal(expectedH, height);
    }

    [Fact]
    public void ElementCore_RoundTripsMetadata_AndRendersCopies()
    {
        var data = new GiphyElementData
        {
            Kind = GiphyMediaKind.Gif,
            GiphyId = "l0MYt5jPR6QX5pnqM",
            Title = "Happy Dance",
            PageUrl = "https://giphy.com/gifs/happy-dance-l0MYt5jPR6QX5pnqM",
            MediaUrl = "https://media2.giphy.com/media/l0MYt5jPR6QX5pnqM/giphy.gif",
            Rendition = "original",
            Width = 480,
            Height = 270,
            Username = "dancingcat",
            SearchPhrase = "happy dance"
        };

        GiphyElementCore loaded = GiphyElementCore.Load(new GiphyElementCore(data).Save());

        Assert.Equal(data, loaded.Data);
        Assert.Equal("via GIPHY · @dancingcat", loaded.Attribution);
        Assert.Equal("GIF: Happy Dance (searched \"happy dance\") via GIPHY https://giphy.com/gifs/happy-dance-l0MYt5jPR6QX5pnqM", loaded.ToPlainText());
        string markdown = loaded.ToMarkdown("Mood");
        Assert.StartsWith("### Mood\n\n![Happy Dance](https://media2.giphy.com/media/l0MYt5jPR6QX5pnqM/giphy.gif)", markdown);
        Assert.Contains("*GIF via GIPHY: https://giphy.com/gifs/happy-dance-l0MYt5jPR6QX5pnqM*", markdown);
    }

    [Fact]
    public void ElementCore_ToleratesBrokenJson_AndCutoutStickersHaveNoGiphyAttribution()
    {
        GiphyElementCore broken = GiphyElementCore.Load("not json {", GiphyMediaKind.Sticker);
        var cutout = new GiphyElementCore(new GiphyElementData { Kind = GiphyMediaKind.Sticker, Source = GiphyElementData.SourceCutout, Title = "Sticker: Cat" });

        Assert.Equal(GiphyMediaKind.Sticker, broken.Data.Kind);
        Assert.Null(cutout.Attribution);
        Assert.DoesNotContain("GIPHY", cutout.ToPlainText());
        Assert.Contains("cut out of an image", cutout.ToMarkdown("Cat"));
    }

    [Fact]
    public void Kinds_MapToTheAppendedElementTypes()
    {
        Assert.Equal(46, (int)GiphyMediaKinds.ToItemType(GiphyMediaKind.Gif));
        Assert.Equal(47, (int)GiphyMediaKinds.ToItemType(GiphyMediaKind.Sticker));
        Assert.Equal(48, (int)GiphyMediaKinds.ToItemType(GiphyMediaKind.VideoSticker));
        Assert.Equal(GiphyMediaKind.VideoSticker, GiphyMediaKinds.FromItemType(Maswadda.Domain.Enums.CanvasItemType.VideoSticker));
        Assert.Null(GiphyMediaKinds.FromItemType(Maswadda.Domain.Enums.CanvasItemType.Image));
    }
}
