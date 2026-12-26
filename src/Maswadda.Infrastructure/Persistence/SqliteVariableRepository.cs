using Maswadda.Application.Variables;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>Schema of the variables: one new table, so no other table changes. Deleting a pad deletes its variables.</summary>
internal static class SqliteVariableSchema
{
    // A set key, not a sequence, like 326: other branches add the next numbers (9, 10, ...).
    public const int MigrationVersion = 327;

    public static async Task ApplyAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS variables (
                    id TEXT PRIMARY KEY,
                    board_id TEXT NULL REFERENCES boards(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    value TEXT NOT NULL,
                    description TEXT NULL,
                    is_secret INTEGER NOT NULL DEFAULT 0,
                    updated_at TEXT NOT NULL
                );

                CREATE UNIQUE INDEX IF NOT EXISTS ux_variables_scope_name ON variables (IFNULL(board_id, ''), name COLLATE NOCASE);

                INSERT OR IGNORE INTO schema_migrations (version, applied_at, description)
                VALUES (@version, @appliedAt, 'Add variables (of a pad or of the whole app)');
                """;
            cmd.Parameters.AddWithValue("@version", MigrationVersion);
            cmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}

/// <summary>The variables in the app's database. Secret values arrive here already encrypted.</summary>
public sealed class SqliteVariableRepository(SqliteConnectionFactory connections) : IVariableRepository
{
    public async Task<IReadOnlyList<PadVariable>> LoadAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, board_id, name, value, description, is_secret, is_quick_word FROM variables ORDER BY rowid;";
        List<PadVariable> all = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            all.Add(new PadVariable
            {
                Id = Guid.Parse(reader.GetString(0)),
                BoardId = SqlitePersistenceHelpers.ReadNullableString(reader, 1) is { } board ? Guid.Parse(board) : null,
                Name = reader.GetString(2),
                Stored = reader.GetString(3),
                Description = SqlitePersistenceHelpers.ReadNullableString(reader, 4),
                IsSecret = reader.GetInt32(5) != 0,
                IsQuickWord = reader.GetInt32(6) != 0
            });
        }

        return all;
    }

    public async Task SaveAsync(PadVariable variable, Guid? replacedId, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(variable);
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM variables WHERE id = @replaced;
                INSERT INTO variables (id, board_id, name, value, description, is_secret, is_quick_word, updated_at)
                VALUES (@id, @board, @name, @value, @description, @secret, @quick, @now)
                ON CONFLICT(id) DO UPDATE SET
                    board_id = excluded.board_id,
                    name = excluded.name,
                    value = excluded.value,
                    description = excluded.description,
                    is_secret = excluded.is_secret,
                    is_quick_word = excluded.is_quick_word,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("@replaced", SqlitePersistenceHelpers.ToDbValue(replacedId?.ToString("D")));
            cmd.Parameters.AddWithValue("@id", variable.Id.ToString("D"));
            cmd.Parameters.AddWithValue("@board", SqlitePersistenceHelpers.ToDbValue(variable.BoardId?.ToString("D")));
            cmd.Parameters.AddWithValue("@name", variable.Name);
            cmd.Parameters.AddWithValue("@value", variable.Stored);
            cmd.Parameters.AddWithValue("@description", SqlitePersistenceHelpers.ToDbValue(variable.Description));
            cmd.Parameters.AddWithValue("@secret", variable.IsSecret ? 1 : 0);
            cmd.Parameters.AddWithValue("@quick", variable.IsQuickWord ? 1 : 0);
            cmd.Parameters.AddWithValue("@now", SqlitePersistenceHelpers.FormatTimestamp(now));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM variables WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", id.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
