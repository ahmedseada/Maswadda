using System.Diagnostics;
using Maswadda.Application.Databases;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Maswadda.Infrastructure.Databases;

/// <summary>
/// SQLite files, opened with <c>Mode=ReadOnly</c>: SQLite itself then refuses every write, whatever the statement says.
/// (For a database in WAL mode SQLite may still make its own -shm and -wal helper files beside it.)
/// </summary>
public sealed class SqliteDatabase : IDatabasePort
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(15);

    public DatabaseKind Kind => DatabaseKind.Sqlite;

    public Task TestAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) =>
        DatabaseReading.RunAsync(async token =>
        {
            await using SqliteConnection open = await OpenAsync(connection, token).ConfigureAwait(false);
            await using SqliteCommand command = open.CreateCommand();

            // SQLite looks into the file only when something is read from it.
            command.CommandText = "SELECT count(*) FROM sqlite_schema";
            return await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        }, ShortTimeout, null, ct);

    public Task<IReadOnlyList<DatabaseTable>> GetTablesAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) =>
        DatabaseReading.RunAsync<IReadOnlyList<DatabaseTable>>(async token =>
        {
            await using SqliteConnection open = await OpenAsync(connection, token).ConfigureAwait(false);
            await using SqliteCommand command = open.CreateCommand();
            command.CommandText = """
                SELECT t.name, t.type = 'view', c.name, c.type
                FROM (SELECT name, type FROM sqlite_schema WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite\_%' ESCAPE '\' ORDER BY name LIMIT @max) t
                LEFT JOIN pragma_table_info(t.name) c
                ORDER BY t.name, c.cid
                """;
            command.Parameters.AddWithValue("@max", DatabaseLimits.MaxTables);
            IReadOnlyList<DatabaseTable> tables = await TableListReader.ReadAsync(await command.ExecuteReaderAsync(token).ConfigureAwait(false), hasSchema: false, token).ConfigureAwait(false);
            await using SqliteCommand keys = open.CreateCommand();
            keys.CommandText = """
                SELECT t.name, c.name, NULL, NULL FROM sqlite_schema t JOIN pragma_table_info(t.name) c WHERE t.type = 'table' AND c.pk > 0
                UNION ALL
                SELECT t.name, f."from", f."table", f."to" FROM sqlite_schema t JOIN pragma_foreign_key_list(t.name) f WHERE t.type = 'table'
                """;
            return await TableListReader.WithKeysAsync(tables, await keys.ExecuteReaderAsync(token).ConfigureAwait(false), hasSchema: false, token).ConfigureAwait(false);
        }, ShortTimeout, null, ct);

    public Task<DatabaseResult> QueryAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> values, DatabaseLimits limits, CancellationToken ct = default) =>
        DatabaseReading.RunAsync(async token =>
        {
            ReadOnlySqlResult check = ReadOnlySql.Check(sql, Kind);
            return check.IsAllowed ? await QueryUncheckedAsync(connection, check.Sql, DatabaseReading.Parameters(check, values), limits, token).ConfigureAwait(false) : throw new DatabaseException(check.Refusal!);
        }, limits.Timeout, null, ct);

    /// <summary>Without the check of the statement; internal so that tests can prove that the read-only file holds on its own.</summary>
    internal static async Task<DatabaseResult> QueryUncheckedAsync(DatabaseConnection connection, string sql, IReadOnlyDictionary<string, string> parameters, DatabaseLimits limits, CancellationToken ct)
    {
        await using SqliteConnection open = await OpenAsync(connection, ct).ConfigureAwait(false);
        await using SqliteCommand command = open.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, string value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var clock = Stopwatch.StartNew();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await DatabaseReading.ReadAsync(reader, limits, clock, stop: null, ct).ConfigureAwait(false);
    }

    private static async Task<SqliteConnection> OpenAsync(DatabaseConnection connection, CancellationToken ct)
    {
        // A full path only: SQLite gives "file:" addresses and ":memory:" a meaning of their own.
        if (!Path.IsPathFullyQualified(connection.FilePath) || !File.Exists(connection.FilePath))
        {
            throw new DatabaseException("The SQLite file was not found.");
        }

        var open = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = connection.FilePath,
            Mode = SqliteOpenMode.ReadOnly,

            // The pool would keep the user's file open after the query.
            Pooling = false
        }.ConnectionString);
        try
        {
            await open.OpenAsync(ct).ConfigureAwait(false);

            // The provider can't cancel a running statement; SQLite asks this every few thousand steps whether to stop.
            raw.sqlite3_progress_handler(open.Handle, 4_000, _ => ct.IsCancellationRequested ? 1 : 0, null);
            return open;
        }
        catch
        {
            await open.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
