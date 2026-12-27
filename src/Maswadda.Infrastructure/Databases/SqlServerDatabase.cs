using System.Data;
using System.Diagnostics;
using System.Security;
using Maswadda.Application.Databases;
using Microsoft.Data.SqlClient;

namespace Maswadda.Infrastructure.Databases;

/// <summary>
/// SQL Server, LocalDB and Azure SQL. Every query runs in a transaction that is always rolled back, so a write that got
/// past the check of the statement does not stay. That does not cover everything: a rollback gives no sequence number back
/// and undoes nothing a function did outside the database. <c>ApplicationIntent=ReadOnly</c> only asks for a readable copy
/// where the server has one; it forbids nothing. The strong guarantee is a login that may only read, which the card advises.
/// </summary>
public sealed class SqlServerDatabase : IDatabasePort
{
    private const int ConnectSeconds = 15;
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(30);

    public DatabaseKind Kind => DatabaseKind.SqlServer;

    public Task TestAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) =>
        DatabaseReading.RunAsync(async token =>
        {
            await using SqlConnection open = await OpenAsync(connection, password, token).ConfigureAwait(false);
            return true;
        }, ShortTimeout, password, ct);

    public Task<IReadOnlyList<DatabaseTable>> GetTablesAsync(DatabaseConnection connection, string? password, CancellationToken ct = default) =>
        DatabaseReading.RunAsync<IReadOnlyList<DatabaseTable>>(async token =>
        {
            await using SqlConnection open = await OpenAsync(connection, password, token).ConfigureAwait(false);
            await using SqlCommand command = open.CreateCommand();
            command.CommandText = """
                SELECT s.name, o.name, CASE o.type WHEN 'V' THEN 1 ELSE 0 END, c.name,
                    TYPE_NAME(c.user_type_id) + CASE
                        WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar', 'nchar') THEN '(' + CASE c.max_length WHEN -1 THEN 'max' ELSE CAST(c.max_length / 2 AS varchar(9)) END + ')'
                        WHEN TYPE_NAME(c.user_type_id) IN ('varchar', 'char', 'varbinary', 'binary') THEN '(' + CASE c.max_length WHEN -1 THEN 'max' ELSE CAST(c.max_length AS varchar(9)) END + ')'
                        WHEN TYPE_NAME(c.user_type_id) IN ('decimal', 'numeric') THEN '(' + CAST(c.precision AS varchar(9)) + ',' + CAST(c.scale AS varchar(9)) + ')'
                        ELSE '' END
                FROM (SELECT TOP (@max) object_id, schema_id, name, type FROM sys.objects WHERE type IN ('U', 'V') AND is_ms_shipped = 0 ORDER BY SCHEMA_NAME(schema_id), name) o
                JOIN sys.schemas s ON s.schema_id = o.schema_id
                LEFT JOIN sys.columns c ON c.object_id = o.object_id
                ORDER BY s.name, o.name, c.column_id
                """;
            command.Parameters.Add("@max", SqlDbType.Int).Value = DatabaseLimits.MaxTables;
            IReadOnlyList<DatabaseTable> tables = await TableListReader.ReadAsync(await command.ExecuteReaderAsync(token).ConfigureAwait(false), hasSchema: true, token).ConfigureAwait(false);
            await using SqlCommand keys = open.CreateCommand();
            keys.CommandText = """
                SELECT s.name, o.name, c.name, CAST(NULL AS nvarchar(128)), CAST(NULL AS nvarchar(128)), CAST(NULL AS nvarchar(128))
                FROM sys.indexes i
                JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.is_included_column = 0
                JOIN sys.columns c ON c.object_id = k.object_id AND c.column_id = k.column_id
                JOIN sys.objects o ON o.object_id = i.object_id
                JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE i.is_primary_key = 1 AND o.type = 'U' AND o.is_ms_shipped = 0
                UNION ALL
                SELECT s.name, o.name, c.name, ts.name, t.name, tc.name
                FROM sys.foreign_key_columns f
                JOIN sys.objects o ON o.object_id = f.parent_object_id
                JOIN sys.schemas s ON s.schema_id = o.schema_id
                JOIN sys.columns c ON c.object_id = f.parent_object_id AND c.column_id = f.parent_column_id
                JOIN sys.objects t ON t.object_id = f.referenced_object_id
                JOIN sys.schemas ts ON ts.schema_id = t.schema_id
                JOIN sys.columns tc ON tc.object_id = f.referenced_object_id AND tc.column_id = f.referenced_column_id
                WHERE o.is_ms_shipped = 0
                """;
            return await TableListReader.WithKeysAsync(tables, await keys.ExecuteReaderAsync(token).ConfigureAwait(false), hasSchema: true, token).ConfigureAwait(false);
        }, ShortTimeout, password, ct);

    public Task<DatabaseResult> QueryAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> values, DatabaseLimits limits, CancellationToken ct = default) =>
        DatabaseReading.RunAsync(async token =>
        {
            ReadOnlySqlResult check = ReadOnlySql.Check(sql, Kind);
            return check.IsAllowed ? await QueryUncheckedAsync(connection, password, check.Sql, DatabaseReading.Parameters(check, values), limits, token).ConfigureAwait(false) : throw new DatabaseException(check.Refusal!);
        }, limits.Timeout, password, ct);

    /// <summary>Without the check of the statement; internal so that tests can prove that the rollback holds on its own.</summary>
    internal static async Task<DatabaseResult> QueryUncheckedAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> parameters, DatabaseLimits limits, CancellationToken ct)
    {
        await using SqlConnection open = await OpenAsync(connection, password, ct).ConfigureAwait(false);

        // Never committed: disposing it, and closing the connection, roll it back.
        await using var transaction = (SqlTransaction)await open.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using SqlCommand command = open.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, string value) in parameters)
        {
            command.Parameters.Add(name, SqlDbType.NVarChar, value.Length > 4_000 ? -1 : 4_000).Value = value;
        }

        command.CommandTimeout = (int)limits.Timeout.TotalSeconds;
        var clock = Stopwatch.StartNew();
        await using SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct).ConfigureAwait(false);

        // Without Cancel, closing the reader would first fetch all the rows that are left.
        return await DatabaseReading.ReadAsync(reader, limits, clock, command.Cancel, ct).ConfigureAwait(false);
    }

    /// <summary>The connection string never holds the password: it goes to the driver as a credential.</summary>
    internal static string ConnectionStringFor(DatabaseConnection connection) => new SqlConnectionStringBuilder
    {
        DataSource = connection.Server,
        InitialCatalog = connection.Database,
        IntegratedSecurity = connection.UseWindowsSignIn,
        Encrypt = connection.Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
        TrustServerCertificate = connection.TrustServerCertificate,
        ApplicationIntent = ApplicationIntent.ReadOnly,
        ApplicationName = "Maswadda",
        ConnectTimeout = ConnectSeconds,
        PersistSecurityInfo = false,
        Enlist = false,

        // No signed-in connection stays open after the click.
        Pooling = false
    }.ConnectionString;

    private static async Task<SqlConnection> OpenAsync(DatabaseConnection connection, string? password, CancellationToken ct)
    {
        if (!connection.UseWindowsSignIn && string.IsNullOrEmpty(password))
        {
            throw new DatabaseException("Type the password first.");
        }

        var open = new SqlConnection(ConnectionStringFor(connection), connection.UseWindowsSignIn ? null : new SqlCredential(connection.User, Secure(password!)));
        try
        {
            await open.OpenAsync(ct).ConfigureAwait(false);
            return open;
        }
        catch
        {
            await open.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static SecureString Secure(string password)
    {
        var secure = new SecureString();
        foreach (char c in password)
        {
            secure.AppendChar(c);
        }

        secure.MakeReadOnly();
        return secure;
    }
}
