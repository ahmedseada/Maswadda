using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>The Launcher's data in the app's database. Secret values arrive here already encrypted.</summary>
public sealed class SqliteLauncherRepository(SqliteConnectionFactory connections) : ILauncherRepository
{
    private const string RunColumns = "SELECT id, app_id, app_name, started_at, definition, outcome, ended_at, exit_code FROM launcher_runs";

    public async Task<LauncherData> LoadAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        List<LauncherAppType> types = await ReadAsync(connection, "SELECT id, name, is_project, start_command, entry_point, sort_order, import_key FROM launcher_types ORDER BY sort_order, rowid;",
            r => new LauncherAppType(Id(r, 0), r.GetString(1), r.GetBoolean(2), r.GetString(3), r.GetString(4), r.GetInt32(5), Text(r, 6)), ct).ConfigureAwait(false);
        List<LauncherIde> ides = await ReadAsync(connection, "SELECT id, name, program, type_id, is_default, uses_entry_point, import_key FROM launcher_ides ORDER BY rowid;",
            r => new LauncherIde(Id(r, 0), r.GetString(1), r.GetString(2), IdOrNull(r, 3), r.GetBoolean(4), r.GetBoolean(5), Text(r, 6)), ct).ConfigureAwait(false);
        ILookup<Guid, LauncherVariable> variables = (await ReadAsync(connection, "SELECT app_id, name, value, is_secret FROM launcher_app_variables ORDER BY rowid;",
            r => (App: Id(r, 0), Variable: new LauncherVariable(r.GetString(1), r.GetString(2), r.GetBoolean(3))), ct).ConfigureAwait(false)).ToLookup(v => v.App, v => v.Variable);
        List<LauncherApp> apps = await ReadAsync(connection, "SELECT id, name, path, type_id, arguments, start_command, port, ide_id, is_enabled, sort_order, import_key FROM launcher_apps ORDER BY sort_order, rowid;",
            r => new LauncherApp
            {
                Id = Id(r, 0), Name = r.GetString(1), Path = r.GetString(2), TypeId = IdOrNull(r, 3), Arguments = r.GetString(4), StartCommand = r.GetString(5),
                Port = r.GetString(6), IdeId = IdOrNull(r, 7), IsEnabled = r.GetBoolean(8), Order = r.GetInt32(9), ImportKey = Text(r, 10), Variables = [.. variables[Id(r, 0)]]
            }, ct).ConfigureAwait(false);
        ILookup<Guid, LauncherEnvironmentApp> places = (await ReadAsync(connection, "SELECT environment_id, app_id, run, open_in_ide FROM launcher_environment_apps ORDER BY sort_order;",
            r => (Environment: Id(r, 0), Place: new LauncherEnvironmentApp(Id(r, 1), r.GetBoolean(2), r.GetBoolean(3))), ct).ConfigureAwait(false)).ToLookup(p => p.Environment, p => p.Place);
        List<LauncherEnvironment> environments = await ReadAsync(connection, "SELECT id, name, sort_order, import_key FROM launcher_environments ORDER BY sort_order, rowid;",
            r => new LauncherEnvironment { Id = Id(r, 0), Name = r.GetString(1), Order = r.GetInt32(2), ImportKey = Text(r, 3), Apps = [.. places[Id(r, 0)]] }, ct).ConfigureAwait(false);
        return new LauncherData(types, ides, apps, environments);
    }

    public async Task SaveAsync(LauncherData changed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changed);
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (LauncherAppType type in changed.Types)
        {
            await RunAsync(connection, tx, """
                INSERT INTO launcher_types (id, name, is_project, start_command, entry_point, sort_order, import_key) VALUES (@0, @1, @2, @3, @4, @5, @6)
                ON CONFLICT(id) DO UPDATE SET name = @1, is_project = @2, start_command = @3, entry_point = @4, sort_order = @5, import_key = @6;
                """, ct, type.Id, type.Name, type.IsProject, type.StartCommand, type.EntryPoint, type.Order, type.ImportKey).ConfigureAwait(false);
        }

        foreach (LauncherIde ide in changed.Ides)
        {
            await RunAsync(connection, tx, """
                INSERT INTO launcher_ides (id, name, program, type_id, is_default, uses_entry_point, import_key) VALUES (@0, @1, @2, @3, @4, @5, @6)
                ON CONFLICT(id) DO UPDATE SET name = @1, program = @2, type_id = @3, is_default = @4, uses_entry_point = @5, import_key = @6;
                """, ct, ide.Id, ide.Name, ide.Program, ide.TypeId, ide.IsDefault, ide.UsesEntryPoint, ide.ImportKey).ConfigureAwait(false);
        }

        foreach (LauncherApp app in changed.Apps)
        {
            await RunAsync(connection, tx, """
                INSERT INTO launcher_apps (id, name, path, type_id, arguments, start_command, port, ide_id, is_enabled, sort_order, import_key) VALUES (@0, @1, @2, @3, @4, @5, @6, @7, @8, @9, @10)
                ON CONFLICT(id) DO UPDATE SET name = @1, path = @2, type_id = @3, arguments = @4, start_command = @5, port = @6, ide_id = @7, is_enabled = @8, sort_order = @9, import_key = @10;
                """, ct, app.Id, app.Name, app.Path, app.TypeId, app.Arguments, app.StartCommand, app.Port, app.IdeId, app.IsEnabled, app.Order, app.ImportKey).ConfigureAwait(false);
            await RunAsync(connection, tx, "DELETE FROM launcher_app_variables WHERE app_id = @0;", ct, app.Id).ConfigureAwait(false);
            foreach (LauncherVariable variable in app.Variables)
            {
                await RunAsync(connection, tx, "INSERT INTO launcher_app_variables (app_id, name, value, is_secret) VALUES (@0, @1, @2, @3);", ct, app.Id, variable.Name, variable.Stored, variable.IsSecret).ConfigureAwait(false);
            }
        }

        foreach (LauncherEnvironment environment in changed.Environments)
        {
            await RunAsync(connection, tx, """
                INSERT INTO launcher_environments (id, name, sort_order, import_key) VALUES (@0, @1, @2, @3)
                ON CONFLICT(id) DO UPDATE SET name = @1, sort_order = @2, import_key = @3;
                DELETE FROM launcher_environment_apps WHERE environment_id = @0;
                """, ct, environment.Id, environment.Name, environment.Order, environment.ImportKey).ConfigureAwait(false);
            foreach ((int order, LauncherEnvironmentApp place) in environment.Apps.Index())
            {
                await RunAsync(connection, tx, "INSERT INTO launcher_environment_apps (environment_id, app_id, run, open_in_ide, sort_order) VALUES (@0, @1, @2, @3, @4);",
                    ct, environment.Id, place.AppId, place.Run, place.OpenInIde, order).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task DeleteAppAsync(Guid id, CancellationToken ct = default) => RunAloneAsync("DELETE FROM launcher_apps WHERE id = @0;", ct, id);

    public Task DeleteEnvironmentAsync(Guid id, CancellationToken ct = default) => RunAloneAsync("DELETE FROM launcher_environments WHERE id = @0;", ct, id);

    public Task SaveRunAsync(LauncherRun run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return RunAloneAsync("""
            INSERT INTO launcher_runs (id, app_id, app_name, started_at, definition, outcome, ended_at, exit_code) VALUES (@0, @1, @2, @3, @4, @5, @6, @7)
            ON CONFLICT(id) DO UPDATE SET started_at = @3, outcome = @5, ended_at = @6, exit_code = @7;
            """, ct, run.Id, run.AppId, run.AppName, run.StartedAt, run.Definition, (int)run.Outcome, run.EndedAt, run.ExitCode);
    }

    public async Task<IReadOnlyList<LauncherRun>> GetRunsAsync(Guid? appId = null, int limit = 100, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        return await ReadAsync(connection, $"{RunColumns} WHERE @0 IS NULL OR app_id = @0 ORDER BY started_at DESC LIMIT @1;", Run, ct, appId, limit).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LauncherRun>> GetCurrentRunsAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        return await ReadAsync(connection, $"{RunColumns} AS r WHERE outcome = 0 OR started_at = (SELECT MAX(started_at) FROM launcher_runs WHERE app_id = r.app_id);", Run, ct).ConfigureAwait(false);
    }

    private static LauncherRun Run(SqliteDataReader r) => new(
        Id(r, 0), Id(r, 1), r.GetString(2), SqlitePersistenceHelpers.ParseTimestamp(r.GetString(3)), r.GetString(4), (LauncherOutcome)r.GetInt32(5),
        Text(r, 6) is { } ended ? SqlitePersistenceHelpers.ParseTimestamp(ended) : null, r.IsDBNull(7) ? null : r.GetInt32(7));

    private async Task RunAloneAsync(string sql, CancellationToken ct, params object?[] values)
    {
        await using SqliteConnection connection = await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await RunAsync(connection, null, sql, ct, values).ConfigureAwait(false);
    }

    private static async Task RunAsync(SqliteConnection connection, SqliteTransaction? tx, string sql, CancellationToken ct, params object?[] values)
    {
        await using SqliteCommand command = Command(connection, sql, values);
        command.Transaction = tx;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<T>> ReadAsync<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> read, CancellationToken ct, params object?[] values)
    {
        await using SqliteCommand command = Command(connection, sql, values);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        List<T> all = [];
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            all.Add(read(reader));
        }

        return all;
    }

    /// <summary>The values are the parameters @0, @1 and so on.</summary>
    private static SqliteCommand Command(SqliteConnection connection, string sql, object?[] values)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((int i, object? value) in values.Index())
        {
            command.Parameters.AddWithValue($"@{i}", value switch
            {
                null => DBNull.Value,
                Guid id => id.ToString("D"),
                DateTimeOffset time => SqlitePersistenceHelpers.FormatTimestamp(time.ToUniversalTime()),
                _ => value
            });
        }

        return command;
    }

    private static Guid Id(SqliteDataReader reader, int column) => Guid.Parse(reader.GetString(column));

    private static Guid? IdOrNull(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : Id(reader, column);

    private static string? Text(SqliteDataReader reader, int column) => SqlitePersistenceHelpers.ReadNullableString(reader, column);
}
