using Maswadda.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>Schema of the Launcher: new tables only. A run keeps the app's name, so the history outlives a deleted app.</summary>
internal static class SqliteLauncherSchema
{
    // A set key, not a sequence, like 326 and 327.
    public const int MigrationVersion = 328;

    public static async Task ApplyAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS launcher_types (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    is_project INTEGER NOT NULL,
                    start_command TEXT NOT NULL DEFAULT '',
                    entry_point TEXT NOT NULL DEFAULT '',
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    import_key TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS launcher_ides (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    program TEXT NOT NULL,
                    type_id TEXT NULL REFERENCES launcher_types(id) ON DELETE CASCADE,
                    is_default INTEGER NOT NULL DEFAULT 0,
                    uses_entry_point INTEGER NOT NULL DEFAULT 0,
                    import_key TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS launcher_apps (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    path TEXT NOT NULL,
                    type_id TEXT NULL REFERENCES launcher_types(id) ON DELETE SET NULL,
                    arguments TEXT NOT NULL DEFAULT '',
                    start_command TEXT NOT NULL DEFAULT '',
                    port TEXT NOT NULL DEFAULT '',
                    ide_id TEXT NULL REFERENCES launcher_ides(id) ON DELETE SET NULL,
                    is_enabled INTEGER NOT NULL DEFAULT 1,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    import_key TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS launcher_app_variables (
                    app_id TEXT NOT NULL REFERENCES launcher_apps(id) ON DELETE CASCADE,
                    name TEXT NOT NULL COLLATE NOCASE,
                    value TEXT NOT NULL,
                    is_secret INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (app_id, name)
                );

                CREATE TABLE IF NOT EXISTS launcher_environments (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    import_key TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS launcher_environment_apps (
                    environment_id TEXT NOT NULL REFERENCES launcher_environments(id) ON DELETE CASCADE,
                    app_id TEXT NOT NULL REFERENCES launcher_apps(id) ON DELETE CASCADE,
                    run INTEGER NOT NULL DEFAULT 1,
                    open_in_ide INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (environment_id, app_id)
                );

                CREATE TABLE IF NOT EXISTS launcher_runs (
                    id TEXT PRIMARY KEY,
                    app_id TEXT NOT NULL,
                    app_name TEXT NOT NULL,
                    started_at TEXT NOT NULL,
                    ended_at TEXT NULL,
                    exit_code INTEGER NULL,
                    outcome INTEGER NOT NULL DEFAULT 0,
                    definition TEXT NOT NULL DEFAULT ''
                );

                CREATE INDEX IF NOT EXISTS ix_launcher_runs_app ON launcher_runs (app_id, started_at);
                CREATE UNIQUE INDEX IF NOT EXISTS ux_launcher_apps_import ON launcher_apps (import_key) WHERE import_key IS NOT NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS ux_launcher_environments_import ON launcher_environments (import_key) WHERE import_key IS NOT NULL;

                INSERT OR IGNORE INTO schema_migrations (version, applied_at, description)
                VALUES (@version, @appliedAt, 'Add the Launcher: apps, types, IDEs, environments and runs');
                """;
            cmd.Parameters.AddWithValue("@version", MigrationVersion);
            cmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
