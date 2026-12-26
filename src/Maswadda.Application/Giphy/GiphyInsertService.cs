using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Giphy;

/// <summary>Where and how to insert a chosen GIPHY item.</summary>
/// <param name="BoardId">Pad receiving the card.</param>
/// <param name="Item">The GIF, sticker or video sticker the user picked.</param>
/// <param name="CenterX">World X of the card's centre.</param>
/// <param name="CenterY">World Y of the card's centre.</param>
/// <param name="ZIndex">Stacking order of the new card.</param>
/// <param name="SearchPhrase">The phrase that found it (kept as metadata).</param>
/// <param name="Into">An empty card that becomes this item. The result is then not saved yet.</param>
/// <param name="ReactsToItemId">The card this item reacts to, for "React with a GIF".</param>
public sealed record GiphyInsertRequest(
    Guid BoardId,
    GiphyItem Item,
    double CenterX,
    double CenterY,
    int ZIndex,
    string? SearchPhrase = null,
    Guid? ReactsToItemId = null,
    double MaxSide = GiphyCardSizing.DefaultMaxSide,
    CanvasItem? Into = null);

/// <summary>
/// Downloads the chosen rendition into the board's vault and creates the GIF / Sticker / Video sticker card, so
/// boards work offline and never hot-link GIPHY. The GIPHY id and source URLs are kept as element metadata.
/// </summary>
public sealed class GiphyInsertService
{
    private readonly IGiphyClient _client;
    private readonly IVaultStorageService _vault;
    private readonly ICanvasItemRepository _items;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger _logger;

    public GiphyInsertService(
        IGiphyClient client,
        IVaultStorageService vault,
        ICanvasItemRepository items,
        IDateTimeProvider clock,
        ILogger<GiphyInsertService>? logger = null)
    {
        _client = client;
        _vault = vault;
        _items = items;
        _clock = clock;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public async Task<GiphyResult<CanvasItem>> InsertAsync(GiphyInsertRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GiphyItem item = request.Item;
        GiphyRendition? rendition = GiphyRenditionSelector.SelectForInsert(item);
        if (rendition is null)
        {
            return GiphyResult<CanvasItem>.Fail(
                GiphyStatus.Failed,
                $"GIPHY sent no downloadable {(item.Kind == GiphyMediaKind.VideoSticker ? "MP4" : "GIF")} file for this item. Pick another one.");
        }

        GiphyResult<byte[]> download = await _client.DownloadAsync(rendition.Url, GiphyRenditionSelector.DefaultMaxInsertBytes * 2, ct).ConfigureAwait(false);
        if (!download.IsSuccess)
        {
            return download.Cast<CanvasItem>();
        }

        byte[] bytes = download.Value!;
        string relativePath = await _vault.SaveBytesAsync(request.BoardId, rendition.FileExtension, bytes, ct).ConfigureAwait(false);

        var data = new GiphyElementData
        {
            Kind = item.Kind,
            Source = GiphyElementData.SourceGiphy,
            GiphyId = item.Id,
            Title = item.DisplayTitle,
            PageUrl = item.PageUrl?.ToString(),
            MediaUrl = rendition.Url.ToString(),
            Rendition = rendition.Name,
            Width = rendition.Width,
            Height = rendition.Height,
            Username = string.IsNullOrWhiteSpace(item.Username) ? null : item.Username,
            Rating = item.Rating,
            SearchPhrase = string.IsNullOrWhiteSpace(request.SearchPhrase) ? null : request.SearchPhrase.Trim(),
            HasSound = item.HasSound,
            StartMuted = true,
            ReactsToItemId = request.ReactsToItemId,
            InsertedAt = _clock.UtcNow
        };

        (double width, double height) = GiphyCardSizing.Fit(rendition.Width, rendition.Height, item.Kind, request.MaxSide);
        CanvasItem card = CanvasItem.Create(
            request.BoardId,
            GiphyMediaKinds.ToItemType(item.Kind),
            data.Title ?? GiphyMediaKinds.DisplayName(item.Kind),
            CanvasRect.Create(request.CenterX - (width / 2.0), request.CenterY - (height / 2.0), width, height),
            StorageMode.VaultManaged,
            _clock.UtcNow,
            textContent: new GiphyElementCore(data).Save(),
            filePath: relativePath,
            originalFileName: $"giphy-{SafeId(item.Id)}{rendition.FileExtension}",
            mimeType: rendition.MimeType,
            fileSizeBytes: bytes.LongLength,
            zIndex: request.ZIndex);

        if (request.Into is { } empty)
        {
            return GiphyResult<CanvasItem>.Ok((CanvasItemFields.From(card) with
            {
                Id = empty.Id, ZIndex = empty.ZIndex, Metadata = empty.Metadata, CreatedAt = empty.CreatedAt, AccentColor = empty.AccentColor, BorderColor = empty.BorderColor,
                BackgroundColor = empty.BackgroundColor
            }).ToCanvasItem());
        }

        await _items.SaveAsync(card, ct).ConfigureAwait(false);
        _logger.LogInformation(
            "Inserted GIPHY {Kind} {GiphyId} ({Rendition}, {Bytes} bytes) as card {ItemId} on board {BoardId}.",
            item.Kind, item.Id, rendition.Name, bytes.LongLength, card.Id, request.BoardId);
        return GiphyResult<CanvasItem>.Ok(card);
    }

    private static string SafeId(string id)
    {
        Span<char> buffer = stackalloc char[Math.Min(id.Length, 40)];
        int n = 0;
        foreach (char c in id)
        {
            if (n == buffer.Length)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(c))
            {
                buffer[n++] = c;
            }
        }

        return n == 0 ? "item" : new string(buffer[..n]);
    }
}
