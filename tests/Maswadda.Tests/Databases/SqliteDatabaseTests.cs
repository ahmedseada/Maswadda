using System.Diagnostics;
using Maswadda.Application.Databases;
using Maswadda.Infrastructure.Databases;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Maswadda.Tests.Databases;

/// <summary>A SQLite file in the temp folder for one test.</summary>
internal sealed class TempSqlite : IDisposable
{
    public TempSqlite()
    {
        Execute("""
            CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, photo BLOB);
            INSERT INTO people VALUES (1, 'Sara', x'0102'), (2, NULL, NULL), (3, '1; DROP TABLE people --', NULL);
            CREATE VIEW names AS SELECT name FROM people;
            CREATE TABLE "odd ""name" (a);
            """);
    }

    public string FilePath { get; } = Path.Combine(Path.GetTempPath(), $"MaswaddaDatabaseCard_{Guid.NewGuid():N}.db");

    public DatabaseConnection Connection => new() { Kind = DatabaseKind.Sqlite, FilePath = FilePath };

    public object? Execute(string sql)
    {
        using var open = new SqliteConnection($"Data Source={FilePath};Pooling=False");
        open.Open();
        using SqliteCommand command = open.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // Also proves that no query left the file open.
    public void Dispose() => File.Delete(FilePath);
}

public sealed class SqliteDatabaseTests : IDisposable
{
    private const string Endless = "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r) SELECT count(*) FROM r";
    private static readonly Dictionary<string, string> None = [];
    private readonly TempSqlite _file = new();
    private readonly SqliteDatabase _database = new();

    public void Dispose() => _file.Dispose();

    [Fact]
    public async Task Rows_Names_AndNull()
    {
        DatabaseResult result = await _database.QueryAsync(_file.Connection, null, "SELECT id, name, photo FROM people ORDER BY id LIMIT 2", None, DatabaseLimits.Create(200, 30));
        Assert.Equal([new("id", "INTEGER"), new("name", "TEXT"), new DatabaseColumn("photo", "BLOB")], result.Columns);
        Assert.Equal([["1", "Sara", "0x0102"], ["2", null, null]], result.Rows);
        Assert.False(result.RowsWereCut);
    }

    [Fact]
    public async Task RowsAndCells_AreCut_AndSaidSo()
    {
        DatabaseResult result = await _database.QueryAsync(_file.Connection, null, "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r) SELECT n, ' ' || printf('%.9000c', 'x') || ' ' FROM r", None, DatabaseLimits.Create(5, 30));
        Assert.Equal((5, true, 5), (result.Rows.Count, result.RowsWereCut, result.CutCells));
        Assert.Equal(DatabaseLimits.MaxCellLength, result.Rows[0][1]!.Length);
        Assert.StartsWith(" x", result.Rows[0][1], StringComparison.Ordinal);
        Assert.Equal(DatabaseLimits.HighestRows, DatabaseLimits.Create(int.MaxValue, 0).MaxRows);
    }

    [Fact]
    public async Task ARunningQuery_StopsOnCancel_AndAtTheTimeLimit()
    {
        var clock = Stopwatch.StartNew();
        using var cancel = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _database.QueryAsync(_file.Connection, null, Endless, None, DatabaseLimits.Create(1, 60), cancel.Token));
        DatabaseException late = await Assert.ThrowsAsync<DatabaseException>(() => _database.QueryAsync(_file.Connection, null, Endless, None, DatabaseLimits.Create(1, 1)));
        Assert.Equal("Stopped after 1 seconds.", late.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Tables_Views_AndColumns()
    {
        IReadOnlyList<DatabaseTable> tables = await _database.GetTablesAsync(_file.Connection, null);
        Assert.Equal([("names", true), ("odd \"name", false), ("people", false)], tables.Select(t => (t.Name, t.IsView)));
        Assert.Equal(["id INTEGER", "name TEXT", "photo BLOB"], tables[2].Columns.Select(c => $"{c.Name} {c.TypeName}"));
    }

    [Theory]
    [InlineData("DELETE FROM people")]
    [InlineData("CREATE TABLE x (a)")]
    [InlineData("INSERT INTO people (name) VALUES ('x') RETURNING id")]
    [InlineData("PRAGMA user_version = 7")]
    public async Task TheFile_CantBeChanged_EvenWithoutTheCheck(string sql)
    {
        SqliteException refused = await Assert.ThrowsAsync<SqliteException>(() => SqliteDatabase.QueryUncheckedAsync(_file.Connection, sql, None, DatabaseLimits.Create(10, 10), CancellationToken.None));
        Assert.Equal(8, refused.SqliteErrorCode); // SQLITE_READONLY
        Assert.Equal((3L, 0L), (_file.Execute("SELECT count(*) FROM people"), _file.Execute("PRAGMA user_version")));
    }

    [Fact]
    public async Task ThePort_ChecksTheStatementItself()
    {
        DatabaseException refused = await Assert.ThrowsAsync<DatabaseException>(() => _database.QueryAsync(_file.Connection, null, "DELETE FROM people", None, DatabaseLimits.Create(10, 10)));
        Assert.Contains("SELECT or WITH", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHostileValue_StaysAValue()
    {
        var values = new Dictionary<string, string> { ["who"] = "1; DROP TABLE people --" };
        DatabaseResult result = await _database.QueryAsync(_file.Connection, null, "SELECT id FROM people WHERE name = {{who}}", values, DatabaseLimits.Create(10, 10));
        Assert.Equal("3", Assert.Single(result.Rows)[0]);
        Assert.Equal(3L, _file.Execute("SELECT count(*) FROM people"));
    }

    [Fact]
    public async Task AMissingFile_IsNotMade()
    {
        string path = Path.Combine(Path.GetTempPath(), $"MaswaddaNoSuch_{Guid.NewGuid():N}.db");
        foreach (string bad in new[] { path, ":memory:", $"file:{path}?mode=rwc" })
        {
            await Assert.ThrowsAsync<DatabaseException>(() => _database.TestAsync(new DatabaseConnection { Kind = DatabaseKind.Sqlite, FilePath = bad }, null));
        }

        Assert.False(File.Exists(path));
    }
}
