using System.Text.Json;
using System.Text.Json.Nodes;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Storage;

/// <summary><see cref="IUiStateStore"/> kept in one JSON file (ui-state.json) in the data folder.</summary>
public sealed class JsonFileUiStateStore : IUiStateStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private readonly ILogger<JsonFileUiStateStore> _logger;

    public JsonFileUiStateStore(MaswaddaStorageOptions options, ILogger<JsonFileUiStateStore> logger)
    {
        _path = Path.Combine(options.DataDirectory, "ui-state.json");
        _logger = logger;
    }

    public async Task<T?> LoadAsync<T>(string key, CancellationToken ct = default) where T : class
    {
        await _gate.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // off the caller's thread
        try
        {
            JsonObject root = await ReadRootAsync(ct).ConfigureAwait(false);
            return root[key]?.Deserialize<T>(Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Ignoring unreadable UI state for {Key}.", key);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync<T>(string key, T value, CancellationToken ct = default) where T : class
    {
        JsonNode? node = JsonSerializer.SerializeToNode(value, Options); // now: the value can change while this waits
        await _gate.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            JsonObject root = await ReadRootAsync(ct).ConfigureAwait(false);
            root[key] = node;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, root.ToJsonString(Options), ct).ConfigureAwait(false);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<JsonObject> ReadRootAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            string json = await File.ReadAllTextAsync(_path, ct).ConfigureAwait(false);
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "UI state file is corrupt; starting fresh.");
            return [];
        }
    }
}
