using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite implementation of <see cref="IBoardRepository"/>.</summary>
public sealed class SqliteBoardRepository : IBoardRepository
{
    private const string SelectColumns =
        "id, title, description, pan_x, pan_y, zoom, is_grid_snap_enabled, created_at, updated_at";

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteBoardRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM boards ORDER BY updated_at DESC, created_at DESC;";

        List<Board> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(ReadBoard(reader));
        }

        return results;
    }

    public async Task<Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM boards WHERE id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", boardId.ToString("D"));

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadBoard(reader) : null;
    }

    public async Task SaveAsync(Board board, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(board);

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO boards (id, title, description, pan_x, pan_y, zoom, is_grid_snap_enabled, created_at, updated_at)
            VALUES (@id, @title, @description, @panX, @panY, @zoom, @gridSnap, @createdAt, @updatedAt)
            ON CONFLICT(id) DO UPDATE SET
                title = excluded.title,
                description = excluded.description,
                pan_x = excluded.pan_x,
                pan_y = excluded.pan_y,
                zoom = excluded.zoom,
                is_grid_snap_enabled = excluded.is_grid_snap_enabled,
                updated_at = excluded.updated_at;
            """;

        cmd.Parameters.AddWithValue("@id", board.Id.ToString("D"));
        cmd.Parameters.AddWithValue("@title", board.Title);
        cmd.Parameters.AddWithValue("@description", SqlitePersistenceHelpers.ToDbValue(board.Description));
        cmd.Parameters.AddWithValue("@panX", board.Viewport.PanX);
        cmd.Parameters.AddWithValue("@panY", board.Viewport.PanY);
        cmd.Parameters.AddWithValue("@zoom", board.Viewport.Zoom);
        cmd.Parameters.AddWithValue("@gridSnap", board.IsGridSnapEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@createdAt", SqlitePersistenceHelpers.FormatTimestamp(board.CreatedAt));
        cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(board.UpdatedAt));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(Guid boardId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        // Explicitly delete items before the board so FTS5 delete triggers fire reliably.
        await using (SqliteCommand deleteConnections = connection.CreateCommand())
        {
            deleteConnections.Transaction = tx;
            deleteConnections.CommandText = "DELETE FROM canvas_connections WHERE board_id = @id;";
            deleteConnections.Parameters.AddWithValue("@id", boardId.ToString("D"));
            await deleteConnections.ExecuteNonQueryAsync(ct);
        }

        await using (SqliteCommand deleteItems = connection.CreateCommand())
        {
            deleteItems.Transaction = tx;
            deleteItems.CommandText = "DELETE FROM canvas_items WHERE board_id = @id;";
            deleteItems.Parameters.AddWithValue("@id", boardId.ToString("D"));
            await deleteItems.ExecuteNonQueryAsync(ct);
        }

        await using (SqliteCommand deleteBoard = connection.CreateCommand())
        {
            deleteBoard.Transaction = tx;
            deleteBoard.CommandText = "DELETE FROM boards WHERE id = @id;";
            deleteBoard.Parameters.AddWithValue("@id", boardId.ToString("D"));
            await deleteBoard.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static Board ReadBoard(SqliteDataReader reader) =>
        Board.Rehydrate(
            id: Guid.Parse(reader.GetString(0)),
            title: reader.GetString(1),
            description: SqlitePersistenceHelpers.ReadNullableString(reader, 2),
            viewport: ViewportState.Create(
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.GetDouble(5)),
            isGridSnapEnabled: reader.GetInt64(6) != 0,
            createdAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(7)),
            updatedAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(8)));
}
