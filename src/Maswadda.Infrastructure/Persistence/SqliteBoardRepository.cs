using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite implementation of <see cref="IBoardRepository"/>.</summary>
public sealed class SqliteBoardRepository : IBoardRepository
{
    private const string SelectColumns =
        "id, title, description, pan_x, pan_y, zoom, is_grid_snap_enabled, folder_id, is_pinned, sort_order, show_code_line_numbers, canvas_background, created_at, updated_at, project_folder, agent_command";

    private const string BoardsTable = "boards";
    private const string FoldersTable = "board_folders";

    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteBoardRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM boards ORDER BY is_pinned DESC, sort_order ASC, updated_at DESC, created_at DESC;";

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
            INSERT INTO boards (
                id, title, description, pan_x, pan_y, zoom, is_grid_snap_enabled,
                folder_id, is_pinned, sort_order, show_code_line_numbers, canvas_background,
                created_at, updated_at, project_folder, agent_command
            )
            VALUES (
                @id, @title, @description, @panX, @panY, @zoom, @gridSnap,
                @folderId, @isPinned, @sortOrder, @showLineNumbers, @canvasBg,
                @createdAt, @updatedAt, @projectFolder, @agentCommand
            )
            ON CONFLICT(id) DO UPDATE SET
                title = excluded.title,
                description = excluded.description,
                pan_x = excluded.pan_x,
                pan_y = excluded.pan_y,
                zoom = excluded.zoom,
                is_grid_snap_enabled = excluded.is_grid_snap_enabled,
                folder_id = excluded.folder_id,
                is_pinned = excluded.is_pinned,
                sort_order = excluded.sort_order,
                show_code_line_numbers = excluded.show_code_line_numbers,
                canvas_background = excluded.canvas_background,
                project_folder = excluded.project_folder,
                agent_command = excluded.agent_command,
                updated_at = excluded.updated_at;
            """;

        cmd.Parameters.AddWithValue("@id", board.Id.ToString("D"));
        cmd.Parameters.AddWithValue("@title", board.Title);
        cmd.Parameters.AddWithValue("@description", SqlitePersistenceHelpers.ToDbValue(board.Description));
        cmd.Parameters.AddWithValue("@panX", board.Viewport.PanX);
        cmd.Parameters.AddWithValue("@panY", board.Viewport.PanY);
        cmd.Parameters.AddWithValue("@zoom", board.Viewport.Zoom);
        cmd.Parameters.AddWithValue("@gridSnap", board.IsGridSnapEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@folderId", SqlitePersistenceHelpers.ToDbValue(board.FolderId?.ToString("D")));
        cmd.Parameters.AddWithValue("@isPinned", board.IsPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("@sortOrder", board.SortOrder);
        cmd.Parameters.AddWithValue("@showLineNumbers", board.ShowCodeLineNumbers ? 1 : 0);
        cmd.Parameters.AddWithValue("@canvasBg", SqlitePersistenceHelpers.ToDbValue(board.CanvasBackgroundStyle));
        cmd.Parameters.AddWithValue("@projectFolder", SqlitePersistenceHelpers.ToDbValue(board.ProjectFolder));
        cmd.Parameters.AddWithValue("@agentCommand", SqlitePersistenceHelpers.ToDbValue(board.AgentCommand));
        cmd.Parameters.AddWithValue("@createdAt", SqlitePersistenceHelpers.FormatTimestamp(board.CreatedAt));
        cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(board.UpdatedAt));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, is_collapsed, sort_order, created_at, updated_at FROM board_folders ORDER BY sort_order ASC, name ASC;";

        List<BoardFolder> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(BoardFolder.Rehydrate(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                !reader.IsDBNull(2) && reader.GetInt64(2) != 0,
                reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(4)),
                SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(5))));
        }

        return results;
    }

    public async Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO board_folders (id, name, is_collapsed, sort_order, created_at, updated_at)
            VALUES (@id, @name, @isCollapsed, @sortOrder, @createdAt, @updatedAt)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                is_collapsed = excluded.is_collapsed,
                sort_order = excluded.sort_order,
                updated_at = excluded.updated_at;
            """;

        cmd.Parameters.AddWithValue("@id", folder.Id.ToString("D"));
        cmd.Parameters.AddWithValue("@name", folder.Name);
        cmd.Parameters.AddWithValue("@isCollapsed", folder.IsCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("@sortOrder", folder.SortOrder);
        cmd.Parameters.AddWithValue("@createdAt", SqlitePersistenceHelpers.FormatTimestamp(folder.CreatedAt));
        cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(folder.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        await using (SqliteCommand ungroupCmd = connection.CreateCommand())
        {
            ungroupCmd.Transaction = tx;
            ungroupCmd.CommandText = "UPDATE boards SET folder_id = NULL WHERE folder_id = @id;";
            ungroupCmd.Parameters.AddWithValue("@id", folderId.ToString("D"));
            await ungroupCmd.ExecuteNonQueryAsync(ct);
        }

        await using (SqliteCommand deleteCmd = connection.CreateCommand())
        {
            deleteCmd.Transaction = tx;
            deleteCmd.CommandText = "DELETE FROM board_folders WHERE id = @id;";
            deleteCmd.Parameters.AddWithValue("@id", folderId.ToString("D"));
            await deleteCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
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

    /// <summary>One query: each pad's last edit (pad row or any card) and its open / done card tasks.</summary>
    public async Task<IReadOnlyList<PadActivity>> GetPadActivityAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT b.id,
                   b.updated_at,
                   (SELECT MAX(i.updated_at) FROM canvas_items i WHERE i.board_id = b.id),
                   (SELECT COUNT(*) FROM canvas_items i WHERE i.board_id = b.id AND i.is_task = 1 AND i.is_task_done = 0),
                   (SELECT COUNT(*) FROM canvas_items i WHERE i.board_id = b.id AND i.is_task = 1 AND i.is_task_done = 1)
            FROM boards b;
            """;

        List<PadActivity> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            DateTimeOffset boardEdited = SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(1));
            DateTimeOffset? cardEdited = reader.IsDBNull(2) ? null : SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(2));
            results.Add(new PadActivity(
                Guid.Parse(reader.GetString(0)),
                cardEdited > boardEdited ? cardEdited.Value : boardEdited,
                reader.GetInt32(3),
                reader.GetInt32(4)));
        }

        return results;
    }

    // ---- Column-scoped edits: each statement touches only its own column(s) and updated_at. ----

    public Task RenameAsync(Guid boardId, string title, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "title = @v", updatedAt, ct, title.Trim());

    public Task SetFolderAsync(Guid boardId, Guid? folderId, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "folder_id = @v", updatedAt, ct, SqlitePersistenceHelpers.ToDbValue(folderId == Guid.Empty ? null : folderId?.ToString("D")));

    public Task SetPinnedAsync(Guid boardId, bool isPinned, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "is_pinned = @v", updatedAt, ct, isPinned ? 1 : 0);

    public Task SetSortOrdersAsync(IReadOnlyList<SortOrderAssignment> orders, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateSortOrdersAsync(BoardsTable, orders, updatedAt, ct);

    public Task SetViewportAsync(Guid boardId, ViewportState viewport, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "pan_x = @v, pan_y = @v1, zoom = @v2", updatedAt, ct, viewport.PanX, viewport.PanY, viewport.Zoom);

    public Task SetGridSnapAsync(Guid boardId, bool enabled, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "is_grid_snap_enabled = @v", updatedAt, ct, enabled ? 1 : 0);

    public Task SetShowCodeLineNumbersAsync(Guid boardId, bool enabled, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "show_code_line_numbers = @v", updatedAt, ct, enabled ? 1 : 0);

    public Task SetCanvasBackgroundAsync(Guid boardId, string? style, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "canvas_background = @v", updatedAt, ct, SqlitePersistenceHelpers.ToDbValue(string.IsNullOrWhiteSpace(style) ? null : style.Trim()));

    public Task SetProjectFolderAsync(Guid boardId, string? folder, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "project_folder = @v", updatedAt, ct, SqlitePersistenceHelpers.ToDbValue(string.IsNullOrWhiteSpace(folder) ? null : folder.Trim()));

    public Task SetAgentCommandAsync(Guid boardId, string? agent, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(BoardsTable, boardId, "agent_command = @v", updatedAt, ct, SqlitePersistenceHelpers.ToDbValue(string.IsNullOrWhiteSpace(agent) ? null : agent.Trim()));

    public Task RenameFolderAsync(Guid folderId, string name, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(FoldersTable, folderId, "name = @v", updatedAt, ct, name.Trim());

    public Task SetFolderCollapsedAsync(Guid folderId, bool isCollapsed, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateAsync(FoldersTable, folderId, "is_collapsed = @v", updatedAt, ct, isCollapsed ? 1 : 0);

    public Task SetFolderSortOrdersAsync(IReadOnlyList<SortOrderAssignment> orders, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        UpdateSortOrdersAsync(FoldersTable, orders, updatedAt, ct);

    /// <summary>Runs <c>UPDATE {table} SET {assignments}, updated_at WHERE id</c>; values bind to @v, @v1, @v2, ...</summary>
    private async Task UpdateAsync(string table, Guid id, string assignments, DateTimeOffset updatedAt, CancellationToken ct, params object[] values)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"UPDATE {table} SET {assignments}, updated_at = @updatedAt WHERE id = @id;";
        for (int i = 0; i < values.Length; i++)
        {
            cmd.Parameters.AddWithValue(i == 0 ? "@v" : $"@v{i}", values[i]);
        }

        cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(updatedAt));
        cmd.Parameters.AddWithValue("@id", id.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task UpdateSortOrdersAsync(string table, IReadOnlyList<SortOrderAssignment> orders, DateTimeOffset updatedAt, CancellationToken ct)
    {
        if (orders.Count == 0)
        {
            return;
        }

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"UPDATE {table} SET sort_order = @sortOrder, updated_at = @updatedAt WHERE id = @id;";
            SqliteParameter sortParam = cmd.Parameters.Add("@sortOrder", SqliteType.Integer);
            SqliteParameter idParam = cmd.Parameters.Add("@id", SqliteType.Text);
            cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(updatedAt));
            foreach (SortOrderAssignment order in orders)
            {
                sortParam.Value = order.SortOrder;
                idParam.Value = order.Id.ToString("D");
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    private static Board ReadBoard(SqliteDataReader reader)
    {
        string? rawFolder = SqlitePersistenceHelpers.ReadNullableString(reader, 7);
        Guid? folderId = Guid.TryParse(rawFolder, out Guid parsedFolder) ? parsedFolder : null;
        return Board.Rehydrate(
            id: Guid.Parse(reader.GetString(0)),
            title: reader.GetString(1),
            description: SqlitePersistenceHelpers.ReadNullableString(reader, 2),
            viewport: ViewportState.Create(
                reader.GetDouble(3),
                reader.GetDouble(4),
                reader.GetDouble(5)),
            isGridSnapEnabled: reader.GetInt64(6) != 0,
            createdAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(12)),
            updatedAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(13)),
            folderId: folderId,
            isPinned: !reader.IsDBNull(8) && reader.GetInt64(8) != 0,
            sortOrder: reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
            showCodeLineNumbers: reader.IsDBNull(10) || reader.GetInt64(10) != 0,
            canvasBackgroundStyle: SqlitePersistenceHelpers.ReadNullableString(reader, 11),
            projectFolder: SqlitePersistenceHelpers.ReadNullableString(reader, 14),
            agentCommand: SqlitePersistenceHelpers.ReadNullableString(reader, 15));
    }
}
