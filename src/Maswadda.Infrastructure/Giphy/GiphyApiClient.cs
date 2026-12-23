using System.Globalization;
using System.Net;
using System.Text.Json;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Giphy;

/// <summary>
/// GIPHY REST client: search and trending for GIFs (/v1/gifs), stickers (/v1/stickers) and video stickers.
/// Video stickers use GIPHY Clips (/v1/clips, short videos with sound, MP4 assets); Clips need GIPHY's approval per
/// key, so when the key is refused there the client falls back to the silent MP4 renditions of GIFs and says so.
/// </summary>
public sealed class GiphyApiClient : IGiphyClient, IDisposable
{
    public static readonly Uri BaseAddress = new("https://api.giphy.com/");

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(90);

    private readonly IGiphyApiKeyStore _keys;
    private readonly ILogger _logger;
    private readonly HttpClient _http;
    private readonly object _clipsGate = new();
    private string? _clipsRefusedForKey;

    public GiphyApiClient(IGiphyApiKeyStore keys, ILogger<GiphyApiClient>? logger = null, HttpMessageHandler? handler = null)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _http = new HttpClient(handler ?? CreateDefaultHandler(), disposeHandler: true)
        {
            BaseAddress = BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Maswadda/1.0");
    }

    public async Task<GiphyResult<GiphyPage>> GetPageAsync(GiphyQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? key = _keys.GetKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            return GiphyResult<GiphyPage>.Fail(GiphyStatus.MissingKey);
        }

        if (query.Kind != GiphyMediaKind.VideoSticker)
        {
            string endpoint = query.Kind == GiphyMediaKind.Sticker ? "stickers" : "gifs";
            return await FetchPageAsync(BuildRequestUri(endpoint, query, key), query, isClips: false, ct).ConfigureAwait(false);
        }

        if (!AreClipsRefused(key))
        {
            GiphyResult<GiphyPage> clips = await FetchPageAsync(BuildRequestUri("clips", query, key), query, isClips: true, ct).ConfigureAwait(false);
            if (clips.Status != GiphyStatus.InvalidKey)
            {
                return clips;
            }
        }

        // Clips refused (not approved for this key) or remembered as refused: try the same key on GIFs.
        GiphyResult<GiphyPage> fallback = await FetchPageAsync(BuildRequestUri("gifs", query, key), query, isClips: false, ct).ConfigureAwait(false);
        if (!fallback.IsSuccess)
        {
            return fallback;
        }

        RememberClipsRefused(key);
        return GiphyResult<GiphyPage>.Ok(fallback.Value! with { Notice = GiphyMessages.ClipsNotApproved });
    }

    public async Task<GiphyResult<byte[]>> DownloadAsync(Uri mediaUrl, long maxBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mediaUrl);
        if (!IsGiphyMediaUrl(mediaUrl))
        {
            return GiphyResult<byte[]>.Fail(GiphyStatus.Failed, "Only media from GIPHY's servers can be downloaded here.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DownloadTimeout);
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(mediaUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return GiphyResult<byte[]>.Fail(MapStatus(response.StatusCode), DescribeHttpFailure(response.StatusCode, null));
            }

            long? declared = response.Content.Headers.ContentLength;
            if (declared > maxBytes)
            {
                return GiphyResult<byte[]>.Fail(GiphyStatus.Failed, TooLarge(declared.Value, maxBytes));
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream(declared is > 0 ? (int)declared.Value : 256 * 1024);
            byte[] chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return GiphyResult<byte[]>.Fail(GiphyStatus.Failed, TooLarge(buffer.Length + read, maxBytes));
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.Length == 0
                ? GiphyResult<byte[]>.Fail(GiphyStatus.Failed, "GIPHY returned an empty file. Pick another item.")
                : GiphyResult<byte[]>.Ok(buffer.ToArray());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return GiphyResult<byte[]>.Fail(GiphyStatus.NetworkError, "The download from GIPHY timed out. Check your connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "GIPHY media download failed for {Host}.", mediaUrl.Host);
            return GiphyResult<byte[]>.Fail(GiphyStatus.NetworkError);
        }
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Relative request URI for search or trending (the key goes in the query string, as GIPHY requires).</summary>
    public static string BuildRequestUri(string endpoint, GiphyQuery query, string apiKey)
    {
        int limit = Math.Clamp(query.Limit, 1, 50);
        int offset = Math.Clamp(query.Offset, 0, query.MaxOffset);
        string rating = GiphyContentOptions.NormalizeRating(query.Rating);
        var parts = new List<string>
        {
            "api_key=" + Uri.EscapeDataString(apiKey.Trim()),
            "limit=" + limit.ToString(CultureInfo.InvariantCulture),
            "offset=" + offset.ToString(CultureInfo.InvariantCulture),
            "rating=" + rating
        };

        string action = "trending";
        if (!query.IsTrending)
        {
            action = "search";
            parts.Insert(1, "q=" + Uri.EscapeDataString(query.NormalizedText));
            parts.Add("lang=" + GiphyContentOptions.NormalizeLanguage(query.Language));
        }

        return $"v1/{endpoint}/{action}?{string.Join('&', parts)}";
    }

    /// <summary>True for https URLs on giphy.com or its media subdomains (media0–4.giphy.com, i.giphy.com).</summary>
    public static bool IsGiphyMediaUrl(Uri url) =>
        url.IsAbsoluteUri &&
        url.Scheme == Uri.UriSchemeHttps &&
        (url.Host.Equals("giphy.com", StringComparison.OrdinalIgnoreCase) ||
         url.Host.EndsWith(".giphy.com", StringComparison.OrdinalIgnoreCase));

    private async Task<GiphyResult<GiphyPage>> FetchPageAsync(string requestUri, GiphyQuery query, bool isClips, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ApiTimeout);
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(requestUri, timeout.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string? serverMessage = GiphyJsonParser.TryReadErrorMessage(body);
                _logger.LogWarning("GIPHY {Endpoint} returned HTTP {Status}: {Message}", isClips ? "clips" : "gifs/stickers", (int)response.StatusCode, serverMessage);
                return GiphyResult<GiphyPage>.Fail(MapStatus(response.StatusCode), DescribeHttpFailure(response.StatusCode, serverMessage));
            }

            GiphyPage page = GiphyJsonParser.ParsePage(body, query, isClips);
            return GiphyResult<GiphyPage>.Ok(page);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return GiphyResult<GiphyPage>.Fail(GiphyStatus.NetworkError, "GIPHY did not answer in time. Check your connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "GIPHY request failed.");
            return GiphyResult<GiphyPage>.Fail(GiphyStatus.NetworkError);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "GIPHY returned malformed JSON.");
            return GiphyResult<GiphyPage>.Fail(GiphyStatus.Failed, "GIPHY sent a response Maswadda could not read. Try again in a moment.");
        }
    }

    private bool AreClipsRefused(string key)
    {
        lock (_clipsGate)
        {
            return string.Equals(_clipsRefusedForKey, key, StringComparison.Ordinal);
        }
    }

    private void RememberClipsRefused(string key)
    {
        lock (_clipsGate)
        {
            _clipsRefusedForKey = key;
        }
    }

    private static GiphyStatus MapStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => GiphyStatus.InvalidKey,
        HttpStatusCode.TooManyRequests => GiphyStatus.RateLimited,
        _ => GiphyStatus.Failed
    };

    private static string DescribeHttpFailure(HttpStatusCode status, string? serverMessage) => MapStatus(status) switch
    {
        GiphyStatus.InvalidKey => GiphyMessages.InvalidKey,
        GiphyStatus.RateLimited => GiphyMessages.RateLimited,
        _ => (int)status >= 500
            ? $"GIPHY is having trouble right now (HTTP {(int)status}). Try again in a few minutes."
            : $"GIPHY refused the request (HTTP {(int)status}{(string.IsNullOrWhiteSpace(serverMessage) ? string.Empty : ": " + serverMessage)})."
    };

    private static string TooLarge(long size, long max) =>
        $"This file is too large ({size / (1024.0 * 1024.0):0.0} MB, limit {max / (1024.0 * 1024.0):0} MB). Pick a smaller one.";

    private static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    };
}
