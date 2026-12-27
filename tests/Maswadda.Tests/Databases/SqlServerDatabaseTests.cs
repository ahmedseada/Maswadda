using System.Diagnostics;
using Maswadda.Application.Databases;
using Maswadda.Infrastructure.Databases;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Maswadda.Tests.Databases;

/// <summary>Runs only where LocalDB is installed; elsewhere the test shows as skipped.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LocalDbFactAttribute : FactAttribute
{
    public LocalDbFactAttribute()
    {
        if (LocalDbInstance.Tool is null)
        {
            Skip = "SQL Server LocalDB is not installed.";
        }
    }
}

/// <summary>A LocalDB instance of its own with one database, removed after the tests. No other instance is touched.</summary>
public sealed class LocalDbInstance : IAsyncLifetime
{
    private readonly string _name = $"MaswaddaTest_{Guid.NewGuid():N}";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"MaswaddaLocalDb_{Guid.NewGuid():N}");

    internal static string? Tool { get; } = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
        .Where(p => p.Length > 0).Select(p => Path.Combine(p.Trim('"'), "SqlLocalDB.exe")).FirstOrDefault(File.Exists);

    public DatabaseConnection Connection => new() { Server = $@"(localdb)\{_name}", Database = "MaswaddaCardTest", TrustServerCertificate = true };

    public async Task InitializeAsync()
    {
        if (Tool is null)
        {
            return;
        }

        Directory.CreateDirectory(_folder);
        await RunToolAsync("create", _name, "-s");
        await ExecuteAsync("master", $"CREATE DATABASE MaswaddaCardTest ON (NAME = d, FILENAME = '{_folder}\\card.mdf') LOG ON (NAME = l, FILENAME = '{_folder}\\card.ldf')");
        await ExecuteAsync("MaswaddaCardTest", """
            CREATE TABLE dbo.People (Id int PRIMARY KEY, Name nvarchar(50) NULL, Price decimal(9,2) NULL, Notes nvarchar(max) NULL, Doc xml NULL, Place geography NULL, Added datetime2 NULL);
            INSERT dbo.People VALUES (1, N'سارة', 1.50, REPLICATE(CAST(N'x' AS nvarchar(max)), 9000), '<a>1</a>', geography::Point(30, 31, 4326), '2026-12-25T10:00:00'),
                (2, NULL, NULL, NULL, NULL, NULL, NULL), (3, N'1; DROP TABLE People --', NULL, NULL, NULL, NULL, NULL);
            """);
        await ExecuteAsync("MaswaddaCardTest", "CREATE VIEW dbo.Names AS SELECT Name FROM dbo.People");
    }

    public async Task DisposeAsync()
    {
        if (Tool is null)
        {
            return;
        }

        SqlConnection.ClearAllPools();
        await RunToolAsync("stop", _name, "-k");
        await RunToolAsync("delete", _name);
        Directory.Delete(_folder, recursive: true);

        // "delete" forgets the instance but leaves its log files.
        string logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Microsoft SQL Server Local DB", "Instances", _name);
        if (Directory.Exists(logs))
        {
            Directory.Delete(logs, recursive: true);
        }
    }

    public async Task<object?> ExecuteAsync(string database, string sql)
    {
        await using var open = new SqlConnection($@"Server=(localdb)\{_name};Database={database};Integrated Security=true;TrustServerCertificate=true;Pooling=false;Connect Timeout=60");
        await open.OpenAsync();
        await using SqlCommand command = open.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static async Task RunToolAsync(params string[] arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo(Tool!, arguments) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, output);
    }
}

/// <summary>The real SQL Server path, on LocalDB.</summary>
public sealed class SqlServerDatabaseTests(LocalDbInstance server) : IClassFixture<LocalDbInstance>
{
    private static readonly Dictionary<string, string> None = [];
    private readonly SqlServerDatabase _database = new();

    [LocalDbFact]
    public async Task Rows_Types_Tables_AndLimits()
    {
        await _database.TestAsync(server.Connection, null);
        DatabaseResult result = await _database.QueryAsync(server.Connection, null, "SELECT Id, Name, Price, Notes, Doc, Place, Added FROM dbo.People ORDER BY Id", None, DatabaseLimits.Create(2, 60));
        Assert.Equal((2, true, 1), (result.Rows.Count, result.RowsWereCut, result.CutCells));
        string?[] first = result.Rows[0];
        Assert.Equal(("1", "سارة", "1.50"), (first[0], first[1], first[2]));
        Assert.Equal(DatabaseLimits.MaxCellLength, first[3]!.Length);
        Assert.Equal("<a>1</a>", first[4]);
        Assert.StartsWith("0xE6100000", first[5], StringComparison.Ordinal);
        Assert.Equal("2026-12-25 10:00:00", first[6]);
        Assert.All(result.Rows[1][1..], Assert.Null);

        IReadOnlyList<DatabaseTable> tables = await _database.GetTablesAsync(server.Connection, null);
        Assert.Equal([("dbo", "Names", true), ("dbo", "People", false)], tables.Select(t => (t.Schema, t.Name, t.IsView)));
        Assert.Equal(["int", "nvarchar(50)", "decimal(9,2)", "nvarchar(max)", "xml", "geography", "datetime2"], tables[1].Columns.Select(c => c.TypeName));
    }

    [LocalDbFact]
    public async Task Keys_AreRead()
    {
        await server.ExecuteAsync("MaswaddaCardTest", "CREATE TABLE dbo.Teams (Country char(2), Number int, CONSTRAINT PK_Teams PRIMARY KEY (Country, Number)); CREATE TABLE dbo.Players (Id int PRIMARY KEY, Country char(2), Team int, CONSTRAINT FK_Team FOREIGN KEY (Country, Team) REFERENCES dbo.Teams (Country, Number))");
        try
        {
            IReadOnlyList<DatabaseTable> tables = await _database.GetTablesAsync(server.Connection, null);
            Assert.Equal(["Country", "Number"], tables.Single(t => t.Name == "Teams").PrimaryKey.Order());
            DatabaseTable players = tables.Single(t => t.Name == "Players");
            Assert.Equal(["Id"], players.PrimaryKey);
            Assert.Equal([new("Country", "dbo", "Teams", "Country"), new DatabaseLink("Team", "dbo", "Teams", "Number")], players.Links.OrderBy(l => l.Column));
        }
        finally
        {
            await server.ExecuteAsync("MaswaddaCardTest", "DROP TABLE dbo.Players, dbo.Teams");
        }
    }

    [LocalDbFact]
    public async Task AWriteThatGotPastTheCheck_IsRolledBack()
    {
        DatabaseResult result = await SqlServerDatabase.QueryUncheckedAsync(server.Connection, null, "DELETE dbo.People; SELECT COUNT(*) FROM dbo.People", None, DatabaseLimits.Create(10, 60), CancellationToken.None);
        Assert.Equal("0", result.Rows[0][0]);
        Assert.Equal(3, await server.ExecuteAsync("MaswaddaCardTest", "SELECT COUNT(*) FROM dbo.People"));
    }

    [LocalDbFact]
    public async Task AHostileValue_StaysAValue()
    {
        var values = new Dictionary<string, string> { ["who"] = "1; DROP TABLE People --", ["id"] = "3" };
        DatabaseResult result = await _database.QueryAsync(server.Connection, null, "SELECT Id FROM dbo.People WHERE Name = {{who}} AND Id = {{id}}", values, DatabaseLimits.Create(10, 60));
        Assert.Equal("3", Assert.Single(result.Rows)[0]);
        Assert.Equal(3, await server.ExecuteAsync("MaswaddaCardTest", "SELECT COUNT(*) FROM dbo.People"));
    }

    [LocalDbFact]
    public async Task ALongQuery_StopsOnCancel_AndAtTheTimeLimit()
    {
        const string slow = "SELECT COUNT_BIG(*) FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c";
        var clock = Stopwatch.StartNew();
        using var cancel = new CancellationTokenSource(1_500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _database.QueryAsync(server.Connection, null, slow, None, DatabaseLimits.Create(1, 120), cancel.Token));
        DatabaseException late = await Assert.ThrowsAsync<DatabaseException>(() => _database.QueryAsync(server.Connection, null, slow, None, DatabaseLimits.Create(1, 2)));
        Assert.Equal("Stopped after 2 seconds.", late.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60));
    }

    [LocalDbFact]
    public async Task AFailedSignIn_DoesNotShowThePassword()
    {
        DatabaseException failed = await Assert.ThrowsAsync<DatabaseException>(() => _database.TestAsync(server.Connection with { UseWindowsSignIn = false, User = "nobody" }, "hunter2"));
        Assert.Contains("nobody", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", failed.ToString(), StringComparison.Ordinal);
        Assert.Null(failed.InnerException);
    }

    [Fact]
    public void TheConnectionString_AsksForReading_AndHoldsNoPassword()
    {
        var made = new SqlConnectionStringBuilder(SqlServerDatabase.ConnectionStringFor(new DatabaseConnection { Server = "a", Database = "b;Password=x", UseWindowsSignIn = false, User = "u" }));
        Assert.Equal((ApplicationIntent.ReadOnly, SqlConnectionEncryptOption.Mandatory, false, "b;Password=x", string.Empty),
            (made.ApplicationIntent, made.Encrypt, made.TrustServerCertificate, made.InitialCatalog, made.Password));
    }

    [Fact]
    public void AnErrorThatQuotesThePassword_IsCleaned() =>
        Assert.Equal("bad ••• here", DatabaseReading.CleanError(new InvalidOperationException("bad hunter2 here"), "hunter2"));
}
