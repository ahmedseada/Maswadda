using System.Text.Json;
using System.Text.Json.Serialization;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite-backed implementation of <see cref="ISettingsService"/> with in-memory caching.</summary>
public sealed class SqliteSettingsService : ISettingsService, IDisposable
{
    private const string SettingsKey = "app_settings";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteSettingsService> _logger;
    private readonly IDateTimeProvider? _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Lock _notifyLock = new();
    private Task _notified = Task.CompletedTask;
    private AppSettings _current = AppSettings.Default;
    private bool _disposed;

    public SqliteSettingsService(
        SqliteConnectionFactory connectionFactory,
        ILogger<SqliteSettingsService> logger,
        IDateTimeProvider? clock = null)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
        _clock = clock;
    }

    public AppSettings Current => Volatile.Read(ref _current);

    public event Action<AppSettings>? SettingsChanged;

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AppSettings before = Current;

        await _gate.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // off the caller's thread
        try
        {
            await using SqliteConnection connection = await _connectionFactory.OpenToReadAsync(ct);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT value_json FROM app_settings WHERE key = @key LIMIT 1;";
            cmd.Parameters.AddWithValue("@key", SettingsKey);

            object? scalar = await cmd.ExecuteScalarAsync(ct);
            string? json = scalar as string;
            AppSettings resolved = ParseSettingsOrDefault(json);

            return Interlocked.CompareExchange(ref _current, resolved, before) == before ? resolved : Current; // changed meanwhile: that is newer
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(settings);

        await PersistSettingsAsync(settings, ct);
        await NotifyAsync(settings);
    }

    public async Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        AppSettings defaults = AppSettings.Default;
        await PersistSettingsAsync(defaults, ct);
        await NotifyAsync(defaults);
        return defaults;
    }

    // Handlers unload models, read folders and ask devices; on the caller's thread, the window's, they froze the app.
    private Task NotifyAsync(AppSettings settings)
    {
        lock (_notifyLock)
        {
            return _notified = _notified.ContinueWith(_ => SettingsChanged?.Invoke(settings), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private async Task PersistSettingsAsync(AppSettings settings, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        DateTimeOffset now = _clock?.UtcNow ?? DateTimeOffset.UtcNow;

        // Current changes at once: the next change is made from it, also while this one still waits to be written.
        AppSettings before = Interlocked.Exchange(ref _current, settings);
        try
        {
            await WriteAsync(json, now, ct).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.CompareExchange(ref _current, before, settings);
            throw;
        }
    }

    private async Task WriteAsync(string json, DateTimeOffset now, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); // off the caller's thread
        try
        {
            await using SqliteConnection connection = await _connectionFactory.OpenToWriteAsync(ct);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value_json, updated_at)
                VALUES (@key, @valueJson, @updatedAt)
                ON CONFLICT(key) DO UPDATE SET
                    value_json = excluded.value_json,
                    updated_at = excluded.updated_at;
                """;

            cmd.Parameters.AddWithValue("@key", SettingsKey);
            cmd.Parameters.AddWithValue("@valueJson", json);
            cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(now));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private AppSettings ParseSettingsOrDefault(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return AppSettings.Default;
        }

        try
        {
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (parsed is null)
            {
                _logger.LogWarning("Stored app_settings JSON deserialized to null; falling back to defaults.");
                return AppSettings.Default;
            }

            return parsed;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Corrupt app_settings JSON detected; falling back to default settings.");
            return AppSettings.Default;
        }
    }
}
