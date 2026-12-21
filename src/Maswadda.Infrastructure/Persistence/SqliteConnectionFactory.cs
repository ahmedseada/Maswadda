using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>Creates configured, pooled SQLite connections with WAL and foreign keys enabled.</summary>
public sealed class SqliteConnectionFactory
{
    private readonly string _databasePath;
    private readonly string _connectionString;

    public SqliteConnectionFactory(MaswaddaStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _databasePath = options.DatabasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
    }

    public string DatabasePath => _databasePath;

    /// <summary>Opens a new SQLite connection and applies Maswadda runtime PRAGMAs.</summary>
    public async Task<SqliteConnection> CreateOpenConnectionAsync(CancellationToken ct = default)
    {
        string? parentDir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        SqliteConnection connection = new(_connectionString);
        try
        {
            await connection.OpenAsync(ct);

            await using SqliteCommand pragmaCmd = connection.CreateCommand();
            pragmaCmd.CommandText = """
                PRAGMA foreign_keys = ON;
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                """;
            await pragmaCmd.ExecuteNonQueryAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
