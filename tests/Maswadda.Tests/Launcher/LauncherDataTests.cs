using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>The services, environments and secrets in a real database file, and the import from EnvLauncher.</summary>
public sealed class LauncherDataTests : IAsyncLifetime
{
    private readonly LauncherTestFolder _folder = new();
    private ServiceProvider _provider = null!;
    private LauncherCatalog _catalog = null!;

    public async Task InitializeAsync()
    {
        _provider = await CreateAsync();
        _catalog = _provider.GetRequiredService<LauncherCatalog>();
        await _catalog.LoadAsync();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _folder.DisposeAsync();
    }

    [Fact]
    public async Task EverythingIsThereAgain_InItsOrder_AndNothingIsAddedTwice()
    {
        Assert.Equal(LauncherGuess.DefaultTypes, _catalog.Data.Types);
        LauncherEnvironment work = await _catalog.SaveEnvironmentAsync(new LauncherEnvironment { Name = "Work" });
        IReadOnlyList<Guid> ids = await _catalog.AddAppsAsync([App("A"), App("B"), App("C")], work.Id);
        Assert.Equal([ids[0]], await _catalog.AddAppsAsync([App("A") with { Id = Guid.NewGuid(), Path = @"d:\a\" }], work.Id));
        await _catalog.MoveAppAsync(ids[2], 0, work.Id);
        await _catalog.MoveAppAsync(ids[1], 0, null);
        await _catalog.ChangePlaceAsync(work.Id, ids[0], p => p with { Run = false, OpenInIde = true });
        LauncherIde ide = await _catalog.AddIdeAsync(@"C:\Tools\code.exe", LauncherGuess.Node);
        await _catalog.SaveAppAsync(_catalog.Data.App(ids[0])! with { IdeId = ide.Id, TypeId = LauncherGuess.Node });
        await _catalog.SetTypeCommandAsync(LauncherGuess.Node, "npm run dev");

        await using ServiceProvider later = await CreateAsync();
        LauncherCatalog again = later.GetRequiredService<LauncherCatalog>();
        await again.LoadAsync();
        Assert.Equal(["B", "A", "C"], again.Data.Apps.Select(a => a.Name));
        Assert.Equal([new(ids[2]), new LauncherEnvironmentApp(ids[0], Run: false, OpenInIde: true), new(ids[1])], Assert.Single(again.Data.Environments).Apps);
        Assert.Equal((ide.Id, true, "npm run dev"), (again.Data.IdeOf(again.Data.App(ids[0])!)!.Id, again.Data.Ides[0].IsDefault, again.Data.Type(LauncherGuess.Node)!.StartCommand));

        await again.DeleteAppAsync(ids[0]);
        Assert.Equal([ids[2], ids[1]], Assert.Single(again.Data.Environments).Apps.Select(a => a.AppId));
    }

    [Fact]
    public async Task ASecret_IsOnlyEncryptedInTheDatabase_AndNeverTurnsBackIntoText()
    {
        const string Secret = "hunter2-correct-horse";
        LauncherApp app = await _catalog.SaveAppAsync(App("Api"), [new("KEY", Secret, IsSecret: true), new("MODE", "dev", IsSecret: false)]);
        Assert.Equal(Secret, Reveal(app.Variables[0]));

        // Null keeps it; its text is not known to a card. Without the mark it would be shown, so that needs the value again.
        app = await _catalog.SaveAppAsync(app with { Name = "Api 2" }, [new("KEY", null, IsSecret: true), new("MODE", "test", IsSecret: false)]);
        Assert.Equal((Secret, "test"), (Reveal(app.Variables[0]), app.Variables[1].Stored));
        await Assert.ThrowsAsync<LauncherException>(() => _catalog.SaveAppAsync(app, [new("KEY", null, IsSecret: false)]));
        await Assert.ThrowsAsync<LauncherException>(() => _catalog.SaveAppAsync(app, [new("A=B", "x", IsSecret: false)]));

        SqliteConnection.ClearAllPools();
        foreach (string file in Directory.EnumerateFiles(_folder.Options.DataDirectory, "*.db*", SearchOption.AllDirectories))
        {
            byte[] content = await File.ReadAllBytesAsync(file);
            Assert.True(content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Secret)) < 0, file);
        }

        Assert.DoesNotContain(Secret, $"{app} {app.Variables[0]} {new LauncherVariableEdit("KEY", Secret, true)}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheImport_ReadsEnvLauncher_Once_WithoutNotes_AndWithoutAChangeToItsFile()
    {
        string file = Path.Combine(_folder.Work, "old.db");
        await CreateEnvLauncherAsync(file);
        byte[] before = await File.ReadAllBytesAsync(file);
        IEnvLauncherReader reader = _provider.GetRequiredService<IEnvLauncherReader>();

        LauncherImport plan = LauncherImport.Plan(await reader.ReadAsync(file), _catalog.Data);
        Assert.Empty(_catalog.Data.Apps); // a plan adds nothing
        Assert.Equal((3, 1), (plan.New.Apps.Count, plan.New.Environments.Count));
        await _catalog.ImportAsync(await reader.ReadAsync(file));

        LauncherData data = _catalog.Data;
        Assert.Equal(["Web", "Api", "Off"], data.Apps.Select(a => a.Name));
        LauncherApp api = data.Apps[1];
        Assert.Equal((@"D:\src\api", "--urls http://localhost:5000", "dotnet run"), (api.Path, api.Arguments, data.Type(api.TypeId)!.StartCommand));
        Assert.Equal(("Rider", "sln"), (data.IdeOf(api)!.Name, data.Type(api.TypeId)!.EntryPoint));
        Assert.Equal([new(api.Id, Run: true, OpenInIde: true), new LauncherEnvironmentApp(data.Apps[0].Id, Run: false, OpenInIde: true)], Assert.Single(data.Environments).Apps);

        LauncherImport second = await _catalog.ImportAsync(await reader.ReadAsync(file));
        Assert.True(second.IsEmpty);
        Assert.Equal(3, _catalog.Data.Apps.Count);
        Assert.Equal(before, await File.ReadAllBytesAsync(file));
        Assert.False(File.Exists(file + "-wal"));
        Assert.DoesNotContain("note-password", string.Join(' ', data.Apps.Select(a => a.Name + a.Path + a.Arguments)), StringComparison.Ordinal);

        await Assert.ThrowsAsync<LauncherException>(() => reader.ReadAsync(_folder.AddFile("other.db", "not a database at all")));
    }

    private string Reveal(LauncherVariable secret) => _provider.GetRequiredService<ISecretProtector>().Unprotect(secret.Stored);

    private static LauncherApp App(string name) => new() { Name = name, Path = $@"D:\{name}" };

    private async Task<ServiceProvider> CreateAsync()
    {
        ServiceProvider provider = new ServiceCollection().AddLogging().AddMaswaddaInfrastructure(_folder.Options).BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    /// <summary>The tables as EnvLauncher's own source creates them, with made-up rows.</summary>
    private static async Task CreateEnvLauncherAsync(string file)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE Apps (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Path TEXT NOT NULL, AppType INTEGER NOT NULL, DisplayOrder INTEGER NOT NULL, IsEnabled INTEGER NOT NULL, RunCmdlet TEXT NOT NULL, CreatedOn TEXT NOT NULL, StartDate TEXT NULL);
            CREATE TABLE AppTypes (Value INTEGER PRIMARY KEY, Name TEXT NOT NULL, IsProject INTEGER NOT NULL);
            CREATE TABLE AppIdes (Id INTEGER PRIMARY KEY AUTOINCREMENT, AppType INTEGER NOT NULL, Name TEXT NOT NULL, StartPath TEXT NOT NULL, IsDefault INTEGER NOT NULL, Cmdlet TEXT NOT NULL, HasEntryPoint INTEGER NOT NULL);
            CREATE TABLE AppCmdlets (AppType INTEGER PRIMARY KEY, Cmdlet TEXT NOT NULL);
            CREATE TABLE AppEntryPoints (AppType INTEGER PRIMARY KEY, Extension TEXT NOT NULL);
            CREATE TABLE Environments (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, CreatedOn TEXT NOT NULL, StartDate TEXT NULL, ClosedDate TEXT NULL);
            CREATE TABLE EnvironmentApps (EnvId TEXT NOT NULL, AppId TEXT NOT NULL, Kind TEXT NOT NULL, PRIMARY KEY (EnvId, AppId, Kind));
            CREATE TABLE Notes (Id TEXT PRIMARY KEY, AppId TEXT NOT NULL, Title TEXT NOT NULL, Content TEXT NOT NULL);
            INSERT INTO AppTypes VALUES (1, 'Backend', 1), (2, 'Frontend', 1);
            INSERT INTO AppCmdlets VALUES (1, 'dotnet run'), (2, 'npm start');
            INSERT INTO AppEntryPoints VALUES (1, '*.sln');
            INSERT INTO AppIdes (AppType, Name, StartPath, IsDefault, Cmdlet, HasEntryPoint) VALUES (1, 'Notepad', 'C:\n.exe', 0, '', 0), (1, 'Rider', 'C:\rider.exe', 1, '', 1);
            INSERT INTO Apps VALUES ('a1', 'Api', 'D:\src\api', 1, 5, 1, '--urls http://localhost:5000', '2026-01-01', NULL), ('a2', 'Web', 'D:\src\web', 2, 9, 1, '', '2026-01-01', NULL), ('a3', 'Off', 'D:\src\off', 1, 1, 0, '', '2026-01-01', NULL);
            INSERT INTO Environments VALUES ('e1', 'Daily', '2026-01-01', NULL, NULL);
            INSERT INTO EnvironmentApps VALUES ('e1', 'a2', 'ide'), ('e1', 'a1', 'run'), ('e1', 'a1', 'ide'), ('e1', 'a3', 'run');
            INSERT INTO Notes VALUES ('n1', 'a1', 'Login', 'note-password');
            """;
        await command.ExecuteNonQueryAsync();
    }
}
