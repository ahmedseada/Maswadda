namespace Maswadda.Application.Databases;

/// <summary>The kinds of database a Database card can read. Stored values: do not renumber.</summary>
public enum DatabaseKind
{
    /// <summary>SQL Server, LocalDB and Azure SQL.</summary>
    SqlServer = 0,

    /// <summary>A SQLite file.</summary>
    Sqlite = 1
}

/// <summary>Where a Database card reads. Server, database and user may hold {{names}}, filled in only to connect. It never holds the password: that is kept by <see cref="IDatabasePasswordStore"/>.</summary>
public sealed record DatabaseConnection
{
    public DatabaseKind Kind { get; init; }

    public string Server { get; init; } = string.Empty;

    /// <summary>The database on the server; empty for the login's own default.</summary>
    public string Database { get; init; } = string.Empty;

    public bool UseWindowsSignIn { get; init; } = true;

    public string User { get; init; } = string.Empty;

    public bool Encrypt { get; init; } = true;

    /// <summary>Accepts a certificate nobody checked: fine for a server on this computer, unsafe over a network.</summary>
    public bool TrustServerCertificate { get; init; }

    /// <summary>Full path of the SQLite file.</summary>
    public string FilePath { get; init; } = string.Empty;

    public bool NeedsPassword => Kind == DatabaseKind.SqlServer && !UseWindowsSignIn;

    public bool IsComplete => Kind == DatabaseKind.Sqlite ? FilePath.Length > 0 : Server.Length > 0 && (UseWindowsSignIn || User.Length > 0);
}

/// <summary>What one run may take. <see cref="Create"/> keeps every number inside its bounds.</summary>
public sealed record DatabaseLimits(int MaxRows, TimeSpan Timeout)
{
    public const int DefaultRows = 200;
    public const int HighestRows = 1_000;
    public const int DefaultSeconds = 30;
    public const int HighestSeconds = 300;
    public const int MaxColumns = 200;
    public const int MaxCellLength = 4_000;

    /// <summary>All cells together, so that many wide rows can't fill the memory.</summary>
    public const int MaxTotalLength = 5_000_000;

    public const int MaxTables = 2_000;

    public static DatabaseLimits Create(int maxRows, int seconds) =>
        new(Math.Clamp(maxRows, 1, HighestRows), TimeSpan.FromSeconds(Math.Clamp(seconds, 1, HighestSeconds)));
}

public sealed record DatabaseColumn(string Name, string TypeName);

/// <summary>The first result of a query as text. A null cell is NULL in the database.</summary>
public sealed record DatabaseResult(IReadOnlyList<DatabaseColumn> Columns, IReadOnlyList<string?[]> Rows, TimeSpan Duration)
{
    public bool RowsWereCut { get; init; }

    public bool ColumnsWereCut { get; init; }

    public int CutCells { get; init; }
}

/// <summary>A table or view. <see cref="Schema"/> is empty for SQLite.</summary>
public sealed record DatabaseTable(string Schema, string Name, bool IsView, IReadOnlyList<DatabaseColumn> Columns)
{
    public IReadOnlyList<string> PrimaryKey { get; init; } = [];

    public IReadOnlyList<DatabaseLink> Links { get; init; } = [];
}

/// <summary>A column that points at another table. <see cref="TargetColumn"/> is empty when the database names only the table.</summary>
public sealed record DatabaseLink(string Column, string Schema, string Table, string TargetColumn);

/// <summary>A failure the card can show: its text holds no password, and it carries no inner exception that a log could write.</summary>
public sealed class DatabaseException(string message) : Exception(message);

/// <summary>
/// One kind of database, read only. Every call opens its own connection and closes it. Failures are
/// <see cref="DatabaseException"/>; a cancelled call throws <see cref="OperationCanceledException"/>.
/// </summary>
public interface IDatabasePort
{
    DatabaseKind Kind { get; }

    Task TestAsync(DatabaseConnection connection, string? password, CancellationToken ct = default);

    Task<IReadOnlyList<DatabaseTable>> GetTablesAsync(DatabaseConnection connection, string? password, CancellationToken ct = default);

    /// <summary>
    /// Runs one statement that passed <see cref="ReadOnlySql.Check"/>; the implementation checks it again.
    /// <paramref name="values"/> holds the value of each {{name}} in <paramref name="sql"/>; it is sent as a parameter.
    /// </summary>
    Task<DatabaseResult> QueryAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> values, DatabaseLimits limits, CancellationToken ct = default);
}

/// <summary>
/// Passwords, encrypted for the Windows user and kept outside the cards. A password belongs to a server and a user, so a
/// card whose server was changed (by an import, an undo, a variable or another program) can't send it somewhere else.
/// </summary>
public interface IDatabasePasswordStore
{
    bool Has(DatabaseConnection connection);

    string? Get(DatabaseConnection connection);

    /// <summary>Keeps the password; null or empty removes it.</summary>
    void Save(DatabaseConnection connection, string? password);
}
