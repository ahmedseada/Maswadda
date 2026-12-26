using System.Runtime.CompilerServices;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>
/// Creates configured, pooled SQLite connections with WAL and foreign keys enabled. SQLite answers on the thread that asks,
/// whatever its methods are called, so <see cref="OpenToReadAsync"/> and <see cref="OpenToWriteAsync"/> go on on another
/// thread: a window that awaits a repository never waits for the disk.
/// </summary>
public sealed class SqliteConnectionFactory
{
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly Lock _turns = new();
    private Task _lastWrite = Task.CompletedTask;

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

    /// <summary>For reading, off the caller's thread. It sees every write that was asked for before it.</summary>
    public ConfiguredTaskAwaitable<SqliteConnection> OpenToReadAsync(CancellationToken ct = default)
    {
        Task before = LastWrite();
        return Task.Run(async () =>
        {
            await before.WaitAsync(ct);
            return await CreateOpenConnectionAsync(ct);
        }).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
    }

    /// <summary>
    /// For writing, off the caller's thread. Writes happen one after another in the order they were asked for, so a late older
    /// one never replaces a newer one. The turn ends when the connection is disposed: open no second one meanwhile.
    /// Values that can change must be copied before this is called.
    /// </summary>
    public ConfiguredTaskAwaitable<SqliteConnection> OpenToWriteAsync(CancellationToken ct = default)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task before;
        lock (_turns)
        {
            before = _lastWrite;
            _lastWrite = turn.Task;
        }

        return Task.Run(async () =>
        {
            await before; // a turn never fails
            var connection = new WriteConnection(_connectionString, turn);
            try
            {
                ct.ThrowIfCancellationRequested();
                await OpenAsync(connection, ct);
                return (SqliteConnection)connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
    }

    /// <summary>Ends when the writes asked for until now are done.</summary>
    public Task WhenWrittenAsync() => LastWrite();

    /// <summary>
    /// Opens a new SQLite connection and applies Maswadda runtime PRAGMAs, on the caller's thread and without a turn: for the
    /// start and for connections that stay open.
    /// </summary>
    public async Task<SqliteConnection> CreateOpenConnectionAsync(CancellationToken ct = default)
    {
        SqliteConnection connection = new(_connectionString);
        try
        {
            await OpenAsync(connection, ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private Task LastWrite()
    {
        lock (_turns)
        {
            return _lastWrite;
        }
    }

    private async Task OpenAsync(SqliteConnection connection, CancellationToken ct)
    {
        string? parentDir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        await connection.OpenAsync(ct);

        await using SqliteCommand pragmaCmd = connection.CreateCommand();
        pragmaCmd.CommandText = """
            PRAGMA foreign_keys = ON;
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            """;
        await pragmaCmd.ExecuteNonQueryAsync(ct);
    }

    private sealed class WriteConnection(string connectionString, TaskCompletionSource turn) : SqliteConnection(connectionString)
    {
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                turn.TrySetResult();
            }
        }
    }
}
