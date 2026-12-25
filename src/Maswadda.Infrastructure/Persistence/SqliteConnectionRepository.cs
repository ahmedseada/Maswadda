using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite implementation of <see cref="IConnectionRepository"/>.</summary>
public sealed class SqliteConnectionRepository : IConnectionRepository
{
    private const int DeleteChunkSize = 500;
    private const string SelectColumns =
        "id, board_id, source_item_id, target_item_id, label, style, created_at";

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteConnectionRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlyList<CanvasConnection>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM canvas_connections WHERE board_id = @boardId ORDER BY created_at ASC;";
        cmd.Parameters.AddWithValue("@boardId", boardId.ToString("D"));

        List<CanvasConnection> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(ReadConnection(reader));
        }

        return results;
    }

    public async Task<CanvasConnection?> GetByIdAsync(Guid connectionId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM canvas_connections WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", connectionId.ToString("D"));
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadConnection(reader) : null;
    }

    public async Task SaveAsync(CanvasConnection connectionEntity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connectionEntity);

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO canvas_connections (id, board_id, source_item_id, target_item_id, label, style, created_at)
            VALUES (@id, @boardId, @sourceItemId, @targetItemId, @label, @style, @createdAt)
            ON CONFLICT(id) DO UPDATE SET
                label = excluded.label,
                style = excluded.style;
            """;

        cmd.Parameters.AddWithValue("@id", connectionEntity.Id.ToString("D"));
        cmd.Parameters.AddWithValue("@boardId", connectionEntity.BoardId.ToString("D"));
        cmd.Parameters.AddWithValue("@sourceItemId", connectionEntity.SourceItemId.ToString("D"));
        cmd.Parameters.AddWithValue("@targetItemId", connectionEntity.TargetItemId.ToString("D"));
        cmd.Parameters.AddWithValue("@label", SqlitePersistenceHelpers.ToDbValue(connectionEntity.Label));
        cmd.Parameters.AddWithValue("@style", (int)connectionEntity.Style);
        cmd.Parameters.AddWithValue("@createdAt", SqlitePersistenceHelpers.FormatTimestamp(connectionEntity.CreatedAt));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(Guid connectionId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM canvas_connections WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", connectionId.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return;
        }

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        for (int offset = 0; offset < itemIds.Count; offset += DeleteChunkSize)
        {
            int count = Math.Min(DeleteChunkSize, itemIds.Count - offset);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;

            string[] paramNames = new string[count];
            for (int i = 0; i < count; i++)
            {
                string paramName = $"@id{i}";
                paramNames[i] = paramName;
                cmd.Parameters.AddWithValue(paramName, itemIds[offset + i].ToString("D"));
            }

            string inClause = string.Join(", ", paramNames);
            cmd.CommandText = $"DELETE FROM canvas_connections WHERE source_item_id IN ({inClause}) OR target_item_id IN ({inClause});";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static CanvasConnection ReadConnection(SqliteDataReader reader) =>
        CanvasConnection.Rehydrate(
            id: Guid.Parse(reader.GetString(0)),
            boardId: Guid.Parse(reader.GetString(1)),
            sourceItemId: Guid.Parse(reader.GetString(2)),
            targetItemId: Guid.Parse(reader.GetString(3)),
            label: SqlitePersistenceHelpers.ReadNullableString(reader, 4),
            style: (ConnectionStyle)reader.GetInt32(5),
            createdAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(6)));
}
