using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services;

/// <summary>Application service for creating, loading, and searching scratchpad boards.</summary>
public sealed class BoardWorkspaceService
{
    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly IVaultStorageService _vault;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<BoardWorkspaceService> _logger;
    private readonly IOperationTracker? _tracker;
    private readonly ISettingsService? _settings;

    public BoardWorkspaceService(
        IBoardRepository boards,
        ICanvasItemRepository items,
        IConnectionRepository connections,
        IVaultStorageService vault,
        IDateTimeProvider clock,
        ILogger<BoardWorkspaceService> logger,
        IOperationTracker? tracker = null,
        ISettingsService? settings = null)
    {
        _boards = boards;
        _items = items;
        _connections = connections;
        _vault = vault;
        _clock = clock;
        _logger = logger;
        _tracker = tracker;
        _settings = settings;
    }

    public Task<IReadOnlyList<Board>> GetBoardsAsync(CancellationToken ct = default) =>
        _boards.GetAllAsync(ct);

    public async Task<Board> EnsureDefaultBoardAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Board> existing = await _boards.GetAllAsync(ct);
        if (existing.Count > 0)
        {
            return existing[0];
        }

        return await CreateBoardAsync("مسودة جديدة", "Primary spatial scratchpad", ct);
    }

    public async Task<Board> CreateBoardAsync(string title, string? description = null, CancellationToken ct = default)
    {
        // New pads take the "new pad" defaults from Settings (background preset and grid snap).
        AppSettings? defaults = _settings?.Current;
        Board board = Board.Create(title, description, _clock.UtcNow, canvasBackgroundStyle: defaults?.DefaultCanvasBackground);
        if (defaults?.DefaultGridSnap == true)
        {
            board.SetGridSnap(true, _clock.UtcNow);
        }

        await _boards.SaveAsync(board, ct);
        _logger.LogInformation("Created board {BoardId} ({Title})", board.Id, board.Title);
        return board;
    }

    public async Task<BoardSnapshot?> LoadBoardAsync(Guid boardId, CancellationToken ct = default)
    {
        using IOperationHandle? op = _tracker?.Begin("Loading board", "Fetching items and connections...");
        try
        {
            Board? board = await _boards.GetByIdAsync(boardId, ct);
            if (board is null)
            {
                op?.Complete("Board not found");
                return null;
            }

            Task<IReadOnlyList<CanvasItem>> itemsTask = _items.GetByBoardIdAsync(boardId, ct);
            Task<IReadOnlyList<CanvasConnection>> connectionsTask = _connections.GetByBoardIdAsync(boardId, ct);
            await Task.WhenAll(itemsTask, connectionsTask);

            IReadOnlyList<CanvasItem> items = itemsTask.Result;
            IReadOnlyList<CanvasConnection> connections = connectionsTask.Result;
            _logger.LogDebug("Loaded board {BoardId} with {ItemCount} items and {ConnectionCount} links",
                boardId, items.Count, connections.Count);
            op?.Complete($"Loaded {items.Count} item(s)");
            return new BoardSnapshot(board, items, connections);
        }
        catch (Exception ex)
        {
            op?.Fail("Failed to load board", ex);
            throw;
        }
    }

    public async Task RenameBoardAsync(Guid boardId, string newTitle, CancellationToken ct = default)
    {
        Board board = await _boards.GetByIdAsync(boardId, ct)
            ?? throw new KeyNotFoundException($"Board '{boardId}' was not found.");
        board.Rename(newTitle, _clock.UtcNow);
        await _boards.SaveAsync(board, ct);
        _logger.LogInformation("Renamed board {BoardId} to {Title}", boardId, board.Title);
    }

    public async Task SaveViewportAsync(Guid boardId, ViewportState viewport, CancellationToken ct = default)
    {
        Board? board = await _boards.GetByIdAsync(boardId, ct);
        if (board is null)
        {
            return;
        }

        board.UpdateViewport(viewport, _clock.UtcNow);
        await _boards.SaveAsync(board, ct);
    }

    public async Task SetGridSnapAsync(Guid boardId, bool enabled, CancellationToken ct = default)
    {
        Board? board = await _boards.GetByIdAsync(boardId, ct);
        if (board is null)
        {
            return;
        }

        board.SetGridSnap(enabled, _clock.UtcNow);
        await _boards.SaveAsync(board, ct);
    }

    /// <summary>Saves only the pad's background preset (reload, change one field, save) so other columns are never overwritten with stale values.</summary>
    public async Task SetCanvasBackgroundStyleAsync(Guid boardId, string? style, CancellationToken ct = default)
    {
        Board? board = await _boards.GetByIdAsync(boardId, ct);
        if (board is null)
        {
            return;
        }

        board.SetCanvasBackgroundStyle(style, _clock.UtcNow);
        await _boards.SaveAsync(board, ct);
    }

    public Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        _boards.GetFoldersAsync(ct);

    public async Task<BoardFolder> CreateFolderAsync(string name, int sortOrder = 0, CancellationToken ct = default)
    {
        BoardFolder folder = BoardFolder.Create(name, sortOrder, _clock.UtcNow);
        await _boards.SaveFolderAsync(folder, ct);
        _logger.LogInformation("Created board folder {FolderId} ({Name})", folder.Id, folder.Name);
        return folder;
    }

    public Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default) =>
        _boards.SaveFolderAsync(folder, ct);

    public Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default) =>
        _boards.DeleteFolderAsync(folderId, ct);

    public Task SaveBoardAsync(Board board, CancellationToken ct = default) =>
        _boards.SaveAsync(board, ct);

    public async Task DeleteBoardAsync(Guid boardId, CancellationToken ct = default)
    {
        using IOperationHandle? op = _tracker?.Begin("Deleting board", "Removing board and local vault...");
        try
        {
            await _boards.DeleteAsync(boardId, ct);
            await _vault.DeleteBoardVaultAsync(boardId, ct);
            _logger.LogInformation("Deleted board {BoardId} and its vault directory", boardId);
            op?.Complete("Board deleted");
        }
        catch (Exception ex)
        {
            op?.Fail("Failed to delete board", ex);
            throw;
        }
    }

    public Task<IReadOnlyList<SearchMatch>> SearchAsync(string query, Guid? boardId = null, CancellationToken ct = default) =>
        _items.SearchAsync(query, boardId, ct);
}
