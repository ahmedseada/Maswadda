using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Web;

/// <summary>
/// Fetches a page's preview metadata over HTTP(S) and caches it in the vault under <c>Vault/_link-previews/&lt;key&gt;/</c>
/// (<c>preview.json</c>, <c>favicon.*</c>, <c>image.*</c>; of the page itself <c>reader.md</c>, its pictures in
/// <c>pictures/</c> and <c>page.jpg</c>). Only http/https, bounded sizes and time, no cookies, and
/// nothing runs unless a caller asks (see <see cref="ILinkPreviewService"/>).
/// </summary>
public sealed class HttpLinkPreviewService : ILinkPreviewService, IDisposable
{
    public const string CacheFolderName = "_link-previews";
    public const int MaxHtmlBytes = 2 * 1024 * 1024;
    public const int MaxImageBytes = 5 * 1024 * 1024;

    /// <summary>Pictures kept of one page's content.</summary>
    public const int MaxReaderPictures = 40;

    private const string ReaderFile = "reader.md";
    private const string PagePictureFile = "page.jpg";
    private const string PicturesFolder = "pictures";

    /// <summary>Less text than this in a download is a page that scripts build: what the card's browser kept stays.</summary>
    private const int ShortReader = 200;

    private static readonly object ReplaceGate = new();

    private readonly HttpClient _http;
    private readonly string _cacheRoot;
    private readonly ILogger _logger;
    private readonly Func<bool> _isNetworkAvailable;

    public HttpLinkPreviewService(MaswaddaStorageOptions options, ILogger<HttpLinkPreviewService>? logger = null)
        : this(options, CreateDefaultHandler(), logger, NetworkInterface.GetIsNetworkAvailable)
    {
    }

    static HttpLinkPreviewService()
    {
        // Legacy code pages (windows-1256 Arabic pages, Shift-JIS, …) for pages that declare them.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Test seam: a custom handler (recorded responses) and network probe.</summary>
    public HttpLinkPreviewService(MaswaddaStorageOptions options, HttpMessageHandler handler, ILogger? logger = null, Func<bool>? isNetworkAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        _cacheRoot = Path.Combine(options.VaultDirectory, CacheFolderName);
        _logger = logger ?? NullLogger.Instance;
        _isNetworkAvailable = isNetworkAvailable ?? (() => true);
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Maswadda/1.0 LinkPreview");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en,ar;q=0.8,*;q=0.5");
    }

    /// <summary>The cache folder of <paramref name="url"/> (stable per URL).</summary>
    public string CacheFolderFor(string url) => Path.Combine(_cacheRoot, CacheKey(url));

    public LinkPreview? TryLoadCached(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        string folder = CacheFolderFor(url);
        string jsonPath = Path.Combine(folder, "preview.json");
        try
        {
            if (!File.Exists(jsonPath))
            {
                return null;
            }

            LinkPreview? stored = ElementJson.Deserialize<LinkPreview>(File.ReadAllText(jsonPath));
            return stored is null ? null : WithAbsoluteFiles(stored, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Ignoring an unreadable link preview cache at {Path}.", jsonPath);
            return null;
        }
    }

    public async Task<LinkPreview> FetchAsync(string url, CancellationToken ct = default)
    {
        if (!HttpUrl.TryParse(url, assumeHttps: true, out Uri? uri))
        {
            throw new LinkPreviewException(LinkPreviewFailure.InvalidUrl, "This is not a web address (http or https).");
        }

        string key = url.Trim();
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new LinkPreviewException(
                    LinkPreviewFailure.HttpError,
                    $"The site answered {(int)response.StatusCode} {response.ReasonPhrase ?? response.StatusCode.ToString()}.");
            }

            Uri finalUri = response.RequestMessage?.RequestUri ?? uri;
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            string folder = CacheFolderFor(key);
            string staging = folder + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            Directory.CreateDirectory(staging);
            try
            {
                LinkPreview preview;
                if (mediaType is not null && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                {
                    // A direct image link: the image is its own preview.
                    byte[] bytes = await ReadLimitedAsync(response.Content, MaxImageBytes, ct).ConfigureAwait(false);
                    string? imageName = SaveImage(staging, "image", bytes, mediaType);
                    preview = new LinkPreview
                    {
                        Url = key,
                        Title = FileNameOf(finalUri),
                        SiteName = finalUri.Host,
                        ImageUrl = finalUri.AbsoluteUri,
                        ImageFile = imageName,
                        FetchedAt = DateTimeOffset.UtcNow
                    };
                }
                else if (IsHtml(mediaType))
                {
                    string html = await ReadHtmlAsync(response.Content, ct).ConfigureAwait(false);
                    LinkPageMetadata page = LinkPageParser.Parse(html, finalUri);
                    string reader = WebPageReader.ToMarkdown(html, finalUri);
                    if (reader.Length >= ShortReader || (reader.Length > 0 && !File.Exists(Path.Combine(folder, ReaderFile))))
                    {
                        await File.WriteAllTextAsync(Path.Combine(staging, ReaderFile), reader, ct).ConfigureAwait(false);
                    }

                    (string? faviconUrl, string? faviconName) = await DownloadFirstImageAsync(page.FaviconUrls, staging, "favicon", ct).ConfigureAwait(false);
                    (string? _, string? imageName) = page.ImageUrl is null
                        ? (null, null)
                        : await DownloadFirstImageAsync([page.ImageUrl], staging, "image", ct).ConfigureAwait(false);
                    preview = new LinkPreview
                    {
                        Url = key,
                        Title = page.Title,
                        Description = page.Description,
                        SiteName = page.SiteName,
                        ImageUrl = page.ImageUrl,
                        FaviconUrl = faviconUrl,
                        FaviconFile = faviconName,
                        ImageFile = imageName,
                        FetchedAt = DateTimeOffset.UtcNow
                    };
                }
                else
                {
                    // PDFs, archives and other files: name the file; there is nothing to read in it.
                    preview = new LinkPreview
                    {
                        Url = key,
                        Title = FileNameOf(finalUri),
                        Description = mediaType is null ? null : $"{mediaType} file",
                        SiteName = finalUri.Host,
                        FetchedAt = DateTimeOffset.UtcNow
                    };
                }

                if (!Uri.Equals(finalUri, uri))
                {
                    preview = preview with { FinalUrl = finalUri.AbsoluteUri };
                }

                await File.WriteAllTextAsync(Path.Combine(staging, "preview.json"), ElementJson.Serialize(preview), ct).ConfigureAwait(false);
                ReplaceFolder(staging, folder);
                return WithAbsoluteFiles(preview, folder);
            }
            finally
            {
                TryDeleteFolder(staging);
            }
        }
        catch (LinkPreviewException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new LinkPreviewException(LinkPreviewFailure.Cancelled, "Fetching was cancelled.");
        }
        catch (TaskCanceledException ex)
        {
            throw new LinkPreviewException(LinkPreviewFailure.Timeout, "The site took too long to answer (20 s). Try Refresh later.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw Classify(ex);
        }
    }

    public string? TryLoadReader(string url) => Read(url, ReaderFile, File.ReadAllText);

    public string? KeepReader(string url, string html, Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string reader = WebPageReader.ToMarkdown(html, address);
        if (reader.Length == 0)
        {
            return null;
        }

        Keep(url, ReaderFile, path => File.WriteAllText(path, reader));
        return reader;
    }

    public byte[]? TryLoadPagePicture(string url) => Read(url, PagePictureFile, File.ReadAllBytes);

    public void KeepPagePicture(string url, byte[] picture) => Keep(url, PagePictureFile, path => File.WriteAllBytes(path, picture));

    public async Task<string?> ReaderPictureAsync(string url, string pictureUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(pictureUrl, UriKind.Absolute, out Uri? picture) || !MayAsk(picture, url))
        {
            return null;
        }

        string folder = Path.Combine(CacheFolderFor(url), PicturesFolder);
        string name = CacheKey(pictureUrl);
        try
        {
            string[] kept = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
            if (kept.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == name) is { } there)
            {
                return there;
            }

            if (kept.Length >= MaxReaderPictures)
            {
                return null;
            }

            Directory.CreateDirectory(folder);
            (string? _, string? file) = await DownloadFirstImageAsync([pictureUrl], folder, name, ct).ConfigureAwait(false);
            return file is null ? null : Path.Combine(folder, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "The picture {Url} could not be kept.", pictureUrl);
            return null;
        }
    }

    /// <summary>A picture on this computer or its network is only for a page that is there too.</summary>
    private static bool MayAsk(Uri picture, string pageUrl) =>
        WebUrlPolicy.IsPublicHttpUrl(picture) ||
        (HttpUrl.TryParse(pageUrl, assumeHttps: true, out Uri? page) && picture.Scheme is "http" or "https" && page!.Authority == picture.Authority);

    private T? Read<T>(string url, string name, Func<string, T> read)
        where T : class
    {
        string path = Path.Combine(CacheFolderFor(url), name);
        try
        {
            return !string.IsNullOrWhiteSpace(url) && File.Exists(path) ? read(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Ignoring an unreadable {Path}.", path);
            return null;
        }
    }

    private void Keep(string url, string name, Action<string> write)
    {
        string folder = CacheFolderFor(url);
        try
        {
            lock (ReplaceGate)
            {
                Directory.CreateDirectory(folder);
                write(Path.Combine(folder, name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "{Name} of {Url} could not be kept.", name, url);
        }
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The cache key: the first 16 hex digits of SHA-256 over the trimmed URL.</summary>
    public static string CacheKey(string url)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(url.Trim()));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private LinkPreviewException Classify(HttpRequestException ex)
    {
        if (!_isNetworkAvailable())
        {
            return new LinkPreviewException(LinkPreviewFailure.Offline, "You are offline: no network connection. Connect, then press Refresh.", ex);
        }

        if (ex.InnerException is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData } ||
            ex.HttpRequestError == HttpRequestError.NameResolutionError)
        {
            return new LinkPreviewException(LinkPreviewFailure.Offline, "Couldn't find the site (DNS lookup failed). You may be offline, or the address is wrong.", ex);
        }

        if (ex.StatusCode is { } status)
        {
            return new LinkPreviewException(LinkPreviewFailure.HttpError, $"The site answered {(int)status} {status}.", ex);
        }

        return new LinkPreviewException(LinkPreviewFailure.Unreachable, $"Couldn't reach the site: {ex.Message}", ex);
    }

    private async Task<(string? Url, string? FileName)> DownloadFirstImageAsync(IReadOnlyList<string> urls, string folder, string baseName, CancellationToken ct)
    {
        foreach (string url in urls.Take(4))
        {
            try
            {
                using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                string? mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!response.IsSuccessStatusCode || (mediaType is not null && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                byte[] bytes = await ReadLimitedAsync(response.Content, MaxImageBytes, ct).ConfigureAwait(false);
                if (SaveImage(folder, baseName, bytes, mediaType ?? GuessMediaType(url)) is { } name)
                {
                    return (url, name);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Link preview image {Url} could not be downloaded.", url);
            }
        }

        return (null, null);
    }

    /// <summary>Saves a bitmap image (SVG and unknown formats are skipped: the card cannot draw them).</summary>
    private static string? SaveImage(string folder, string baseName, byte[] bytes, string? mediaType)
    {
        if (bytes.Length == 0)
        {
            return null;
        }

        string? extension = SniffImageExtension(bytes) ?? mediaType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
            "image/webp" => ".webp",
            _ => null
        };
        if (extension is null)
        {
            return null;
        }

        string name = baseName + extension;
        File.WriteAllBytes(Path.Combine(folder, name), bytes);
        return name;
    }

    private static string? SniffImageExtension(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        {
            return ".png";
        }

        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            return ".jpg";
        }

        if (b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F')
        {
            return ".gif";
        }

        if (b.Length >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0)
        {
            return ".ico";
        }

        if (b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M')
        {
            return ".bmp";
        }

        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' &&
            b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P')
        {
            return ".webp";
        }

        return null;
    }

    private static string? GuessMediaType(string url) =>
        Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".ico" => "image/x-icon",
            ".webp" => "image/webp",
            _ => null
        };

    private static bool IsHtml(string? mediaType) =>
        mediaType is null ||
        mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ReadHtmlAsync(HttpContent content, CancellationToken ct)
    {
        byte[] bytes = await ReadLimitedAsync(content, MaxHtmlBytes, ct).ConfigureAwait(false);
        Encoding encoding = EncodingFrom(content.Headers.ContentType?.CharSet)
            ?? EncodingFrom(LinkPageParser.SniffCharset(Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096))))
            ?? Encoding.UTF8;
        return encoding.GetString(bytes);
    }

    private static Encoding? EncodingFrom(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return null;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads at most <paramref name="limit"/> bytes (the rest of a huge page is simply not read).</summary>
    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, int limit, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while (buffer.Length < limit && (read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - buffer.Length)), ct).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string FileNameOf(Uri uri)
    {
        string name = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
        return string.IsNullOrWhiteSpace(name) ? uri.Host : name;
    }

    private static LinkPreview WithAbsoluteFiles(LinkPreview preview, string folder) => preview with
    {
        FaviconFile = Existing(folder, preview.FaviconFile),
        ImageFile = Existing(folder, preview.ImageFile)
    };

    private static string? Existing(string folder, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string path = Path.Combine(folder, Path.GetFileName(name));
        return File.Exists(path) ? path : null;
    }

    private static void ReplaceFolder(string staging, string target)
    {
        lock (ReplaceGate)
        {
            string? backup = null;
            if (Directory.Exists(target))
            {
                // What the card's browser kept of the page stays until it keeps something newer.
                foreach (string kept in new[] { ReaderFile, PagePictureFile }.Where(k => File.Exists(Path.Combine(target, k)) && !File.Exists(Path.Combine(staging, k))))
                {
                    File.Copy(Path.Combine(target, kept), Path.Combine(staging, kept));
                }

                backup = target + ".old-" + Guid.NewGuid().ToString("N")[..8];
                Move(target, backup);
            }

            Directory.Move(staging, target);
            if (backup is not null)
            {
                TryDeleteFolder(backup);
            }
        }
    }

    /// <summary>Another card with the same address may be reading a file for a moment.</summary>
    private static void Move(string from, string to)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(60);
            }
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still open (an image being shown) is removed on a later refresh.
        }
    }

    private static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 6,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };
}
