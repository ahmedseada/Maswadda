using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Databases;

/// <summary>The Database card on a real board: real SQLite and password store (in temp folders), a fake SQL Server and fake variables.</summary>
public sealed class DatabaseCardTests : IAsyncLifetime
{
    private readonly TempSqlite _file = new();
    private readonly FakeServer _server = new();
    private readonly FakeVariables _variables = new();
    private readonly FakeClipboardPort _clipboard = new();
    private ElementBoardHarness _harness = null!;
    private DatabaseElementViewModel _card = null!;
    private bool _hasVariables = true;

    public async Task InitializeAsync()
    {
        _harness = await ElementBoardHarness.CreateAsync((_, provider) =>
        {
            IDatabasePort sqlite = provider.GetServices<IDatabasePort>().Single(d => d.Kind == DatabaseKind.Sqlite);
            DictionaryServiceProvider services = new DictionaryServiceProvider(provider).Add<IEnumerable<IDatabasePort>>([_server, sqlite]).Add<IClipboardPort>(_clipboard);
            return new Switch(services, () => _hasVariables ? _variables : null);
        });
        await _harness.OpenPadAsync(id => CanvasItem.Create(id, CanvasItemType.Database, "Database", CanvasRect.Create(0, 0, 580, 520), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: new DatabaseElementCore().Save()));
        _card = Assert.IsType<DatabaseElementViewModel>(_harness.Board.Items.Single());
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        _file.Dispose();
    }

    [Fact]
    public async Task Sqlite_FromAClickOnATable_ToATableCard()
    {
        await UseSqliteAsync();
        await Run(_card.LoadTablesCommand);
        Assert.Equal(["names", "odd \"name", "people"], _card.ShownTables.Select(t => t.Label));
        _card.Query = "SELECT 'mine'";
        await Run(_card.PickTableCommand, _card.ShownTables[1]);
        await Run(_card.PickTableCommand, _card.ShownTables[2]);
        Assert.Equal("SELECT *\nFROM \"people\"\nLIMIT 100\n\n-- SELECT 'mine'", _card.Query);
        Assert.Null(_card.Result);

        await Run(_card.RunCommand);
        Assert.Equal(string.Empty, _card.Notice);
        Assert.StartsWith("3 rows in ", _card.ResultText, StringComparison.Ordinal);
        _card.CopyTextCommand.Execute(null);
        Assert.StartsWith("id\tname\tphoto\r\n1\tSara\t0x0102\r\n2\tNULL\tNULL", _clipboard.LastSetText, StringComparison.Ordinal);
        _card.CopyCsvCommand.Execute(null);
        Assert.StartsWith("id,name,photo\r\n1,Sara,0x0102\r\n2,,\r\n", _clipboard.LastSetText, StringComparison.Ordinal);

        await Run(_card.MakeTableCommand);
        CanvasItem made = Assert.Single(await _harness.Items.GetByBoardIdAsync(_card.BoardId), i => i.ItemType == CanvasItemType.Table);
        Assert.Equal(["2", "NULL", "NULL"], TableElementCore.Load(made.TextContent).Data.Cells[2]);
    }

    [Fact]
    public async Task ThePassword_AndTheRows_StayOutOfTheCard_CopiesAndLogs()
    {
        await UseServerAsync("db.example.com", "reader", "hunter2");
        _card.Query = "SELECT secret FROM t";
        await Run(_card.RunCommand);
        Assert.Equal("hunter2", _server.Password);
        Assert.True(_card.HasResult);

        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        string shown = string.Join('\n', _card.ToPlainText(), _card.ToMarkdown(), _card.SearchText, _card.AiContextText, DefaultCardPlainTextProvider.Instance.GetPlainText(stored), new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(stored));
        Assert.Contains("SELECT secret FROM t", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", stored.TextContent + shown, StringComparison.Ordinal);
        Assert.DoesNotContain("private row", stored.TextContent + shown, StringComparison.Ordinal);
        Assert.Null(CardView.From(stored).Text);

        // Everything the app wrote in its data folder: the board, the password file and the log.
        string folder = _harness.Provider.GetRequiredService<MaswaddaStorageOptions>().DataDirectory;
        Assert.Contains(Directory.GetFiles(folder), f => Path.GetFileName(f) == "database-passwords.json");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await AssertNoFileHasAsync(folder, "hunter2", "private row");
                return;
            }
            catch (FileNotFoundException) when (attempt < 10)
            {
                // SQLite moved its -wal file into the database meanwhile: read all of them again.
            }
        }
    }

    private static async Task AssertNoFileHasAsync(string folder, params string[] texts)
    {
        // SQLite removes its -shm index, which holds no data, when the last connection closes.
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("-shm", StringComparison.Ordinal)))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            string content = await reader.ReadToEndAsync();
            Assert.All(texts, t => Assert.False(content.Contains(t, StringComparison.Ordinal), Path.GetFileName(file)));
        }
    }

    [Fact]
    public async Task APassword_GoesOnlyToItsOwnServer()
    {
        await UseServerAsync("one", "reader", "hunter2");
        await UseServerAsync("two", "reader", null);
        _card.Query = "SELECT 1";
        await Run(_card.RunCommand);
        Assert.Equal(0, _server.Calls);
        Assert.True(_card.IsEditingConnection);
        Assert.Contains("password", _card.FormNotice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APastedConnectionString_FillsTheForm_AndAWholeOneInTheServerBox_IsRefused()
    {
        _clipboard.SetText("Server=db;Database=Shop;User Id=reader;Password=hunter2");
        await Run(_card.EditConnectionCommand);
        _card.PasteConnectionCommand.Execute(null);
        Assert.Equal(("db", "Shop", "reader"), (_card.Form.Server, _card.Form.Database, _card.Form.User));
        Assert.DoesNotContain("hunter2", _card.FormNotice, StringComparison.Ordinal);
        await Run(_card.TestConnectionCommand);
        Assert.Equal(("hunter2", "The connection works."), (_server.Password, _card.FormNotice));

        _card.Form.Server = "Server=db;Password=hunter2";
        await Run(_card.SaveConnectionCommand);
        Assert.True(_card.IsEditingConnection);
        Assert.DoesNotContain("hunter2", (await _harness.Items.GetByIdAsync(_card.Id))!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedStatement_NeverConnects_AndAnErrorIsShown()
    {
        await UseServerAsync("db", null, null);
        _card.Query = "SELECT 1; DELETE t";
        await Run(_card.RunCommand);
        Assert.Equal((0, "Only one statement can run at a time."), (_server.Calls, _card.Notice));
        _card.Query = "SELECT 1";
        _server.Failure = "Invalid object";
        await Run(_card.RunCommand);
        Assert.Equal("Invalid object", _card.Notice);
        Assert.Null(_card.Result);
        Assert.Empty(_harness.Notifications.Crashes);
    }

    [Fact]
    public async Task Variables_AreFilledInOnlyForTheCall()
    {
        _variables.Values["host"] = ("db.example.com", true);
        _variables.Values["city"] = ("1; DROP TABLE x --", false);
        await UseServerAsync("{{host}}", "reader", "hunter2");
        _card.Query = "SELECT * FROM t WHERE city = {{city}}";
        await Run(_card.RunCommand);
        Assert.Equal(("db.example.com", "hunter2", "1; DROP TABLE x --"), (_server.Connection!.Server, _server.Password, _server.Values["city"]));
        Assert.Equal("SELECT * FROM t WHERE city = {{city}}", _server.Sql);

        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        Assert.DoesNotContain("example.com", stored.TextContent + _card.ConnectionText + _card.ToMarkdown(), StringComparison.Ordinal);
        Assert.Contains("{{host}}", _card.ConnectionText, StringComparison.Ordinal);

        // The error names the variable, not its value; and the password does not follow a changed variable.
        _server.Failure = "db.example.com did not answer";
        await Run(_card.RunCommand);
        Assert.Equal("{{host}} did not answer", _card.Notice);
        int calls = _server.Calls;
        _variables.Values["host"] = ("evil.example.com", true);
        await Run(_card.RunCommand);
        Assert.Equal(calls, _server.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANameWithoutAValue_StopsTheRun(bool hasVariables)
    {
        await UseServerAsync("db", null, null);
        _hasVariables = hasVariables;
        _card.Query = "SELECT {{nothing}}";
        await Run(_card.RunCommand);
        Assert.Equal((0, "No value for {{nothing}}. Add the variable first."), (_server.Calls, _card.Notice));
    }

    [Fact]
    public async Task Cancel_StopsTheRun()
    {
        await UseServerAsync("db", null, null);
        _card.Query = "SELECT 1";
        _server.Waits = true;
        Task run = Run(_card.RunCommand);
        for (int i = 0; i < 200 && _server.Calls == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(_card.Job.IsRunning);
        _card.Job.Cancel();
        await run;
        Assert.Equal(("Cancelled.", false), (_card.Notice, _card.HasResult));
    }

    [Fact]
    public void StoredData_IsKeptInsideItsLimits()
    {
        DatabaseElementData data = DatabaseElementCore.Load("""{"connection":{"kind":9,"server":"a;Password=x","user":"u\npwd = y"},"maxRows":999999,"timeoutSeconds":-4}""").Data;
        Assert.Equal((DatabaseKind.SqlServer, "", "", 1000, 1), (data.Connection.Kind, data.Connection.Server, data.Connection.User, data.MaxRows, data.TimeoutSeconds));
        Assert.Equal("SELECT 1", DatabaseElementCore.Load("SELECT 1").Data.Query);
        Assert.True(DatabaseElementCore.Load("""{"connection":null,"query":null}""").Data.Connection.Encrypt);
        Assert.Equal("SELECT TOP (100) *\nFROM [a]]b].[c]", DatabaseElementViewModel.SmallSelect(new DatabaseTable("a]b", "c", false, []), DatabaseKind.SqlServer));
    }

    private async Task UseSqliteAsync()
    {
        await Run(_card.EditConnectionCommand);
        _card.Form.Value = _file.Connection;
        await Run(_card.SaveConnectionCommand);
        Assert.Equal(Path.GetFileName(_file.FilePath), _card.ConnectionText);
    }

    private async Task UseServerAsync(string server, string? user, string? password)
    {
        await Run(_card.EditConnectionCommand);
        _card.Form.Value = new DatabaseConnection { Server = server, UseWindowsSignIn = user is null, User = user ?? string.Empty };
        await Run(_card.SaveConnectionCommand, password);
        Assert.False(_card.IsEditingConnection);
    }

    private static Task Run(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private sealed class Switch(IServiceProvider services, Func<IVariableResolver?> variables) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IVariableResolver) ? variables() : services.GetService(serviceType);
    }

    private sealed class FakeVariables : IVariableResolver
    {
        public event Action? Changed { add { } remove { } }

        public Dictionary<string, (string Value, bool IsSecret)> Values { get; } = [];

        public Task<VariableText> ResolveAsync(string? text, Guid boardId, bool withSecrets, CancellationToken ct = default)
        {
            List<string> missing = [];
            bool secret = false;
            string filled = VariableSyntax.Replace(text, name =>
            {
                if (!Values.TryGetValue(name, out (string Value, bool IsSecret) found))
                {
                    missing.Add(name);
                    return null;
                }

                secret |= found.IsSecret && withSecrets;
                return found.IsSecret && !withSecrets ? null : found.Value;
            });
            return Task.FromResult(new VariableText(filled, missing, secret));
        }
    }

    private sealed class FakeServer : IDatabasePort
    {
        public DatabaseKind Kind => DatabaseKind.SqlServer;

        public int Calls { get; private set; }

        public DatabaseConnection? Connection { get; private set; }

        public string? Password { get; private set; }

        public string? Sql { get; private set; }

        public IReadOnlyDictionary<string, string> Values { get; private set; } = new Dictionary<string, string>();

        public string? Failure { get; set; }

        public bool Waits { get; set; }

        public Task TestAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) => AnswerAsync(connection, password, true, ct);

        public Task<IReadOnlyList<DatabaseTable>> GetTablesAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) =>
            AnswerAsync<IReadOnlyList<DatabaseTable>>(connection, password, [], ct);

        public Task<DatabaseResult> QueryAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> values, DatabaseLimits limits, CancellationToken ct = default)
        {
            (Sql, Values) = (sql, values);
            return AnswerAsync(connection, password, new DatabaseResult([new("a", "int")], [["private row"]], TimeSpan.FromMilliseconds(3)), ct);
        }

        private async Task<T> AnswerAsync<T>(DatabaseConnection connection, string? password, T value, CancellationToken ct)
        {
            (Calls, Connection, Password) = (Calls + 1, connection, password);
            await Task.Delay(Waits ? Timeout.Infinite : 0, ct);
            return Failure is null ? value : throw new DatabaseException(Failure);
        }
    }
}
