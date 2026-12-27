using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Database: read-only queries on SQL Server and SQLite with a table of the result.</summary>
public sealed class DatabaseElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Database;
    public override string DisplayName => "Database";
    public override IReadOnlyList<string> OtherNames => ["sql", "sqlite", "query", "قاعدة بيانات", "استعلام"];
    public override string Description => "Runs read-only queries on SQL Server or a SQLite file and shows the rows";
    public override string BadgeText => "SQL";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementDatabase";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 32;
    public override Size DefaultSize => new(580, 520);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Database/DatabaseElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => DatabaseElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new DatabaseElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new DatabaseElementViewModel(this, model, services);
}

/// <summary>The connection form while it is open. The password is not here: the box hands it over with the click.</summary>
public sealed class DatabaseFormViewModel : ObservableObject
{
    private DatabaseConnection _value = new();

    public DatabaseConnection Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                OnPropertyChanged(string.Empty);
            }
        }
    }

    /// <summary>The choice in the box: its lines follow <see cref="DatabaseKind"/>.</summary>
    public int KindIndex
    {
        get => (int)Value.Kind;
        set => Value = Value with { Kind = (DatabaseKind)value };
    }

    public bool IsSqlServer => Value.Kind == DatabaseKind.SqlServer;

    public bool IsSqlite => !IsSqlServer;

    public string Server
    {
        get => Value.Server;
        set => Value = Value with { Server = value ?? string.Empty };
    }

    public string Database
    {
        get => Value.Database;
        set => Value = Value with { Database = value ?? string.Empty };
    }

    public bool UseWindowsSignIn
    {
        get => Value.UseWindowsSignIn;
        set => Value = Value with { UseWindowsSignIn = value };
    }

    public bool UsePassword => !UseWindowsSignIn;

    public string User
    {
        get => Value.User;
        set => Value = Value with { User = value ?? string.Empty };
    }

    public bool Encrypt
    {
        get => Value.Encrypt;
        set => Value = Value with { Encrypt = value };
    }

    public bool TrustServerCertificate
    {
        get => Value.TrustServerCertificate;
        set => Value = Value with { TrustServerCertificate = value };
    }

    public string FilePath
    {
        get => Value.FilePath;
        set => Value = Value with { FilePath = value ?? string.Empty };
    }
}

/// <summary>One table or view in the list.</summary>
public sealed class DatabaseTableRow
{
    public DatabaseTableRow(DatabaseTable table)
    {
        Table = table ?? throw new ArgumentNullException(nameof(table));
        string name = OutsideText.Clean(table.Name, 200);
        Label = table.Schema.Length == 0 ? name : $"{OutsideText.Clean(table.Schema, 200)}.{name}";
        ColumnsText = table.Columns.Count == 0 ? "No columns to show." : string.Join('\n', table.Columns.Select(c => $"{c.Name}  {c.TypeName}"));
    }

    public DatabaseTable Table { get; }

    public string Label { get; }

    public string KindText => Table.IsView ? "view" : string.Empty;

    public string ColumnsText { get; }
}

/// <summary>
/// The Database card. It connects only after a click (Test, Run, Load tables, Ask). The rows live in this object until the card
/// or the pad closes; the stored card, search, copies of the card, the log and AI never get them. Ask is in DatabaseElement.Ask.cs.
/// </summary>
public sealed partial class DatabaseElementViewModel : CoreElementViewModel<DatabaseElementCore>
{
    private const int MaxShownTables = 200;
    private const int RowsOfSmallSelect = 100;

    private readonly IReadOnlyList<IDatabasePort> _databases;
    private readonly IDatabasePasswordStore? _passwords;
    private IReadOnlyList<DatabaseTableRow> _tables = [];
    private DatabaseConnection _connection = new();
    private DatabaseResult? _result;
    private string? _pastedPassword;
    private string _keptQuery = string.Empty;
    private string _writtenQuery = string.Empty;
    private string _tableFilter = string.Empty;
    private string _notice = string.Empty;
    private string _formNotice = string.Empty;
    private bool _isEditingConnection;
    private bool _showTables;

    public DatabaseElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _databases = [.. GetAppService<IEnumerable<IDatabasePort>>() ?? []];
        _passwords = GetAppService<IDatabasePasswordStore>();
        EditConnectionCommand = new AsyncRelayCommand(() => OpenFormAsync(), onError: OnError);
        CancelConnectionCommand = new RelayCommand<object>(
            box =>
            {
                (box as PasswordBox)?.Clear();
                CloseForm();
            },
            onError: OnError);
        SaveConnectionCommand = new AsyncRelayCommand<object>(SaveConnectionAsync, onError: OnError);
        TestConnectionCommand = new AsyncRelayCommand<object>(TestConnectionAsync, onError: OnError);
        PasteConnectionCommand = new AsyncRelayCommand(PasteConnectionAsync, onError: OnError);
        ForgetPasswordCommand = new AsyncRelayCommand(ForgetPasswordAsync, onError: OnError);
        ChooseFileCommand = new RelayCommand(ChooseFile, onError: OnError);
        RunCommand = new AsyncRelayCommand(RunQueryAsync, onError: OnError);
        LoadTablesCommand = new AsyncRelayCommand(LoadTablesAsync, onError: OnError);
        PickTableCommand = new AsyncRelayCommand<DatabaseTableRow>(PickTableAsync, onError: OnError);
        CopyTextCommand = new RelayCommand(() => CopyText(Delimited('\t', "NULL"), "The rows"), onError: OnError);
        CopyCsvCommand = new RelayCommand(() => CopyText(Delimited(',', string.Empty), "The rows as CSV"), onError: OnError);
        MakeTableCommand = new AsyncRelayCommand(MakeTableAsync, onError: OnError);
        _asking = GetAppService<IAskDatabasePort>();
        AskCommand = new AsyncRelayCommand(AskAsync, () => Question.Trim().Length > 0 && !IsAsking, OnError);
        ModelChoice = new ChatModelChoiceViewModel(GetAppService<ChatModelListing>(), feature: AiFeatureId.AskDatabase);
        ModelChoice.PropertyChanged += OnModelChosen;
        PropertyChanged += OnSelfChanged;
    }

    public ICommand EditConnectionCommand { get; }

    public ICommand CancelConnectionCommand { get; }

    /// <summary>Stores the form (parameter: the PasswordBox). The password goes to the password store, not to the card.</summary>
    public ICommand SaveConnectionCommand { get; }

    /// <summary>Connects with what the form says, without storing it (parameter: the PasswordBox).</summary>
    public ICommand TestConnectionCommand { get; }

    public ICommand PasteConnectionCommand { get; }

    public ICommand ForgetPasswordCommand { get; }

    public ICommand ChooseFileCommand { get; }

    public ICommand RunCommand { get; }

    public ICommand LoadTablesCommand { get; }

    /// <summary>Writes a small SELECT for the table into the editor; it does not run it.</summary>
    public ICommand PickTableCommand { get; }

    public ICommand CopyTextCommand { get; }

    public ICommand CopyCsvCommand { get; }

    public ICommand MakeTableCommand { get; }

    public DatabaseFormViewModel Form { get; } = new();

    public string Query
    {
        get => IsAsking ? _preview!.Text : ElementCore.Data.Query;
        set
        {
            if (!IsAsking && value != ElementCore.Data.Query)
            {
                ElementCore.SetQuery(value);
                ForgetAsk();
                OnPropertyChanged();
            }
        }
    }

    public int MaxRows
    {
        get => ElementCore.Data.MaxRows;
        set => SetLimits(value, TimeoutSeconds);
    }

    public int TimeoutSeconds
    {
        get => ElementCore.Data.TimeoutSeconds;
        set => SetLimits(MaxRows, value);
    }

    public bool HasConnection => ElementCore.Data.Connection.IsComplete;

    public bool HasNoConnection => !HasConnection;

    public string ConnectionText
    {
        get
        {
            DatabaseConnection connection = ElementCore.Data.Connection;
            return !connection.IsComplete ? "No database chosen."
                : connection.Kind == DatabaseKind.Sqlite ? Path.GetFileName(connection.FilePath)
                : connection.Database.Length == 0 ? connection.Server
                : $"{connection.Server} › {connection.Database}";
        }
    }

    public bool IsEditingConnection
    {
        get => _isEditingConnection;
        private set
        {
            if (SetProperty(ref _isEditingConnection, value))
            {
                OnPropertyChanged(nameof(IsReading));
            }
        }
    }

    /// <summary>The query and its result are shown, not the form.</summary>
    public bool IsReading => !IsEditingConnection;

    public string FormNotice
    {
        get => _formNotice;
        private set
        {
            if (SetProperty(ref _formNotice, value))
            {
                OnPropertyChanged(nameof(HasFormNotice));
            }
        }
    }

    public bool HasFormNotice => FormNotice.Length > 0;

    /// <summary>What went wrong in the last call; empty when it worked.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public DatabaseResult? Result
    {
        get => _result;
        private set
        {
            if (SetProperty(ref _result, value))
            {
                Notify(nameof(HasResult), nameof(ResultText));
            }
        }
    }

    public bool HasResult => Result is not null;

    /// <summary>The number of rows and the time, and what was left out.</summary>
    public string ResultText
    {
        get
        {
            if (Result is not { } result)
            {
                return string.Empty;
            }

            CultureInfo culture = CultureInfo.CurrentCulture;
            string time = result.Duration.TotalSeconds < 1 ? $"{result.Duration.TotalMilliseconds:0} ms" : string.Create(culture, $"{result.Duration.TotalSeconds:0.0} s");
            string text = $"{(result.Rows.Count == 1 ? "1 row" : string.Create(culture, $"{result.Rows.Count:N0} rows"))} in {time}.";
            text += result.RowsWereCut ? " There are more rows than shown." : string.Empty;
            text += result.ColumnsWereCut ? $" Only the first {DatabaseLimits.MaxColumns} columns are shown." : string.Empty;
            return text + (result.CutCells == 0 ? string.Empty : string.Create(culture, $" Long values cut: {result.CutCells:N0}."));
        }
    }

    public bool ShowTables
    {
        get => _showTables;
        set => SetProperty(ref _showTables, value);
    }

    public string TableFilter
    {
        get => _tableFilter;
        set
        {
            if (SetProperty(ref _tableFilter, value ?? string.Empty))
            {
                Notify(nameof(ShownTables), nameof(TablesText));
            }
        }
    }

    public IReadOnlyList<DatabaseTableRow> ShownTables => [.. Matching().Take(MaxShownTables)];

    public string TablesText
    {
        get
        {
            int found = Matching().Count();
            return _tables.Count == 0 ? "Load the tables to see them here."
                : found > MaxShownTables ? $"The first {MaxShownTables} of {found} are shown. Type a part of a name."
                : _tables.Count >= DatabaseLimits.MaxTables ? $"{found} found. Only the first {DatabaseLimits.MaxTables} of the database were read."
                : $"{found} found.";
        }
    }

    /// <summary>Copies rows with their column names; <paramref name="nullText"/> stands for NULL.</summary>
    private string? Delimited(char delimiter, string nullText) =>
        Result is { } result ? DelimitedTextParser.Write([[.. result.Columns.Select(c => c.Name)], .. result.Rows.Select(r => (IReadOnlyList<string>)[.. r.Select(v => v ?? nullText)])], delimiter) : null;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("database.connection", "Connection…", EditConnectionCommand)
        {
            Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, ToolTip = "Choose the database this card reads"
        });
    }

    public override bool CanFormat => true;

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (HasConnection)
        {
            _ = Try(() => ModelChoice.ListAsync(withFits: false));
        }
    }

    protected override TidyResult Tidy(string text) => TidyCore(DatabaseElementCore.Load(text), text, core =>
    {
        core.SetQuery(ContentTidy.LineEnds(core.Data.Query));
        return string.IsNullOrWhiteSpace(core.Data.Query) ? null : "Maswadda can't read SQL, so only spaces at line ends and empty lines around the query are tidied.";
    });

    protected override string ContentName => "its connection and query";

    protected override string? ClearNote => "The database isn't touched, and its saved password stays for other cards.";

    protected override void StopWork()
    {
        base.StopWork();
        _pastedPassword = null;
        IsEditingConnection = false;
        TableFilter = string.Empty;
        Result = null;
        Notice = string.Empty;
        AskNote = null;
    }

    protected override void OnCoreReloaded()
    {
        // Rows of another database under this connection's name would mislead (after an undo, for example).
        if (_connection != ElementCore.Data.Connection)
        {
            _connection = ElementCore.Data.Connection;
            _tables = [];
            Result = null;
            Notice = string.Empty;
        }

        ReloadAsk();
        Notify(nameof(Query), nameof(MaxRows), nameof(TimeoutSeconds), nameof(ConnectionText), nameof(HasConnection), nameof(HasNoConnection), nameof(ShownTables), nameof(TablesText));
    }

    protected override void OnDisposing()
    {
        Job.Cancel();
        ModelChoice.PropertyChanged -= OnModelChosen;
        _pastedPassword = null;
        _tables = [];
        Result = null;
        base.OnDisposing();
    }

    private IEnumerable<DatabaseTableRow> Matching() => _tables.Where(t => t.Label.Contains(TableFilter.Trim(), StringComparison.OrdinalIgnoreCase));

    private void SetLimits(int maxRows, int seconds)
    {
        ElementCore.SetLimits(maxRows, seconds);
        Notify(nameof(MaxRows), nameof(TimeoutSeconds));
        PersistCommand.Execute(null);
    }

    private async Task OpenFormAsync(string? notice = null)
    {
        Form.Value = ElementCore.Data.Connection;
        _pastedPassword = null;
        FormNotice = notice ?? string.Empty;
        IsEditingConnection = true;
        if (notice is null && Form.Value.NeedsPassword && (await FillInAsync(Form.Value, [])).Connection is { } connection && _passwords?.Has(connection) == true)
        {
            FormNotice = "A password is stored for this server and user. Leave the box empty to keep it.";
        }
    }

    private void CloseForm()
    {
        _pastedPassword = null;
        IsEditingConnection = false;
    }

    private async Task PasteConnectionAsync()
    {
        ConnectionStringResult read = ConnectionStringReader.Read(GetAppService<IClipboardPort>() is { } clipboard ? (await clipboard.InspectClipboardAsync()).Text : null);
        if (read.Connection is { } connection)
        {
            Form.Value = DatabaseElementCore.Clean(connection);
            _pastedPassword = read.Password;
        }

        FormNotice = read.Connection is null ? read.Notice : $"{(read.Password is null ? "Read from the clipboard." : "Read from the clipboard, with its password.")} {read.Notice}".Trim();
    }

    private void ChooseFile()
    {
        IElementFilePicker picker = GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance;
        if (picker.PickOpenFile("Choose a SQLite file", "SQLite files|*.db;*.db3;*.sqlite;*.sqlite3;*.s3db|All files|*.*") is { } path)
        {
            Form.FilePath = path;
        }
    }

    private async Task ForgetPasswordAsync()
    {
        _pastedPassword = null;
        FilledConnection filled = await FillInAsync(DatabaseElementCore.Clean(Form.Value), []);
        if (filled.Connection is { } connection)
        {
            _passwords?.Save(connection, null);
        }

        FormNotice = filled.Problem ?? "The stored password for this server and user was removed.";
    }

    /// <summary>The form's connection when it can be used; else a notice says what is missing.</summary>
    private bool TryReadForm([NotNullWhen(true)] out DatabaseConnection? connection)
    {
        connection = DatabaseElementCore.Clean(Form.Value);
        if (connection.IsComplete)
        {
            return true;
        }

        FormNotice = connection.Kind == DatabaseKind.Sqlite ? "Choose a SQLite file."
            : connection.Server.Length > 0 ? "Type the user."
            : Form.Server.Length > 0 ? "Type only the server's name here. For a whole connection string, copy it and use \"Read from clipboard\"."
            : "Type the server.";
        connection = null;
        return false;
    }

    private string? TypedPassword(object? parameter) =>
        parameter switch
        {
            PasswordBox { Password.Length: > 0 } box => box.Password,
            string { Length: > 0 } text => text,
            _ => _pastedPassword
        };

    private async Task SaveConnectionAsync(object? parameter)
    {
        if (!TryReadForm(out DatabaseConnection? connection))
        {
            return;
        }

        if (connection.NeedsPassword && TypedPassword(parameter) is { } password)
        {
            // The password belongs to the real server and user, not to the names of variables that can change.
            FilledConnection filled = await FillInAsync(connection, []);
            if (filled.Connection is null)
            {
                FormNotice = filled.Problem!;
                return;
            }

            _passwords?.Save(filled.Connection, password);
        }

        (parameter as PasswordBox)?.Clear();
        CloseForm();
        await ApplyAsync(core => core.SetConnection(connection));
    }

    private async Task TestConnectionAsync(object? parameter)
    {
        if (!TryReadForm(out DatabaseConnection? connection) || PortFor(connection) is not { } database)
        {
            return;
        }

        FilledConnection filled = await FillInAsync(connection, []);
        if (filled.Connection is not { } real)
        {
            FormNotice = filled.Problem!;
            return;
        }

        FormNotice = string.Empty;
        string? password = real.NeedsPassword ? TypedPassword(parameter) ?? _passwords?.Get(real) : null;
        FormNotice = await RunJobAsync("Connecting…", filled, ct => database.TestAsync(real, password, ct)) ?? "The connection works.";
    }

    private async Task RunQueryAsync()
    {
        DatabaseElementData data = ElementCore.Data;
        await PersistAsync();
        if (!data.Connection.IsComplete)
        {
            await OpenFormAsync();
            return;
        }

        // Asked before connecting, so a refused statement never reaches the server; the port asks again.
        ReadOnlySqlResult check = ReadOnlySql.Check(data.Query, data.Connection.Kind);
        DatabaseResult? result = null;
        string? failure = check.Refusal ?? await CallAsync("Running the query…", data.Connection, [.. check.Variables.Select(v => v.Name)],
            async (database, filled, password, ct) => result = await database.QueryAsync(filled.Connection!, password, data.Query, filled.Values, ElementCore.Limits, ct));
        if (!IsDisposed && data.Connection == ElementCore.Data.Connection)
        {
            Result = result;
            Notice = failure ?? string.Empty;
        }
    }

    private async Task LoadTablesAsync()
    {
        DatabaseConnection connection = ElementCore.Data.Connection;
        IReadOnlyList<DatabaseTable> tables = [];
        string? failure = await CallAsync("Reading the tables…", connection, [],
            async (database, filled, password, ct) => tables = await database.GetTablesAsync(filled.Connection!, password, ct));
        if (!IsDisposed && connection == ElementCore.Data.Connection)
        {
            Notice = failure ?? string.Empty;
            _tables = [.. tables.Select(t => new DatabaseTableRow(t))];
            Notify(nameof(ShownTables), nameof(TablesText));
        }
    }

    /// <summary>Writes the SELECT. A query the user wrote stays below it as comments, so a click loses nothing.</summary>
    private async Task PickTableAsync(DatabaseTableRow? row)
    {
        if (row is not null && !IsAsking)
        {
            await WriteQueryAsync(SmallSelect(row.Table, ElementCore.Data.Connection.Kind));
        }
    }

    private async Task WriteQueryAsync(string sql)
    {
        if (Query != _writtenQuery)
        {
            _keptQuery = string.IsNullOrWhiteSpace(Query) ? string.Empty : $"\n\n-- {Query.Trim().ReplaceLineEndings("\n-- ")}";
        }

        _writtenQuery = sql + _keptQuery;
        Query = _writtenQuery;
        await PersistAsync();
    }

    public static string SmallSelect(DatabaseTable table, DatabaseKind kind) => kind == DatabaseKind.SqlServer
        ? $"SELECT TOP ({RowsOfSmallSelect}) *\nFROM [{table.Schema.Replace("]", "]]", StringComparison.Ordinal)}].[{table.Name.Replace("]", "]]", StringComparison.Ordinal)}]"
        : $"SELECT *\nFROM \"{table.Name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"\nLIMIT {RowsOfSmallSelect}";

    /// <summary>Copies the rows to a normal Table card: the one way they get into the pad, always by a click.</summary>
    private async Task MakeTableAsync()
    {
        if (Result is not { } result || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        // One row of the Table card holds the names.
        int rows = Math.Min(result.Rows.Count, TableElementCore.MaxRows - 1);
        int columns = Math.Min(result.Columns.Count, TableElementCore.MaxColumns);
        var table = new TableElementCore(new TableElementData
        {
            Cells = [[.. result.Columns.Take(columns).Select(c => c.Name)], .. result.Rows.Take(rows).Select(r => r.Take(columns).Select(v => v ?? "NULL").ToList())]
        });
        Point at = board.FreeSpotBeside(this, CanvasItemType.Table);
        CanvasItemViewModel? card = await board.CreateElementAtAsync(CanvasItemType.Table, at.X, at.Y, title: $"{Title} result", textContent: table.Save(), enterEditMode: false);
        if (card is not null)
        {
            bool cut = rows < result.Rows.Count || columns < result.Columns.Count;
            Notifications.Publish("Table card made", cut ? $"It holds the first {rows} rows and {columns} columns." : "The rows were copied to a normal card, which is stored and searchable.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    private IDatabasePort? PortFor(DatabaseConnection connection) => _databases.FirstOrDefault(d => d.Kind == connection.Kind);

    /// <summary>Fills in the variables, finds the password and runs one call; returns why it failed, or null when it worked.</summary>
    private async Task<string?> CallAsync(string text, DatabaseConnection connection, IReadOnlyList<string> names, Func<IDatabasePort, FilledConnection, string?, CancellationToken, Task> work)
    {
        FilledConnection filled = await FillInAsync(connection, names);
        if (filled.Connection is not { } real || PortFor(real) is not { } database)
        {
            return filled.Problem ?? "This kind of database can't be read here.";
        }

        if (real.NeedsPassword && _passwords?.Has(real) != true)
        {
            await OpenFormAsync("Type the password for this server and user.");
            return "The password is missing.";
        }

        string? password = real.NeedsPassword ? _passwords?.Get(real) : null;
        return await RunJobAsync(text, filled, ct => work(database, filled, password, ct));
    }

    /// <summary>
    /// The real connection and the value of each name, for one call that the user started. They are never shown, stored or
    /// logged. Without a value for every name there is no connection, only the problem.
    /// </summary>
    private async Task<FilledConnection> FillInAsync(DatabaseConnection connection, IReadOnlyList<string> queryNames)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<string> secrets = [];
        List<string> missing = [];
        IVariableResolver? variables = GetAppService<IVariableResolver>();
        bool isServer = connection.Kind == DatabaseKind.SqlServer;
        foreach (string name in VariableSyntax.Names(isServer ? $"{connection.Server} {connection.Database} {connection.User}" : connection.FilePath).Concat(queryNames).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            VariableText? found = variables is null ? null : await variables.ResolveAsync(NameInBraces(name), BoardId, withSecrets: true);
            if (found is null || found.Missing.Count > 0)
            {
                missing.Add(NameInBraces(name));
                continue;
            }

            values[name] = found.Text;
            if (found.HasSecret)
            {
                secrets.Add(name);
            }
        }

        if (missing.Count > 0)
        {
            return new FilledConnection(null, values, secrets, $"No value for {string.Join(", ", missing)}. Add the variable first.");
        }

        string Fill(string text) => VariableSyntax.Replace(text, values.GetValueOrDefault);
        DatabaseConnection real = DatabaseElementCore.Clean(isServer
            ? connection with { Server = Fill(connection.Server), Database = Fill(connection.Database), User = Fill(connection.User) }
            : connection with { FilePath = Fill(connection.FilePath) });
        return real.IsComplete ? new FilledConnection(real, values, secrets, null) : new FilledConnection(null, values, secrets, isServer ? "The variables do not give a usable server or user name." : "The variables do not give a usable file.");
    }

    private static string NameInBraces(string name) => $"{{{{{name}}}}}";

    /// <summary>Runs one call with the card's Cancel button; returns why it failed, or null when it worked.</summary>
    private async Task<string?> RunJobAsync(string text, FilledConnection filled, Func<CancellationToken, Task> work)
    {
        if (Job.IsRunning)
        {
            return "Something is still running. Cancel it first.";
        }

        string? failure = null;
        bool done = await Job.RunAsync(text, async ct =>
        {
            try
            {
                await work(ct);
            }
            catch (DatabaseException ex)
            {
                failure = filled.WithNames(ex.Message);
            }
        });
        return done ? failure : "Cancelled.";
    }

    /// <summary>What one call uses: the connection without {{names}}, or the problem.</summary>
    private sealed record FilledConnection(DatabaseConnection? Connection, IReadOnlyDictionary<string, string> Values, IReadOnlyList<string> Secrets, string? Problem)
    {
        private const int MaxMessage = 1_000;

        /// <summary>A database's error can quote a value: the name takes its place. Very short values that are not secret would only garble the text.</summary>
        public string WithNames(string message)
        {
            foreach ((string name, string value) in Values.OrderByDescending(v => v.Value.Length))
            {
                if (value.Length > 2 || (value.Length > 0 && Secrets.Contains(name)))
                {
                    message = message.Replace(value, NameInBraces(name), StringComparison.OrdinalIgnoreCase);
                }
            }

            return message.Length > MaxMessage ? $"{message[..MaxMessage]}…" : message;
        }
    }

    // The text of an unexpected error could hold data, so only its kind is reported.
    private void OnError(Exception ex) => Notifications.ReportCrash("Database", new InvalidOperationException($"The Database card failed ({ex.GetType().Name})."));
}
