using System.Globalization;
using Maswadda.Application.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>
/// Validation badges (one row per card, deleted with the card through the foreign key) and per-folder command
/// overrides. The two tables are created on first use so this feature adds no step to the shared migrator.
/// </summary>
/// <remarks>WAVE2-MERGE: these CREATE TABLE IF NOT EXISTS statements can move into SqliteSchemaMigrator as a numbered migration.</remarks>
public sealed class SqliteValidationResultRepository : IValidationResultRepository
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS validation_results (
            item_id TEXT PRIMARY KEY REFERENCES canvas_items(id) ON DELETE CASCADE,
            board_id TEXT NOT NULL,
            status INTEGER NOT NULL,
            result_json TEXT NOT NULL,
            result_item_id TEXT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_validation_results_board ON validation_results(board_id);
        CREATE TABLE IF NOT EXISTS validation_folder_overrides (
            folder_key TEXT PRIMARY KEY,
            override_json TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        """;

    private readonly SqliteConnectionFactory _connections;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public SqliteValidationResultRepository(SqliteConnectionFactory connections, ILogger<SqliteValidationResultRepository>? logger = null)
    {
        _connections = connections;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public async Task<IReadOnlyList<StoredValidationResult>> GetAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: false, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_id, board_id, result_json, result_item_id FROM validation_results;";
        var list = new List<StoredValidationResult>();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (Read(reader) is { } stored)
            {
                list.Add(stored);
            }
        }

        return list;
    }

    public async Task<StoredValidationResult?> GetAsync(Guid itemId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: false, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_id, board_id, result_json, result_item_id FROM validation_results WHERE item_id = $id;";
        cmd.Parameters.AddWithValue("$id", itemId.ToString());
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task SaveAsync(StoredValidationResult result, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: true, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO validation_results (item_id, board_id, status, result_json, result_item_id, updated_at)
            VALUES ($id, $board, $status, $json, $resultItem, $now)
            ON CONFLICT(item_id) DO UPDATE SET
                board_id = excluded.board_id,
                status = excluded.status,
                result_json = excluded.result_json,
                result_item_id = excluded.result_item_id,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", result.ItemId.ToString());
        cmd.Parameters.AddWithValue("$board", result.BoardId.ToString());
        cmd.Parameters.AddWithValue("$status", (int)result.Result.Status);
        cmd.Parameters.AddWithValue("$json", ValidationJson.Serialize(result.Result));
        cmd.Parameters.AddWithValue("$resultItem", (object?)result.ResultItemId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid itemId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: true, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM validation_results WHERE item_id = $id;";
        cmd.Parameters.AddWithValue("$id", itemId.ToString());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ValidationOverride?> GetOverrideAsync(string folderPath, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: false, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT override_json FROM validation_folder_overrides WHERE folder_key = $key;";
        cmd.Parameters.AddWithValue("$key", FolderKey(folderPath));
        object? json = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        try
        {
            return json is string text ? ValidationJson.Deserialize<ValidationOverride>(text) : null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring an unreadable validation override for {Folder}.", folderPath);
            return null;
        }
    }

    public async Task SaveOverrideAsync(ValidationOverride value, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: true, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO validation_folder_overrides (folder_key, override_json, updated_at) VALUES ($key, $json, $now)
            ON CONFLICT(folder_key) DO UPDATE SET override_json = excluded.override_json, updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$key", FolderKey(value.FolderPath));
        cmd.Parameters.AddWithValue("$json", ValidationJson.Serialize(value));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteOverrideAsync(string folderPath, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await OpenAsync(toWrite: true, ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM validation_folder_overrides WHERE folder_key = $key;";
        cmd.Parameters.AddWithValue("$key", FolderKey(folderPath));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Same folder, same key: full path, no trailing separator, case-insensitive (Windows).</summary>
    public static string FolderKey(string folderPath)
    {
        string trimmed = folderPath.Trim().Trim('"');
        try
        {
            trimmed = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return trimmed.TrimEnd('\\', '/').ToUpperInvariant();
    }

    private StoredValidationResult? Read(SqliteDataReader reader)
    {
        try
        {
            ValidationResult? result = ValidationJson.Deserialize<ValidationResult>(reader.GetString(2));
            if (result is null || !Guid.TryParse(reader.GetString(0), out Guid itemId) || !Guid.TryParse(reader.GetString(1), out Guid boardId))
            {
                return null;
            }

            Guid? resultItem = !reader.IsDBNull(3) && Guid.TryParse(reader.GetString(3), out Guid r) ? r : null;
            return new StoredValidationResult(itemId, boardId, result, resultItem);
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "Skipping an unreadable validation result row.");
            return null;
        }
    }

    private async Task<SqliteConnection> OpenAsync(bool toWrite, CancellationToken ct)
    {
        SqliteConnection connection = toWrite || !_schemaReady ? await _connections.OpenToWriteAsync(ct) : await _connections.OpenToReadAsync(ct);
        if (_schemaReady)
        {
            return connection;
        }

        try
        {
            await _schemaGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_schemaReady)
                {
                    await using SqliteCommand cmd = connection.CreateCommand();
                    cmd.CommandText = Schema;
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    _schemaReady = true;
                }
            }
            finally
            {
                _schemaGate.Release();
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
