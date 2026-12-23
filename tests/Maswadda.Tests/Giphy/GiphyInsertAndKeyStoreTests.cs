using System.Net;
using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Giphy;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Giphy;

public sealed class GiphyInsertAndKeyStoreTests : IDisposable
{
    private static readonly byte[] GifBytes = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x3B];
    private readonly string _vaultRoot = Path.Combine(Path.GetTempPath(), "maswadda-giphy-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_vaultRoot))
        {
            Directory.Delete(_vaultRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Insert_DownloadsTheRenditionIntoTheVault_AndKeepsGiphyMetadata()
    {
        var handler = new FakeGiphyHttpHandler().Bytes("/media/", GifBytes);
        using var client = new GiphyApiClient(new FakeGiphyKeyStore(), handler: handler);
        var vault = new FakeVaultStorageService(_vaultRoot);
        var items = new InMemoryCanvasItemRepository();
        var clock = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        var service = new GiphyInsertService(client, vault, items, clock);
        GiphyItem gif = GiphyJsonParser.ParsePage(GiphyFixtures.Read("gifs-search.json"), new GiphyQuery(GiphyMediaKind.Gif, "x"), false).Items[0];
        Guid boardId = Guid.NewGuid();
        Guid reactsTo = Guid.NewGuid();

        var result = await service.InsertAsync(new GiphyInsertRequest(boardId, gif, 500, 400, 7, "happy dance", reactsTo));

        Assert.True(result.IsSuccess);
        CanvasItem card = result.Value!;
        Assert.Equal(CanvasItemType.Gif, card.ItemType);
        Assert.Equal(StorageMode.VaultManaged, card.StorageMode);
        Assert.Equal("image/gif", card.MimeType);
        Assert.Equal(GifBytes.LongLength, card.FileSizeBytes);
        Assert.Equal(7, card.ZIndex);
        Assert.Equal("Happy Dance GIF by Dancing Cat", card.Title);
        Assert.EndsWith(".gif", card.FilePath);
        Assert.Equal(GifBytes, await File.ReadAllBytesAsync(vault.ResolveAbsolutePath(card.FilePath!)));
        Assert.Equal(500, card.Bounds.X + (card.Bounds.Width / 2), 3);
        Assert.Equal(400, card.Bounds.Y + (card.Bounds.Height / 2), 3);
        Assert.Same(card, await items.GetByIdAsync(card.Id));

        GiphyElementData data = GiphyElementCore.Load(card.TextContent).Data;
        Assert.Equal("l0MYt5jPR6QX5pnqM", data.GiphyId);
        Assert.Equal("original", data.Rendition);
        Assert.StartsWith("https://media2.giphy.com/media/l0MYt5jPR6QX5pnqM/giphy.gif", data.MediaUrl);
        Assert.Equal("https://giphy.com/gifs/happy-dance-l0MYt5jPR6QX5pnqM", data.PageUrl);
        Assert.Equal("happy dance", data.SearchPhrase);
        Assert.Equal(reactsTo, data.ReactsToItemId);
        Assert.Equal(clock.UtcNow, data.InsertedAt);
        Assert.True(data.StartMuted);

        Uri download = Assert.Single(handler.Requests);
        Assert.Equal("media2.giphy.com", download.Host); // the card points at the vault copy, never at GIPHY
    }

    [Fact]
    public async Task Insert_WhenTheDownloadFails_CreatesNothing()
    {
        var handler = new FakeGiphyHttpHandler().Bytes("/media/", [], HttpStatusCode.NotFound);
        using var client = new GiphyApiClient(new FakeGiphyKeyStore(), handler: handler);
        var vault = new FakeVaultStorageService(_vaultRoot);
        var items = new InMemoryCanvasItemRepository();
        var service = new GiphyInsertService(client, vault, items, new FakeDateTimeProvider());
        Guid boardId = Guid.NewGuid();

        var result = await service.InsertAsync(new GiphyInsertRequest(boardId, GiphyTestItems.Gif("a"), 0, 0, 1));

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Empty(await items.GetByBoardIdAsync(boardId));
        Assert.False(Directory.Exists(Path.Combine(_vaultRoot, boardId.ToString("D"))) &&
                     Directory.EnumerateFiles(Path.Combine(_vaultRoot, boardId.ToString("D"))).Any());
    }

    [Fact]
    public async Task Insert_VideoSticker_SavesAnMp4()
    {
        var handler = new FakeGiphyHttpHandler().Bytes("/media/", [1, 2, 3, 4], contentType: "video/mp4");
        using var client = new GiphyApiClient(new FakeGiphyKeyStore(), handler: handler);
        var vault = new FakeVaultStorageService(_vaultRoot);
        var service = new GiphyInsertService(client, vault, new InMemoryCanvasItemRepository(), new FakeDateTimeProvider());
        GiphyItem clip = GiphyJsonParser.ParsePage(GiphyFixtures.Read("clips-search.json"), new GiphyQuery(GiphyMediaKind.VideoSticker, "x"), true).Items[0];

        var result = await service.InsertAsync(new GiphyInsertRequest(Guid.NewGuid(), clip, 0, 0, 1));

        Assert.True(result.IsSuccess);
        Assert.Equal(CanvasItemType.VideoSticker, result.Value!.ItemType);
        Assert.Equal("video/mp4", result.Value.MimeType);
        Assert.EndsWith(".mp4", result.Value.FilePath);
        Assert.True(GiphyElementCore.Load(result.Value.TextContent).Data.HasSound);
        Assert.Contains("giphy480p.mp4", Assert.Single(handler.Requests).AbsolutePath);
    }

    [Fact]
    public async Task StickerFromCutout_IsAFramelessStickerNextToTheImage()
    {
        var vault = new FakeVaultStorageService(_vaultRoot);
        var items = new InMemoryCanvasItemRepository();
        using var client = new GiphyApiClient(new FakeGiphyKeyStore(), handler: new FakeGiphyHttpHandler());
        var service = new GiphyInsertService(client, vault, items, new FakeDateTimeProvider());
        CanvasItem image = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Image, "Cat photo", CanvasRect.Create(100, 50, 240, 180), StorageMode.VaultManaged, DateTimeOffset.UtcNow);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

        CanvasItem sticker = await service.CreateStickerFromPngAsync(image, png, 400, 300, 9);

        Assert.Equal(CanvasItemType.Sticker, sticker.ItemType);
        Assert.Equal("image/png", sticker.MimeType);
        Assert.Equal(image.Bounds.X + image.Bounds.Width + 44, sticker.Bounds.X);
        Assert.Equal(240, sticker.Bounds.Width); // fits the image card's width, no chrome
        Assert.Equal(180, sticker.Bounds.Height);
        GiphyElementData data = GiphyElementCore.Load(sticker.TextContent).Data;
        Assert.Equal(GiphyElementData.SourceCutout, data.Source);
        Assert.Null(data.GiphyId);
        Assert.Equal(png, await File.ReadAllBytesAsync(vault.ResolveAbsolutePath(sticker.FilePath!)));
    }

    [Fact]
    public async Task ApiKey_IsStoredEncryptedWithDpapi_AndRoundTrips()
    {
        var settings = new GiphyFakeSettings();
        var store = new GiphyApiKeyStore(settings, new DpapiSecretProtector());

        Assert.False(store.HasKey);
        await store.SaveKeyAsync("  dc6zaTOxFJmzC1234567890abcdef  ");

        string? stored = settings.Current.GiphyApiKeyProtected;
        Assert.False(string.IsNullOrWhiteSpace(stored));
        Assert.DoesNotContain("dc6zaTOxFJmzC", stored);
        Assert.Equal("dc6zaTOxFJmzC1234567890abcdef", store.GetKey());

        // A fresh store (next app start) decrypts the persisted value.
        var reloaded = new GiphyApiKeyStore(settings, new DpapiSecretProtector());
        Assert.True(reloaded.HasKey);
        Assert.Equal("dc6zaTOxFJmzC1234567890abcdef", reloaded.GetKey());

        await reloaded.SaveKeyAsync(null);
        Assert.Null(settings.Current.GiphyApiKeyProtected);
        Assert.False(reloaded.HasKey);
    }

    [Fact]
    public async Task ApiKey_ThatCannotBeDecrypted_CountsAsMissing()
    {
        var settings = new GiphyFakeSettings();
        await settings.SaveAsync(settings.Current with { GiphyApiKeyProtected = Convert.ToBase64String([1, 2, 3, 4, 5, 6, 7, 8]) });
        var store = new GiphyApiKeyStore(settings, new DpapiSecretProtector());

        Assert.Null(store.GetKey());
        Assert.False(store.HasKey);
    }
}
