using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite implementation of <see cref="ICanvasItemRepository"/> with transactional batch writes and FTS5 search.</summary>
public sealed class SqliteCanvasItemRepository : ICanvasItemRepository
{
    private const int DeleteChunkSize = 500;
    private const string SelectColumns =
        "id, board_id, item_type, title, text_content, storage_mode, file_path, original_file_name, " +
        "mime_type, file_size_bytes, duration_ms, x, y, width, height, z_index, accent_color, is_minimal, created_at, updated_at";

    private const string UpsertSql = """
        INSERT INTO canvas_items (
            id, board_id, item_type, title, text_content, storage_mode, file_path, original_file_name,
            mime_type, file_size_bytes, duration_ms, x, y, width, height, z_index, accent_color, is_minimal, created_at, updated_at
        )
        VALUES (
            @id, @boardId, @itemType, @title, @textContent, @storageMode, @filePath, @originalFileName,
            @mimeType, @fileSizeBytes, @durationMs, @x, @y, @width, @height, @zIndex, @accentColor, @isMinimal, @createdAt, @updatedAt
        )
        ON CONFLICT(id) DO UPDATE SET
            item_type = excluded.item_type,
            title = excluded.title,
            text_content = excluded.text_content,
            storage_mode = excluded.storage_mode,
            file_path = excluded.file_path,
            original_file_name = excluded.original_file_name,
            mime_type = excluded.mime_type,
            file_size_bytes = excluded.file_size_bytes,
            duration_ms = excluded.duration_ms,
            x = excluded.x,
            y = excluded.y,
            width = excluded.width,
            height = excluded.height,
            z_index = excluded.z_index,
            accent_color = excluded.accent_color,
            is_minimal = excluded.is_minimal,
            updated_at = excluded.updated_at;
        """;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteCanvasItemRepository> _logger;

    public SqliteCanvasItemRepository(
        SqliteConnectionFactory connectionFactory,
        ILogger<SqliteCanvasItemRepository> logger)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<CanvasItem>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM canvas_items WHERE board_id = @boardId ORDER BY z_index ASC, created_at ASC;";
        cmd.Parameters.AddWithValue("@boardId", boardId.ToString("D"));

        List<CanvasItem> items = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    public async Task<CanvasItem?> GetByIdAsync(Guid itemId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM canvas_items WHERE id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", itemId.ToString("D"));

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadItem(reader) : null;
    }

    public async Task SaveAsync(CanvasItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = CreateUpsertCommand(connection, transaction: null, out UpsertParameters parameters);
        BindUpsertParameters(parameters, item);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using SqliteCommand cmd = CreateUpsertCommand(connection, tx, out UpsertParameters parameters);
        await cmd.PrepareAsync(ct);

        foreach (CanvasItem item in items)
        {
            BindUpsertParameters(parameters, item);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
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

            cmd.CommandText = $"DELETE FROM canvas_items WHERE id IN ({string.Join(", ", paramNames)});";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<SearchMatch>> SearchAsync(
        string query,
        Guid? boardId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        string trimmed = query.Trim();
        string? ftsQuery = SqliteSchemaMigrator.BuildSafeFtsQuery(trimmed);

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);

        if (ftsQuery is not null && trimmed.Length >= 2)
        {
            try
            {
                IReadOnlyList<SearchMatch> ftsMatches = await SearchFtsAsync(connection, ftsQuery, boardId, ct);
                if (ftsMatches.Count > 0 || !ContainsNonWordSearchChars(trimmed))
                {
                    return ftsMatches;
                }
            }
            catch (SqliteException ex)
            {
                _logger.LogWarning(ex, "FTS5 search failed for query '{Query}'; falling back to LIKE search.", trimmed);
            }
        }

        return await SearchLikeAsync(connection, trimmed, boardId, ct);
    }

    private static async Task<IReadOnlyList<SearchMatch>> SearchFtsAsync(
        SqliteConnection connection,
        string ftsQuery,
        Guid? boardId,
        CancellationToken ct)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        string boardFilter = boardId.HasValue ? "AND ci.board_id = @boardId" : string.Empty;
        cmd.CommandText = $"""
            SELECT ci.id, ci.board_id, b.title, ci.title, ci.item_type,
                   snippet(canvas_items_fts, -1, '', '', '...', 12) AS match_snippet
            FROM canvas_items_fts
            INNER JOIN canvas_items ci ON ci.rowid = canvas_items_fts.rowid
            INNER JOIN boards b ON b.id = ci.board_id
            WHERE canvas_items_fts MATCH @ftsQuery
              {boardFilter}
            ORDER BY bm25(canvas_items_fts), ci.updated_at DESC
            LIMIT 50;
            """;

        cmd.Parameters.AddWithValue("@ftsQuery", ftsQuery);
        if (boardId.HasValue)
        {
            cmd.Parameters.AddWithValue("@boardId", boardId.Value.ToString("D"));
        }

        return await ReadSearchMatchesAsync(cmd, ct);
    }

    private static async Task<IReadOnlyList<SearchMatch>> SearchLikeAsync(
        SqliteConnection connection,
        string rawQuery,
        Guid? boardId,
        CancellationToken ct)
    {
        string escaped = rawQuery
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
        string pattern = $"%{escaped}%";

        await using SqliteCommand cmd = connection.CreateCommand();
        string boardFilter = boardId.HasValue ? "AND ci.board_id = @boardId" : string.Empty;
        cmd.CommandText = $"""
            SELECT ci.id, ci.board_id, b.title, ci.title, ci.item_type,
                   COALESCE(NULLIF(substr(ci.text_content, 1, 120), ''), ci.original_file_name, ci.title) AS match_snippet
            FROM canvas_items ci
            INNER JOIN boards b ON b.id = ci.board_id
            WHERE (
                ci.title LIKE @pattern ESCAPE '\'
                OR COALESCE(ci.text_content, '') LIKE @pattern ESCAPE '\'
                OR COALESCE(ci.original_file_name, '') LIKE @pattern ESCAPE '\'
            )
            {boardFilter}
            ORDER BY ci.updated_at DESC
            LIMIT 50;
            """;

        cmd.Parameters.AddWithValue("@pattern", pattern);
        if (boardId.HasValue)
        {
            cmd.Parameters.AddWithValue("@boardId", boardId.Value.ToString("D"));
        }

        return await ReadSearchMatchesAsync(cmd, ct);
    }

    private static async Task<IReadOnlyList<SearchMatch>> ReadSearchMatchesAsync(SqliteCommand cmd, CancellationToken ct)
    {
        List<SearchMatch> matches = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            matches.Add(new SearchMatch(
                ItemId: Guid.Parse(reader.GetString(0)),
                BoardId: Guid.Parse(reader.GetString(1)),
                BoardTitle: reader.GetString(2),
                ItemTitle: reader.GetString(3),
                ItemType: (CanvasItemType)reader.GetInt32(4),
                Snippet: SqlitePersistenceHelpers.ReadNullableString(reader, 5)));
        }

        return matches;
    }

    private static bool ContainsNonWordSearchChars(string value)
    {
        foreach (char ch in value)
        {
            if (!char.IsLetterOrDigit(ch) && !char.IsWhiteSpace(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static SqliteCommand CreateUpsertCommand(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        out UpsertParameters parameters)
    {
        SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = UpsertSql;

        parameters = new UpsertParameters(
            Id: cmd.Parameters.Add("@id", SqliteType.Text),
            BoardId: cmd.Parameters.Add("@boardId", SqliteType.Text),
            ItemType: cmd.Parameters.Add("@itemType", SqliteType.Integer),
            Title: cmd.Parameters.Add("@title", SqliteType.Text),
            TextContent: cmd.Parameters.Add("@textContent", SqliteType.Text),
            StorageMode: cmd.Parameters.Add("@storageMode", SqliteType.Integer),
            FilePath: cmd.Parameters.Add("@filePath", SqliteType.Text),
            OriginalFileName: cmd.Parameters.Add("@originalFileName", SqliteType.Text),
            MimeType: cmd.Parameters.Add("@mimeType", SqliteType.Text),
            FileSizeBytes: cmd.Parameters.Add("@fileSizeBytes", SqliteType.Integer),
            DurationMs: cmd.Parameters.Add("@durationMs", SqliteType.Integer),
            X: cmd.Parameters.Add("@x", SqliteType.Real),
            Y: cmd.Parameters.Add("@y", SqliteType.Real),
            Width: cmd.Parameters.Add("@width", SqliteType.Real),
            Height: cmd.Parameters.Add("@height", SqliteType.Real),
            ZIndex: cmd.Parameters.Add("@zIndex", SqliteType.Integer),
            AccentColor: cmd.Parameters.Add("@accentColor", SqliteType.Text),
            IsMinimal: cmd.Parameters.Add("@isMinimal", SqliteType.Integer),
            CreatedAt: cmd.Parameters.Add("@createdAt", SqliteType.Text),
            UpdatedAt: cmd.Parameters.Add("@updatedAt", SqliteType.Text));

        return cmd;
    }

    private static void BindUpsertParameters(UpsertParameters p, CanvasItem item)
    {
        p.Id.Value = item.Id.ToString("D");
        p.BoardId.Value = item.BoardId.ToString("D");
        p.ItemType.Value = (int)item.ItemType;
        p.Title.Value = item.Title;
        p.TextContent.Value = SqlitePersistenceHelpers.ToDbValue(item.TextContent);
        p.StorageMode.Value = (int)item.StorageMode;
        p.FilePath.Value = SqlitePersistenceHelpers.ToDbValue(item.FilePath);
        p.OriginalFileName.Value = SqlitePersistenceHelpers.ToDbValue(item.OriginalFileName);
        p.MimeType.Value = SqlitePersistenceHelpers.ToDbValue(item.MimeType);
        p.FileSizeBytes.Value = SqlitePersistenceHelpers.ToDbValue(item.FileSizeBytes);
        p.DurationMs.Value = SqlitePersistenceHelpers.ToDbValue(item.DurationMs);
        p.X.Value = item.Bounds.X;
        p.Y.Value = item.Bounds.Y;
        p.Width.Value = item.Bounds.Width;
        p.Height.Value = item.Bounds.Height;
        p.ZIndex.Value = item.ZIndex;
        p.AccentColor.Value = SqlitePersistenceHelpers.ToDbValue(item.AccentColor);
        p.IsMinimal.Value = item.IsMinimal ? 1 : 0;
        p.CreatedAt.Value = SqlitePersistenceHelpers.FormatTimestamp(item.CreatedAt);
        p.UpdatedAt.Value = SqlitePersistenceHelpers.FormatTimestamp(item.UpdatedAt);
    }

    private static CanvasItem ReadItem(SqliteDataReader reader) =>
        CanvasItem.Rehydrate(
            id: Guid.Parse(reader.GetString(0)),
            boardId: Guid.Parse(reader.GetString(1)),
            itemType: (CanvasItemType)reader.GetInt32(2),
            title: reader.GetString(3),
            textContent: SqlitePersistenceHelpers.ReadNullableString(reader, 4),
            storageMode: (StorageMode)reader.GetInt32(5),
            filePath: SqlitePersistenceHelpers.ReadNullableString(reader, 6),
            originalFileName: SqlitePersistenceHelpers.ReadNullableString(reader, 7),
            mimeType: SqlitePersistenceHelpers.ReadNullableString(reader, 8),
            fileSizeBytes: SqlitePersistenceHelpers.ReadNullableInt64(reader, 9),
            durationMs: SqlitePersistenceHelpers.ReadNullableInt64(reader, 10),
            bounds: CanvasRect.Create(
                reader.GetDouble(11),
                reader.GetDouble(12),
                reader.GetDouble(13),
                reader.GetDouble(14)),
            zIndex: reader.GetInt32(15),
            accentColor: SqlitePersistenceHelpers.ReadNullableString(reader, 16),
            createdAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(18)),
            updatedAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(19)),
            isMinimal: !reader.IsDBNull(17) && reader.GetInt32(17) != 0);

    private readonly record struct UpsertParameters(
        SqliteParameter Id,
        SqliteParameter BoardId,
        SqliteParameter ItemType,
        SqliteParameter Title,
        SqliteParameter TextContent,
        SqliteParameter StorageMode,
        SqliteParameter FilePath,
        SqliteParameter OriginalFileName,
        SqliteParameter MimeType,
        SqliteParameter FileSizeBytes,
        SqliteParameter DurationMs,
        SqliteParameter X,
        SqliteParameter Y,
        SqliteParameter Width,
        SqliteParameter Height,
        SqliteParameter ZIndex,
        SqliteParameter AccentColor,
        SqliteParameter IsMinimal,
        SqliteParameter CreatedAt,
        SqliteParameter UpdatedAt);
}
