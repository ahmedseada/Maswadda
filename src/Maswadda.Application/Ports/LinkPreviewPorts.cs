namespace Maswadda.Application.Ports;

/// <summary>
/// A link's fetched page preview, cached in the vault next to its favicon and preview image. When returned by
/// <see cref="ILinkPreviewService"/>, <see cref="FaviconFile"/> and <see cref="ImageFile"/> are absolute paths of the
/// cached files (the cache's JSON stores only their names).
/// </summary>
public sealed record LinkPreview
{
    /// <summary>The URL the card points at (the cache key).</summary>
    public required string Url { get; init; }

    /// <summary>The address the page was finally served from (after redirects), when different.</summary>
    public string? FinalUrl { get; init; }

    public string? Title { get; init; }

    public string? Description { get; init; }

    public string? SiteName { get; init; }

    public string? ImageUrl { get; init; }

    public string? FaviconUrl { get; init; }

    /// <summary>Cached favicon file (absolute when returned by the service), or null.</summary>
    public string? FaviconFile { get; init; }

    /// <summary>Cached preview image file (absolute when returned by the service), or null.</summary>
    public string? ImageFile { get; init; }

    public DateTimeOffset FetchedAt { get; init; }
}

/// <summary>Why a page could not be fetched; each kind has a plain-language message.</summary>
public enum LinkPreviewFailure
{
    InvalidUrl = 0,
    Offline = 1,
    Timeout = 2,
    HttpError = 3,
    Unreachable = 4,
    Cancelled = 5
}

/// <summary>A failed fetch, with a message fit for the card and a toast.</summary>
public sealed class LinkPreviewException : Exception
{
    public LinkPreviewException(LinkPreviewFailure failure, string message, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
    }

    public LinkPreviewFailure Failure { get; }
}

/// <summary>
/// Fetches a web page's title, description, favicon and preview image, and caches them in the vault. Nothing here
/// runs on its own: the Link card calls <see cref="FetchAsync"/> only when the user creates a link, changes its URL or
/// presses Refresh, and reads the cache (no network) otherwise.
/// </summary>
public interface ILinkPreviewService
{
    /// <summary>The cached preview for <paramref name="url"/>, or null (no network access).</summary>
    LinkPreview? TryLoadCached(string url);

    /// <summary>Downloads the page and its images, replaces the cache and returns the preview.</summary>
    /// <exception cref="LinkPreviewException">The page could not be fetched (offline, timeout, HTTP error, bad URL).</exception>
    Task<LinkPreview> FetchAsync(string url, CancellationToken ct = default);

    // ---- What the card keeps of the page itself, so that it can be read and seen again without the network ----

    /// <summary>The page's content as Markdown (<see cref="Elements.WebPageReader"/>), or null when it was never kept.</summary>
    string? TryLoadReader(string url) => null;

    /// <summary>
    /// Keeps the content of a page that the card's browser has loaded, and returns it. An empty page returns null and
    /// changes nothing.
    /// </summary>
    string? KeepReader(string url, string html, Uri address) => null;

    /// <summary>The last picture of the page in the card, or null.</summary>
    byte[]? TryLoadPagePicture(string url) => null;

    void KeepPagePicture(string url, byte[] picture)
    {
    }

    /// <summary>
    /// The file of a picture in the page's content: the kept one, else downloaded and kept. Null when it cannot be had.
    /// A page on the web cannot make this computer ask an address on its own network.
    /// </summary>
    Task<string?> ReaderPictureAsync(string url, string pictureUrl, CancellationToken ct = default) => Task.FromResult<string?>(null);
}
