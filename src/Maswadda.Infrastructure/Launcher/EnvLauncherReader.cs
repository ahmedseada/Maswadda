using Maswadda.Application.Calendar;
using Maswadda.Application.Launcher;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>
/// Reads the database of EnvLauncher with <c>Mode=ReadOnly</c>, so SQLite itself refuses every write. Its table of notes can
/// hold passwords and is never asked for.
/// </summary>
public sealed class EnvLauncherReader : IEnvLauncherReader
{
    private const int MaxRows = 5_000;
    private const int NoType = -1;

    public async Task<LauncherData> ReadAsync(string databasePath, CancellationToken ct = default)
    {
        try
        {
            var options = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            await using var connection = new SqliteConnection(options.ToString());
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return await ReadAsync(connection, ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            throw new LauncherException("This is not a database of EnvLauncher, or it can't be read now.", ex);
        }
    }

    private static async Task<LauncherData> ReadAsync(SqliteConnection connection, CancellationToken ct)
    {
        Dictionary<int, string> commands = (await RowsAsync(connection, "SELECT AppType, Cmdlet FROM AppCmdlets", r => (Type: Number(r, 0), Text: Text(r, 1)), ct).ConfigureAwait(false))
            .DistinctBy(c => c.Type).ToDictionary(c => c.Type, c => c.Text);
        Dictionary<int, string> endings = (await RowsAsync(connection, "SELECT AppType, Extension FROM AppEntryPoints", r => (Type: Number(r, 0), Text: Text(r, 1)), ct).ConfigureAwait(false))
            .DistinctBy(e => e.Type).ToDictionary(e => e.Type, e => e.Text.TrimStart('*', '.'));
        Dictionary<int, LauncherAppType> types = (await RowsAsync(connection, "SELECT Value, Name, IsProject FROM AppTypes ORDER BY Value", r =>
        {
            int number = Number(r, 0);
            string name = Text(r, 1, LauncherCatalog.MaxName);
            return (Number: number, Type: new LauncherAppType(Guid.NewGuid(), name, Number(r, 2) != 0, commands.GetValueOrDefault(number, string.Empty), endings.GetValueOrDefault(number, string.Empty), ImportKey: $"envlauncher:type:{number}:{name}"));
        }, ct).ConfigureAwait(false)).DistinctBy(t => t.Number).ToDictionary(t => t.Number, t => t.Type);
        List<LauncherIde> ides = await RowsAsync(connection, "SELECT AppType, Name, StartPath, IsDefault, HasEntryPoint FROM AppIdes ORDER BY Id", r =>
        {
            string name = Text(r, 1, LauncherCatalog.MaxName);
            string program = Text(r, 2).Trim('"');
            return new LauncherIde(Guid.NewGuid(), name, program, types.GetValueOrDefault(Number(r, 0))?.Id, Number(r, 3) != 0, Number(r, 4) != 0, $"envlauncher:ide:{Number(r, 0)}:{name}:{program}");
        }, ct).ConfigureAwait(false);

        // EnvLauncher shows its apps with the highest number first.
        List<(string Id, LauncherApp App)> apps = [.. (await RowsAsync(connection, "SELECT Id, Name, Path, AppType, RunCmdlet FROM Apps ORDER BY DisplayOrder DESC, rowid", r => (Id: Text(r, 0), App: new LauncherApp
        {
            Name = Text(r, 1, LauncherCatalog.MaxName),
            Path = Text(r, 2).Trim('"'),
            TypeId = types.GetValueOrDefault(Number(r, 3))?.Id,
            Arguments = Text(r, 4),
            ImportKey = $"envlauncher:app:{Text(r, 0)}"
        }), ct).ConfigureAwait(false)).Where(a => a.App.Path.Length > 0).DistinctBy(a => a.Id)];
        Dictionary<string, Guid> appIds = apps.ToDictionary(a => a.Id, a => a.App.Id);

        // An app that is turned off there comes along, but no environment starts it.
        ILookup<string, (string App, bool IsRun)> places = (await RowsAsync(connection, "SELECT p.EnvId, p.AppId, p.Kind FROM EnvironmentApps p JOIN Apps a ON a.Id = p.AppId WHERE a.IsEnabled <> 0 ORDER BY p.rowid",
            r => (Environment: Text(r, 0), App: Text(r, 1), IsRun: Text(r, 2).Equals("run", StringComparison.OrdinalIgnoreCase)), ct).ConfigureAwait(false))
            .Where(p => appIds.ContainsKey(p.App)).ToLookup(p => p.Environment, p => (p.App, p.IsRun));
        List<LauncherEnvironment> environments = [.. (await RowsAsync(connection, "SELECT Id, Name FROM Environments ORDER BY CreatedOn, rowid", r => (Id: Text(r, 0), Name: Text(r, 1, LauncherCatalog.MaxName)), ct).ConfigureAwait(false))
            .Select(e => new LauncherEnvironment
            {
                Name = e.Name,
                ImportKey = $"envlauncher:environment:{e.Id}",

                // The order of the starts first, then apps that are only opened.
                Apps = [.. places[e.Id].OrderByDescending(p => p.IsRun).GroupBy(p => p.App).Select(g => new LauncherEnvironmentApp(appIds[g.Key], g.Any(p => p.IsRun), g.Any(p => !p.IsRun)))]
            })];
        return new LauncherData([.. types.Values], ides, [.. apps.Select(a => a.App)], environments);
    }

    private static async Task<List<T>> RowsAsync<T>(SqliteConnection connection, string sql, Func<SqliteDataReader, T> read, CancellationToken ct)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"{sql} LIMIT {MaxRows};";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        List<T> rows = [];
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private static string Text(SqliteDataReader reader, int column, int max = LauncherCatalog.MaxText) =>
        reader.IsDBNull(column) ? string.Empty : OutsideText.Clean(Convert.ToString(reader.GetValue(column), System.Globalization.CultureInfo.InvariantCulture), max).Trim();

    /// <summary>SQLite keeps text in a column of numbers too, so the kind is not certain.</summary>
    private static int Number(SqliteDataReader reader, int column) => reader.GetValue(column) is long number and >= 0 and <= int.MaxValue ? (int)number : NoType;
}
