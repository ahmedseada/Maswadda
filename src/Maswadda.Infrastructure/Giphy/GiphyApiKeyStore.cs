using System.Security.Cryptography;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Giphy;

/// <summary>
/// Stores the GIPHY API key in <see cref="AppSettings.GiphyApiKeyProtected"/>, encrypted with
/// <see cref="ISecretProtector"/> (DPAPI, current Windows user), so the SQLite database never holds it in plain text.
/// </summary>
public sealed class GiphyApiKeyStore : IGiphyApiKeyStore
{
    private readonly ISettingsService _settings;
    private readonly ISecretProtector _protector;
    private readonly ILogger _logger;
    private readonly object _cacheGate = new();
    private string? _cachedProtected;
    private string? _cachedKey;

    public GiphyApiKeyStore(ISettingsService settings, ISecretProtector protector, ILogger<GiphyApiKeyStore>? logger = null)
    {
        _settings = settings;
        _protector = protector;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public bool HasKey => GetKey() is not null;

    public string? GetKey()
    {
        string? stored = _settings.Current.GiphyApiKeyProtected;
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        lock (_cacheGate)
        {
            if (string.Equals(stored, _cachedProtected, StringComparison.Ordinal))
            {
                return _cachedKey;
            }
        }

        string? key;
        try
        {
            key = _protector.Unprotect(stored);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            // Another Windows account or machine encrypted it: treat as missing so the picker asks for the key again.
            _logger.LogWarning(ex, "The stored GIPHY API key could not be decrypted for this Windows account.");
            key = null;
        }

        lock (_cacheGate)
        {
            _cachedProtected = stored;
            _cachedKey = string.IsNullOrWhiteSpace(key) ? null : key;
            return _cachedKey;
        }
    }

    public async Task SaveKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        string trimmed = (apiKey ?? string.Empty).Trim();
        string? protectedValue = trimmed.Length == 0 ? null : _protector.Protect(trimmed);
        AppSettings updated = _settings.Current with { GiphyApiKeyProtected = protectedValue };
        await _settings.SaveAsync(updated, ct).ConfigureAwait(false);

        lock (_cacheGate)
        {
            _cachedProtected = protectedValue;
            _cachedKey = trimmed.Length == 0 ? null : trimmed;
        }

        _logger.LogInformation(trimmed.Length == 0 ? "GIPHY API key removed." : "GIPHY API key saved (DPAPI-encrypted).");
    }
}
