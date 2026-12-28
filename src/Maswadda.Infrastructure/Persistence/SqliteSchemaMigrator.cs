using System.Globalization;
using System.Text;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Launcher;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>Initializes and migrates the Maswadda SQLite schema and FTS5 full-text index.</summary>
public sealed class SqliteSchemaMigrator
{
    private readonly MaswaddaStorageOptions _options;
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteSchemaMigrator> _logger;

    public SqliteSchemaMigrator(
        MaswaddaStorageOptions options,
        SqliteConnectionFactory connectionFactory,
        ILogger<SqliteSchemaMigrator> logger)
    {
        _options = options;
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    /// <summary>Ensures storage directories exist and applies pending schema migrations.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(_options.DataDirectory);
        string? dbDir = Path.GetDirectoryName(_options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);

        await using (SqliteCommand bootstrapCmd = connection.CreateCommand())
        {
            bootstrapCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_at TEXT NOT NULL,
                    description TEXT NOT NULL
                );
                """;
            await bootstrapCmd.ExecuteNonQueryAsync(ct);
        }

        HashSet<int> appliedVersions = await LoadAppliedVersionsAsync(connection, ct);
        if (!appliedVersions.Contains(1))
        {
            await ApplyMigrationV1Async(connection, ct);
        }

        if (!appliedVersions.Contains(2))
        {
            await ApplyMigrationV2Async(connection, ct);
        }

        if (!appliedVersions.Contains(3))
        {
            await ApplyMigrationV3Async(connection, ct);
        }

        if (!appliedVersions.Contains(4))
        {
            await ApplyMigrationV4Async(connection, ct);
        }

        if (!appliedVersions.Contains(5))
        {
            await ApplyMigrationV5Async(connection, ct);
        }

        if (!appliedVersions.Contains(6))
        {
            await ApplyMigrationV6Async(connection, ct);
        }

        if (!appliedVersions.Contains(7))
        {
            await ApplyColumnMigrationAsync(
                connection,
                version: 7,
                description: "Add common card metadata JSON (reactions and per-card element settings)",
                columns: [("metadata", "TEXT NULL")],
                ct);
        }

        if (!appliedVersions.Contains(8))
        {
            await ApplyColumnMigrationAsync(
                connection,
                version: 8,
                description: "Add the pad's linked project folder",
                tableName: "boards",
                columns: [("project_folder", "TEXT NULL")],
                ct);
        }

        if (!appliedVersions.Contains(SqliteAiPersonaSchema.MigrationVersion))
        {
            await SqliteAiPersonaSchema.ApplyAsync(connection, ct);
            _logger.LogInformation("Applied SQLite schema migration v{Version} at {DatabasePath}", SqliteAiPersonaSchema.MigrationVersion, _options.DatabasePath);
        }

        if (!appliedVersions.Contains(SqliteVariableSchema.MigrationVersion))
        {
            await SqliteVariableSchema.ApplyAsync(connection, ct);
            _logger.LogInformation("Applied SQLite schema migration v{Version} at {DatabasePath}", SqliteVariableSchema.MigrationVersion, _options.DatabasePath);
        }

        if (!appliedVersions.Contains(SqliteLauncherSchema.MigrationVersion))
        {
            await SqliteLauncherSchema.ApplyAsync(connection, ct);
            _logger.LogInformation("Applied SQLite schema migration v{Version} at {DatabasePath}", SqliteLauncherSchema.MigrationVersion, _options.DatabasePath);
        }

        if (!appliedVersions.Contains(329))
        {
            await ApplyColumnMigrationAsync(
                connection,
                version: 329,
                description: "Add the pad's own agent for Send to Agent",
                tableName: "boards",
                columns: [("agent_command", "TEXT NULL")],
                ct);
        }

        if (!appliedVersions.Contains(330))
        {
            await ApplyColumnMigrationAsync(
                connection,
                version: 330,
                description: "Add quick words (a variable offered when its name is typed)",
                tableName: "variables",
                columns: [("is_quick_word", "INTEGER NOT NULL DEFAULT 0")],
                ct);
        }

        if (!appliedVersions.Contains(EnvironmentCardLists.MigrationVersion))
        {
            await EnvironmentCardLists.ApplyAsync(connection, ct);
            _logger.LogInformation("Applied SQLite schema migration v{Version} at {DatabasePath}", EnvironmentCardLists.MigrationVersion, _options.DatabasePath);
        }
    }

    /// <summary>
    /// Converts arbitrary user search text into a safe FTS5 prefix-match expression,
    /// or returns <c>null</c> when the input lacks indexable word tokens.
    /// </summary>
    public static string? BuildSafeFtsQuery(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return null;
        }

        List<string> tokens = [];
        StringBuilder current = new();

        foreach (char ch in rawQuery)
        {
            if (char.IsLetterOrDigit(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                current.Append(ch);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        StringBuilder ftsBuilder = new();
        foreach (string token in tokens)
        {
            // Token only contains letters/digits/combining marks, wrapped in quotes as a safe FTS5 prefix term.
            if (ftsBuilder.Length > 0)
            {
                ftsBuilder.Append(' ');
            }

            string escaped = token.Replace("\"", "\"\"");
            ftsBuilder.Append('"').Append(escaped).Append("\"*");
        }

        return ftsBuilder.ToString();
    }

    private static async Task<HashSet<int>> LoadAppliedVersionsAsync(SqliteConnection connection, CancellationToken ct)
    {
        HashSet<int> versions = [];
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT version FROM schema_migrations;";
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private async Task ApplyMigrationV1Async(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS board_folders (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                is_collapsed INTEGER NOT NULL DEFAULT 0,
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS boards (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                description TEXT NULL,
                pan_x REAL NOT NULL,
                pan_y REAL NOT NULL,
                zoom REAL NOT NULL,
                is_grid_snap_enabled INTEGER NOT NULL DEFAULT 0,
                folder_id TEXT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                sort_order INTEGER NOT NULL DEFAULT 0,
                show_code_line_numbers INTEGER NOT NULL DEFAULT 1,
                canvas_background TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS canvas_items (
                id TEXT PRIMARY KEY,
                board_id TEXT NOT NULL REFERENCES boards(id) ON DELETE CASCADE,
                item_type INTEGER NOT NULL,
                title TEXT NOT NULL,
                text_content TEXT NULL,
                storage_mode INTEGER NOT NULL,
                file_path TEXT NULL,
                original_file_name TEXT NULL,
                mime_type TEXT NULL,
                file_size_bytes INTEGER NULL,
                duration_ms INTEGER NULL,
                x REAL NOT NULL,
                y REAL NOT NULL,
                width REAL NOT NULL,
                height REAL NOT NULL,
                z_index INTEGER NOT NULL,
                accent_color TEXT NULL,
                is_minimal INTEGER NOT NULL DEFAULT 0,
                text_alignment INTEGER NOT NULL DEFAULT 0,
                font_family TEXT NULL,
                font_size REAL NULL,
                is_bold INTEGER NOT NULL DEFAULT 0,
                is_italic INTEGER NOT NULL DEFAULT 0,
                text_color TEXT NULL,
                background_color TEXT NULL,
                is_collapsed INTEGER NOT NULL DEFAULT 0,
                is_task INTEGER NOT NULL DEFAULT 0,
                is_task_done INTEGER NOT NULL DEFAULT 0,
                border_color TEXT NULL,
                code_language TEXT NULL,
                show_code_line_numbers INTEGER NULL,
                bullet_marker_style TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS canvas_connections (
                id TEXT PRIMARY KEY,
                board_id TEXT NOT NULL REFERENCES boards(id) ON DELETE CASCADE,
                source_item_id TEXT NOT NULL REFERENCES canvas_items(id) ON DELETE CASCADE,
                target_item_id TEXT NOT NULL REFERENCES canvas_items(id) ON DELETE CASCADE,
                label TEXT NULL,
                style INTEGER NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_canvas_items_board_id ON canvas_items(board_id);
            CREATE INDEX IF NOT EXISTS ix_canvas_items_board_z ON canvas_items(board_id, z_index);
            CREATE INDEX IF NOT EXISTS ix_canvas_connections_board_id ON canvas_connections(board_id);
            CREATE INDEX IF NOT EXISTS ix_canvas_connections_source ON canvas_connections(source_item_id);
            CREATE INDEX IF NOT EXISTS ix_canvas_connections_target ON canvas_connections(target_item_id);

            CREATE VIRTUAL TABLE IF NOT EXISTS canvas_items_fts USING fts5(
                title,
                text_content,
                original_file_name,
                content='canvas_items',
                content_rowid='rowid',
                tokenize='unicode61 remove_diacritics 1'
            );

            CREATE TRIGGER IF NOT EXISTS trg_canvas_items_ai AFTER INSERT ON canvas_items BEGIN
                INSERT INTO canvas_items_fts(rowid, title, text_content, original_file_name)
                VALUES (new.rowid, new.title, COALESCE(new.text_content, ''), COALESCE(new.original_file_name, ''));
            END;

            CREATE TRIGGER IF NOT EXISTS trg_canvas_items_ad AFTER DELETE ON canvas_items BEGIN
                INSERT INTO canvas_items_fts(canvas_items_fts, rowid, title, text_content, original_file_name)
                VALUES ('delete', old.rowid, old.title, COALESCE(old.text_content, ''), COALESCE(old.original_file_name, ''));
            END;

            CREATE TRIGGER IF NOT EXISTS trg_canvas_items_au AFTER UPDATE ON canvas_items BEGIN
                INSERT INTO canvas_items_fts(canvas_items_fts, rowid, title, text_content, original_file_name)
                VALUES ('delete', old.rowid, old.title, COALESCE(old.text_content, ''), COALESCE(old.original_file_name, ''));
                INSERT INTO canvas_items_fts(rowid, title, text_content, original_file_name)
                VALUES (new.rowid, new.title, COALESCE(new.text_content, ''), COALESCE(new.original_file_name, ''));
            END;

            INSERT INTO schema_migrations (version, applied_at, description)
            VALUES (1, @appliedAt, 'Initial boards, canvas_items, canvas_connections, and FTS5 schema');
            """;

        cmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        _logger.LogInformation("Applied SQLite schema migration v1 at {DatabasePath}", _options.DatabasePath);
    }

    private async Task ApplyMigrationV2Async(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            INSERT INTO schema_migrations (version, applied_at, description)
            VALUES (2, @appliedAt, 'Add app_settings persistence table');
            """;

        cmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        _logger.LogInformation("Applied SQLite schema migration v2 at {DatabasePath}", _options.DatabasePath);
    }

    private async Task ApplyMigrationV3Async(SqliteConnection connection, CancellationToken ct) =>
        await ApplyColumnMigrationAsync(
            connection,
            version: 3,
            description: "Add is_minimal flag to canvas_items",
            columns: [("is_minimal", "INTEGER NOT NULL DEFAULT 0")],
            ct);

    private async Task ApplyMigrationV4Async(SqliteConnection connection, CancellationToken ct) =>
        await ApplyColumnMigrationAsync(
            connection,
            version: 4,
            description: "Add text_alignment column to canvas_items",
            columns: [("text_alignment", "INTEGER NOT NULL DEFAULT 0")],
            ct);

    private async Task ApplyMigrationV5Async(SqliteConnection connection, CancellationToken ct) =>
        await ApplyColumnMigrationAsync(
            connection,
            version: 5,
            description: "Add font styling and color customization columns to canvas_items",
            tableName: "canvas_items",
            columns:
            [
                ("font_family", "TEXT NULL"),
                ("font_size", "REAL NULL"),
                ("is_bold", "INTEGER NOT NULL DEFAULT 0"),
                ("is_italic", "INTEGER NOT NULL DEFAULT 0"),
                ("text_color", "TEXT NULL"),
                ("background_color", "TEXT NULL")
            ],
            ct);

    private async Task ApplyMigrationV6Async(SqliteConnection connection, CancellationToken ct)
    {
        await using (SqliteCommand folderTableCmd = connection.CreateCommand())
        {
            folderTableCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS board_folders (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    is_collapsed INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """;
            await folderTableCmd.ExecuteNonQueryAsync(ct);
        }

        await AddMissingColumnsAsync(
            connection,
            tableName: "boards",
            columns:
            [
                ("folder_id", "TEXT NULL"),
                ("is_pinned", "INTEGER NOT NULL DEFAULT 0"),
                ("sort_order", "INTEGER NOT NULL DEFAULT 0"),
                ("show_code_line_numbers", "INTEGER NOT NULL DEFAULT 1"),
                ("canvas_background", "TEXT NULL")
            ],
            ct);

        await ApplyColumnMigrationAsync(
            connection,
            version: 6,
            description: "Add board folders, pinning, ordering, canvas backgrounds, folding, task tracking, border color, code & list options",
            tableName: "canvas_items",
            columns:
            [
                ("is_collapsed", "INTEGER NOT NULL DEFAULT 0"),
                ("is_task", "INTEGER NOT NULL DEFAULT 0"),
                ("is_task_done", "INTEGER NOT NULL DEFAULT 0"),
                ("border_color", "TEXT NULL"),
                ("code_language", "TEXT NULL"),
                ("show_code_line_numbers", "INTEGER NULL"),
                ("bullet_marker_style", "TEXT NULL")
            ],
            ct);
    }

    private Task ApplyColumnMigrationAsync(
        SqliteConnection connection,
        int version,
        string description,
        IReadOnlyList<(string ColumnName, string ColumnDefinition)> columns,
        CancellationToken ct) =>
        ApplyColumnMigrationAsync(connection, version, description, "canvas_items", columns, ct);

    private async Task ApplyColumnMigrationAsync(
        SqliteConnection connection,
        int version,
        string description,
        string tableName,
        IReadOnlyList<(string ColumnName, string ColumnDefinition)> columns,
        CancellationToken ct)
    {
        await AddMissingColumnsAsync(connection, tableName, columns, ct);

        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand migCmd = connection.CreateCommand())
        {
            migCmd.Transaction = tx;
            migCmd.CommandText = """
                INSERT INTO schema_migrations (version, applied_at, description)
                VALUES (@version, @appliedAt, @description);
                """;
            migCmd.Parameters.AddWithValue("@version", version);
            migCmd.Parameters.AddWithValue("@appliedAt", SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
            migCmd.Parameters.AddWithValue("@description", description);
            await migCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        _logger.LogInformation("Applied SQLite schema migration v{Version} at {DatabasePath}", version, _options.DatabasePath);
    }

    private static async Task AddMissingColumnsAsync(
        SqliteConnection connection,
        string tableName,
        IReadOnlyList<(string ColumnName, string ColumnDefinition)> columns,
        CancellationToken ct)
    {
        HashSet<string> existingColumns = new(StringComparer.OrdinalIgnoreCase);
        await using (SqliteCommand checkCmd = connection.CreateCommand())
        {
            checkCmd.CommandText = $"PRAGMA table_info({tableName});";
            await using SqliteDataReader reader = await checkCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                existingColumns.Add(reader.GetString(1));
            }
        }

        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        foreach ((string columnName, string columnDef) in columns)
        {
            if (existingColumns.Contains(columnName))
            {
                continue;
            }

            await using SqliteCommand alterCmd = connection.CreateCommand();
            alterCmd.Transaction = tx;
            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};";
            await alterCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
