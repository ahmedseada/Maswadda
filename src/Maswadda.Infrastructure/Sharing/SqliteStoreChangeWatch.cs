using Maswadda.Application.Sharing;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Sharing;

/// <summary>
/// SQLite counts the commits that other connections make. Asking for that number costs next to nothing and misses no
/// writer: undo, tools, conversions and whatever is added later all commit.
/// </summary>
public sealed class SqliteStoreChangeWatch(SqliteConnectionFactory connections) : IStoreChangeWatch
{
    public async Task<IStoreChangeReader> OpenAsync(CancellationToken ct) => new Reader(await connections.CreateOpenConnectionAsync(ct).ConfigureAwait(false));

    private sealed class Reader(SqliteConnection connection) : IStoreChangeReader
    {
        public async Task<long> ReadAsync(CancellationToken ct)
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA data_version;";
            return (long)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
