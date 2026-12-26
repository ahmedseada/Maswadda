using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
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
        "mime_type, file_size_bytes, duration_ms, x, y, width, height, z_index, accent_color, is_minimal, text_alignment, " +
        "font_family, font_size, is_bold, is_italic, text_color, background_color, " +
        "is_collapsed, is_task, is_task_done, border_color, code_language, show_code_line_numbers, bullet_marker_style, " +
        "created_at, updated_at, metadata";

    private const string UpsertSql = """
        INSERT INTO canvas_items (
            id, board_id, item_type, title, text_content, storage_mode, file_path, original_file_name,
            mime_type, file_size_bytes, duration_ms, x, y, width, height, z_index, accent_color, is_minimal, text_alignment,
            font_family, font_size, is_bold, is_italic, text_color, background_color,
            is_collapsed, is_task, is_task_done, border_color, code_language, show_code_line_numbers, bullet_marker_style,
            created_at, updated_at, metadata
        )
        VALUES (
            @id, @boardId, @itemType, @title, @textContent, @storageMode, @filePath, @originalFileName,
            @mimeType, @fileSizeBytes, @durationMs, @x, @y, @width, @height, @zIndex, @accentColor, @isMinimal, @textAlignment,
            @fontFamily, @fontSize, @isBold, @isItalic, @textColor, @backgroundColor,
            @isCollapsed, @isTask, @isTaskDone, @borderColor, @codeLanguage, @showCodeLineNumbers, @bulletMarkerStyle,
            @createdAt, @updatedAt, @metadata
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
            text_alignment = excluded.text_alignment,
            font_family = excluded.font_family,
            font_size = excluded.font_size,
            is_bold = excluded.is_bold,
            is_italic = excluded.is_italic,
            text_color = excluded.text_color,
            background_color = excluded.background_color,
            is_collapsed = excluded.is_collapsed,
            is_task = excluded.is_task,
            is_task_done = excluded.is_task_done,
            border_color = excluded.border_color,
            code_language = excluded.code_language,
            show_code_line_numbers = excluded.show_code_line_numbers,
            bullet_marker_style = excluded.bullet_marker_style,
            updated_at = excluded.updated_at,
            metadata = excluded.metadata;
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
        await using SqliteConnection connection = await _connectionFactory.OpenToReadAsync(ct);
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
        await using SqliteConnection connection = await _connectionFactory.OpenToReadAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM canvas_items WHERE id = @id LIMIT 1;";
        cmd.Parameters.AddWithValue("@id", itemId.ToString("D"));

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadItem(reader) : null;
    }

    public async Task SaveAsync(CanvasItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        CanvasItem state = CanvasItemCopy.Clone(item); // the card goes on changing while this waits for its turn

        await using SqliteConnection connection = await _connectionFactory.OpenToWriteAsync(ct);
        await using SqliteCommand cmd = CreateUpsertCommand(connection, transaction: null, out UpsertParameters parameters);
        BindUpsertParameters(parameters, state);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        CanvasItem[] states = [.. items.Select(CanvasItemCopy.Clone)];
        await using SqliteConnection connection = await _connectionFactory.OpenToWriteAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using SqliteCommand cmd = CreateUpsertCommand(connection, tx, out UpsertParameters parameters);
        await cmd.PrepareAsync(ct);

        foreach (CanvasItem item in states)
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

        await using SqliteConnection connection = await _connectionFactory.OpenToWriteAsync(ct);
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

        await using SqliteConnection connection = await _connectionFactory.OpenToReadAsync(ct);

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
                ItemType: LegacyElementMigration.TargetOf((CanvasItemType)reader.GetInt32(4)),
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
            TextAlignment: cmd.Parameters.Add("@textAlignment", SqliteType.Integer),
            FontFamily: cmd.Parameters.Add("@fontFamily", SqliteType.Text),
            FontSize: cmd.Parameters.Add("@fontSize", SqliteType.Real),
            IsBold: cmd.Parameters.Add("@isBold", SqliteType.Integer),
            IsItalic: cmd.Parameters.Add("@isItalic", SqliteType.Integer),
            TextColor: cmd.Parameters.Add("@textColor", SqliteType.Text),
            BackgroundColor: cmd.Parameters.Add("@backgroundColor", SqliteType.Text),
            IsCollapsed: cmd.Parameters.Add("@isCollapsed", SqliteType.Integer),
            IsTask: cmd.Parameters.Add("@isTask", SqliteType.Integer),
            IsTaskDone: cmd.Parameters.Add("@isTaskDone", SqliteType.Integer),
            BorderColor: cmd.Parameters.Add("@borderColor", SqliteType.Text),
            CodeLanguage: cmd.Parameters.Add("@codeLanguage", SqliteType.Text),
            ShowCodeLineNumbers: cmd.Parameters.Add("@showCodeLineNumbers", SqliteType.Integer),
            BulletMarkerStyle: cmd.Parameters.Add("@bulletMarkerStyle", SqliteType.Text),
            CreatedAt: cmd.Parameters.Add("@createdAt", SqliteType.Text),
            UpdatedAt: cmd.Parameters.Add("@updatedAt", SqliteType.Text),
            Metadata: cmd.Parameters.Add("@metadata", SqliteType.Text));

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
        p.TextAlignment.Value = (int)item.TextAlignment;
        p.FontFamily.Value = SqlitePersistenceHelpers.ToDbValue(item.FontFamily);
        p.FontSize.Value = SqlitePersistenceHelpers.ToDbValue(item.FontSize);
        p.IsBold.Value = item.IsBold ? 1 : 0;
        p.IsItalic.Value = item.IsItalic ? 1 : 0;
        p.TextColor.Value = SqlitePersistenceHelpers.ToDbValue(item.TextColor);
        p.BackgroundColor.Value = SqlitePersistenceHelpers.ToDbValue(item.BackgroundColor);
        p.IsCollapsed.Value = item.IsCollapsed ? 1 : 0;
        p.IsTask.Value = item.IsTask ? 1 : 0;
        p.IsTaskDone.Value = item.IsTaskDone ? 1 : 0;
        p.BorderColor.Value = SqlitePersistenceHelpers.ToDbValue(item.BorderColor);
        p.CodeLanguage.Value = SqlitePersistenceHelpers.ToDbValue(item.CodeLanguage);
        p.ShowCodeLineNumbers.Value = item.ShowCodeLineNumbers.HasValue ? (item.ShowCodeLineNumbers.Value ? 1 : 0) : DBNull.Value;
        p.BulletMarkerStyle.Value = SqlitePersistenceHelpers.ToDbValue(item.BulletMarkerStyle);
        p.CreatedAt.Value = SqlitePersistenceHelpers.FormatTimestamp(item.CreatedAt);
        p.UpdatedAt.Value = SqlitePersistenceHelpers.FormatTimestamp(item.UpdatedAt);
        p.Metadata.Value = SqlitePersistenceHelpers.ToDbValue(item.Metadata);
    }

    // Retired element types (LegacyElementMigration) are migrated as they are read,
    // so every consumer sees the replacement type and the next save persists it.
    private static CanvasItem ReadItem(SqliteDataReader reader) =>
        LegacyElementMigration.Migrate(ReadStoredItem(reader));

    private static CanvasItem ReadStoredItem(SqliteDataReader reader) =>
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
            createdAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(32)),
            updatedAt: SqlitePersistenceHelpers.ParseTimestamp(reader.GetString(33)),
            isMinimal: !reader.IsDBNull(17) && reader.GetInt32(17) != 0,
            textAlignment: reader.IsDBNull(18) ? ItemTextAlignment.Left : (ItemTextAlignment)reader.GetInt32(18),
            fontFamily: SqlitePersistenceHelpers.ReadNullableString(reader, 19),
            fontSize: reader.IsDBNull(20) ? null : reader.GetDouble(20),
            isBold: !reader.IsDBNull(21) && reader.GetInt32(21) != 0,
            isItalic: !reader.IsDBNull(22) && reader.GetInt32(22) != 0,
            textColor: SqlitePersistenceHelpers.ReadNullableString(reader, 23),
            backgroundColor: SqlitePersistenceHelpers.ReadNullableString(reader, 24),
            isCollapsed: !reader.IsDBNull(25) && reader.GetInt32(25) != 0,
            isTask: !reader.IsDBNull(26) && reader.GetInt32(26) != 0,
            isTaskDone: !reader.IsDBNull(27) && reader.GetInt32(27) != 0,
            borderColor: SqlitePersistenceHelpers.ReadNullableString(reader, 28),
            codeLanguage: SqlitePersistenceHelpers.ReadNullableString(reader, 29),
            showCodeLineNumbers: reader.IsDBNull(30) ? null : reader.GetInt32(30) != 0,
            bulletMarkerStyle: SqlitePersistenceHelpers.ReadNullableString(reader, 31),
            metadata: SqlitePersistenceHelpers.ReadNullableString(reader, 34));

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
        SqliteParameter TextAlignment,
        SqliteParameter FontFamily,
        SqliteParameter FontSize,
        SqliteParameter IsBold,
        SqliteParameter IsItalic,
        SqliteParameter TextColor,
        SqliteParameter BackgroundColor,
        SqliteParameter IsCollapsed,
        SqliteParameter IsTask,
        SqliteParameter IsTaskDone,
        SqliteParameter BorderColor,
        SqliteParameter CodeLanguage,
        SqliteParameter ShowCodeLineNumbers,
        SqliteParameter BulletMarkerStyle,
        SqliteParameter CreatedAt,
        SqliteParameter UpdatedAt,
        SqliteParameter Metadata);
}
