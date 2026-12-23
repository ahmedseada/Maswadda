using Maswadda.Application.Giphy;

namespace Maswadda.Application.Ports;

/// <summary>GIPHY search, trending and media download (implemented over HTTPS in Infrastructure).</summary>
public interface IGiphyClient
{
    /// <summary>Searches (<see cref="GiphyQuery.Text"/> set) or lists trending items of one kind.</summary>
    Task<GiphyResult<GiphyPage>> GetPageAsync(GiphyQuery query, CancellationToken ct = default);

    /// <summary>Downloads one rendition (GIPHY media hosts only), refusing files larger than <paramref name="maxBytes"/>.</summary>
    Task<GiphyResult<byte[]>> DownloadAsync(Uri mediaUrl, long maxBytes, CancellationToken ct = default);
}

/// <summary>Keeps the user's GIPHY API key encrypted (DPAPI, current Windows user) inside the app settings.</summary>
public interface IGiphyApiKeyStore
{
    /// <summary>True when a key is stored and can be decrypted by this Windows account.</summary>
    bool HasKey { get; }

    /// <summary>The decrypted key, or null when none is stored or it cannot be decrypted.</summary>
    string? GetKey();

    /// <summary>Encrypts and saves <paramref name="apiKey"/>; null or blank removes the stored key.</summary>
    Task SaveKeyAsync(string? apiKey, CancellationToken ct = default);
}
