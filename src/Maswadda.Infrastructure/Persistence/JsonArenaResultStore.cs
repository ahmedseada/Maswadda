using System.Text.Json;
using System.Text.Json.Serialization;
using Maswadda.Application.Arena;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>
/// Stores model-arena runs (L4.10) as one JSON file in the data folder (<c>arena-results.json</c>), the most recent
/// <see cref="MaxRuns"/> kept. Written to a temporary file and moved into place, so a crash never leaves half a file.
/// </summary>
public sealed class JsonArenaResultStore : IArenaResultStore
{
    /// <summary>Runs kept; the oldest go first.</summary>
    public const int MaxRuns = 200;

    /// <summary>Longest output text kept per answer.</summary>
    public const int MaxStoredOutputChars = 8_000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;
    private readonly ILogger<JsonArenaResultStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonArenaResultStore(MaswaddaStorageOptions options, ILogger<JsonArenaResultStore> logger)
        : this(Path.Combine((options ?? throw new ArgumentNullException(nameof(options))).DataDirectory, "arena-results.json"), logger)
    {
    }

    public JsonArenaResultStore(string filePath, ILogger<JsonArenaResultStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = filePath;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string FilePath => _path;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArenaRunRecord>> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReadAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(ArenaRunRecord run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            List<ArenaRunRecord> runs = [.. await ReadAsync(ct).ConfigureAwait(false)];
            ArenaRunRecord trimmed = run with
            {
                Outputs = [.. run.Outputs.Select(o => o.Text.Length > MaxStoredOutputChars ? o with { Text = o.Text[..MaxStoredOutputChars] } : o)]
            };

            int existing = runs.FindIndex(r => r.Id == run.Id);
            if (existing >= 0)
            {
                runs[existing] = trimmed;
            }
            else
            {
                runs.Add(trimmed);
            }

            runs = [.. runs.OrderBy(r => r.CreatedAt).TakeLast(MaxRuns)];

            string? folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            string temp = _path + ".tmp";
            await using (FileStream stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, new StoredRuns(1, runs), JsonOptions, ct).ConfigureAwait(false);
            }

            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<ArenaRunRecord>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            await using FileStream stream = File.OpenRead(_path);
            StoredRuns? stored = await JsonSerializer.DeserializeAsync<StoredRuns>(stream, JsonOptions, ct).ConfigureAwait(false);
            return stored?.Runs?.OrderBy(r => r.CreatedAt).ToList() ?? [];
        }
        catch (JsonException ex)
        {
            // Keep the unreadable file for inspection and start a fresh history.
            string aside = _path + $".unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            _logger.LogWarning(ex, "Arena results file {Path} is unreadable; moved aside to {Aside}.", _path, aside);
            try
            {
                File.Move(_path, aside, overwrite: true);
            }
            catch (IOException moveEx)
            {
                _logger.LogDebug(moveEx, "Could not move the unreadable arena results file aside.");
            }

            return [];
        }
    }

    private sealed record StoredRuns(int Version, IReadOnlyList<ArenaRunRecord> Runs);
}
