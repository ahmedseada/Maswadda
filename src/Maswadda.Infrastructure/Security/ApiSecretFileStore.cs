using System.Security.Cryptography;
using System.Text.Json;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Security;

/// <summary>
/// One small file per card in <c>api-requests</c> of the data folder, with every value encrypted by
/// <see cref="ISecretProtector"/>. The files of deleted cards go away at the next start, so that Undo can bring a card back whole.
/// </summary>
public sealed class ApiSecretFileStore : IApiSecretStore
{
    private readonly object _gate = new();
    private readonly string _folder;
    private readonly ISecretProtector _protector;
    private readonly ICanvasItemRepository _cards;
    private readonly ILogger<ApiSecretFileStore> _logger;

    public ApiSecretFileStore(MaswaddaStorageOptions options, ISecretProtector protector, ICanvasItemRepository cards, ILogger<ApiSecretFileStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _folder = Path.Combine(options.DataDirectory, "api-requests");
        _protector = protector;
        _cards = cards;
        _logger = logger;
        // The list is taken now: a card made later in this run is never in it.
        string[] files = Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.json") : [];
        Cleanup = Task.Run(() => RemoveOrphansAsync(files));
    }

    /// <summary>Ends when the files of deleted cards are gone.</summary>
    public Task Cleanup { get; }

    public IReadOnlyCollection<string> Keys(Guid cardId)
    {
        lock (_gate)
        {
            return Read(cardId).Keys;
        }
    }

    public string? Get(Guid cardId, string key)
    {
        lock (_gate)
        {
            if (!Read(cardId).TryGetValue(key, out string? value))
            {
                return null;
            }

            try
            {
                return _protector.Unprotect(value);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                // Another Windows user or computer wrote it: the user must enter it again.
                _logger.LogWarning("A saved value of an API Request card can't be decrypted ({Reason}).", ex.GetType().Name);
                return null;
            }
        }
    }

    public void Set(Guid cardId, string key, string? value)
    {
        lock (_gate)
        {
            Dictionary<string, string> values = Read(cardId);
            if (string.IsNullOrEmpty(value))
            {
                if (!values.Remove(key))
                {
                    return;
                }
            }
            else
            {
                values[key] = _protector.Protect(value);
            }

            string path = PathOf(cardId);
            if (values.Count == 0)
            {
                File.Delete(path);
                return;
            }

            Directory.CreateDirectory(_folder);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(values));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    public void Move(Guid from, Guid to)
    {
        lock (_gate)
        {
            if (File.Exists(PathOf(from)))
            {
                File.Move(PathOf(from), PathOf(to), overwrite: true);
            }
        }
    }

    private string PathOf(Guid cardId) => Path.Combine(_folder, $"{cardId:N}.json");

    private Dictionary<string, string> Read(Guid cardId)
    {
        string path = PathOf(cardId);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task RemoveOrphansAsync(string[] files)
    {
        try
        {
            foreach (string file in files)
            {
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out Guid cardId) && await _cards.GetByIdAsync(cardId).ConfigureAwait(false) is null)
                {
                    lock (_gate)
                    {
                        File.Delete(file);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // The next start tries again.
            _logger.LogWarning(ex, "Removing the saved values of deleted API Request cards failed.");
        }
    }
}
