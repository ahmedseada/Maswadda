using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>
/// Schema for per-pad AI settings (L3.26): <c>board_ai_settings</c> (one row per pad, its persona) and
/// <c>ai_personas</c> (custom persona presets). New tables only, so the boards table is untouched.
/// </summary>
internal static class SqliteAiPersonaSchema
{
    // WAVE2-MERGE: version numbers are set keys, not a sequence. 326 (for L3.26) was picked so it can't collide with
    // the next sequential migrations other wave-2 branches add (7, 8, ...). Keep it as is when merging.
    public const int MigrationVersion = 326;

    public const string Description = "Add board_ai_settings and ai_personas (per-pad AI persona, L3.26)";

    public static async Task ApplyAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS ai_personas (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    instructions TEXT NOT NULL DEFAULT '',
                    tone TEXT NULL,
                    language INTEGER NOT NULL DEFAULT 0,
                    output_format TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS board_ai_settings (
                    board_id TEXT PRIMARY KEY REFERENCES boards(id) ON DELETE CASCADE,
                    persona_id TEXT NULL,
                    updated_at TEXT NOT NULL
                );

                INSERT OR IGNORE INTO schema_migrations (version, applied_at, description)
                VALUES (@version, @appliedAt, @description);
                """;
            cmd.Parameters.AddWithValue("@version", MigrationVersion);
            cmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
            cmd.Parameters.AddWithValue("@description", Description);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
