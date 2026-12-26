using Maswadda.Application.CardGraph;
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
            await CardWrites.OneByOneAsync(_items, () => Task.CompletedTask, ct); // after the changes of its cards that are still being written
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

    public Task<Board?> GetBoardAsync(Guid boardId, CancellationToken ct = default) =>
        _boards.GetByIdAsync(boardId, ct);

    /// <summary>Each pad's last edit time and open / done task counts, for sidebar badges, sorting and the tasks summary.</summary>
    public Task<IReadOnlyList<PadActivity>> GetPadActivityAsync(CancellationToken ct = default) =>
        _boards.GetPadActivityAsync(ct);

    // ---- Pad edits: every one is column-scoped, so it can never write back a stale copy of other fields. ----

    public async Task RenameBoardAsync(Guid boardId, string newTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            throw new ArgumentException("Pad title cannot be empty.", nameof(newTitle));
        }

        _ = await _boards.GetByIdAsync(boardId, ct)
            ?? throw new KeyNotFoundException($"Board '{boardId}' was not found.");
        string title = newTitle.Trim();
        await _boards.RenameAsync(boardId, title, _clock.UtcNow, ct);
        _logger.LogInformation("Renamed board {BoardId} to {Title}", boardId, title);
    }

    public Task SaveViewportAsync(Guid boardId, ViewportState viewport, CancellationToken ct = default) =>
        _boards.SetViewportAsync(boardId, ViewportState.Create(viewport.PanX, viewport.PanY, viewport.Zoom), _clock.UtcNow, ct);

    public Task SetGridSnapAsync(Guid boardId, bool enabled, CancellationToken ct = default) =>
        _boards.SetGridSnapAsync(boardId, enabled, _clock.UtcNow, ct);

    public Task SetShowCodeLineNumbersAsync(Guid boardId, bool enabled, CancellationToken ct = default) =>
        _boards.SetShowCodeLineNumbersAsync(boardId, enabled, _clock.UtcNow, ct);

    public Task SetCanvasBackgroundAsync(Guid boardId, string? style, CancellationToken ct = default) =>
        _boards.SetCanvasBackgroundAsync(boardId, string.IsNullOrWhiteSpace(style) ? null : style.Trim(), _clock.UtcNow, ct);

    /// <summary>Links a pad to a project folder on this computer, or unlinks it with null. The folder itself is not touched.</summary>
    public Task SetProjectFolderAsync(Guid boardId, string? folder, CancellationToken ct = default) =>
        _boards.SetProjectFolderAsync(boardId, folder, _clock.UtcNow, ct);

    public Task SetAgentCommandAsync(Guid boardId, string? agent, CancellationToken ct = default) =>
        _boards.SetAgentCommandAsync(boardId, agent, _clock.UtcNow, ct);

    public Task SetBoardPinnedAsync(Guid boardId, bool isPinned, CancellationToken ct = default) =>
        _boards.SetPinnedAsync(boardId, isPinned, _clock.UtcNow, ct);

    /// <summary>Puts a pad in a folder (or ungroups it with null). Its sidebar position is kept.</summary>
    public Task MoveBoardToFolderAsync(Guid boardId, Guid? folderId, CancellationToken ct = default) =>
        _boards.SetFolderAsync(boardId, folderId == Guid.Empty ? null : folderId, _clock.UtcNow, ct);

    /// <summary>Creates a pad at the top of its section (Ungrouped, or <paramref name="folderId"/>).</summary>
    public async Task<Board> CreatePadAsync(string title, Guid? folderId = null, CancellationToken ct = default)
    {
        IReadOnlyList<Board> existing = await _boards.GetAllAsync(ct);
        int top = existing.Count == 0 ? 0 : existing.Min(b => b.SortOrder) - 1;
        Board board = Board.Create(title, null, _clock.UtcNow, folderId: folderId, sortOrder: top);
        await _boards.SaveAsync(board, ct);
        _logger.LogInformation("Created pad {BoardId} ({Title})", board.Id, board.Title);
        return board;
    }

    /// <summary>
    /// Drag-and-drop core: moves a pad into <paramref name="target"/> (pin it, put it in a folder, or ungroup it) and
    /// places it before or after <paramref name="anchorBoardId"/>, or at the end of the section when there is no anchor.
    /// Only the folder, pinned and sort-order columns change.
    /// </summary>
    public async Task<bool> MovePadAsync(Guid boardId, PadSectionRef target, Guid? anchorBoardId = null, bool placeAfter = false, CancellationToken ct = default)
    {
        List<Board> boards = (await _boards.GetAllAsync(ct)).ToList();
        Board? pad = boards.Find(b => b.Id == boardId);
        HashSet<Guid> folderIds = await GetFolderIdsAsync(ct);
        if (pad is null || (target.Kind == PadSectionKind.Folder && (target.FolderId is not { } fid || !folderIds.Contains(fid))))
        {
            return false;
        }

        DateTimeOffset now = _clock.UtcNow;
        switch (target.Kind)
        {
            case PadSectionKind.Pinned when !pad.IsPinned:
                await _boards.SetPinnedAsync(pad.Id, true, now, ct);
                pad.SetPinned(true, now);
                break;
            case PadSectionKind.Folder when pad.FolderId != target.FolderId:
            case PadSectionKind.Ungrouped when pad.FolderId is not null:
                await _boards.SetFolderAsync(pad.Id, target.FolderId, now, ct);
                pad.MoveToFolder(target.FolderId, now);
                break;
        }

        IReadOnlyList<Guid> section = PadIdsInSection(boards, target, folderIds);
        await ApplySectionOrderAsync(boards, PadOrdering.PlaceNextTo(section, pad.Id, anchorBoardId, placeAfter), ct);
        return true;
    }

    /// <summary>↑/↓ reorder inside ONE visible section. Returns false when the pad is already at that edge.</summary>
    public async Task<bool> MovePadWithinSectionAsync(Guid boardId, PadSectionRef section, int delta, CancellationToken ct = default)
    {
        List<Board> boards = (await _boards.GetAllAsync(ct)).ToList();
        IReadOnlyList<Guid>? desired = PadOrdering.MoveBy(PadIdsInSection(boards, section, await GetFolderIdsAsync(ct)), boardId, delta);
        if (desired is null)
        {
            return false;
        }

        await ApplySectionOrderAsync(boards, desired, ct);
        return true;
    }

    // ---- Folders ----

    public Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        _boards.GetFoldersAsync(ct);

    /// <summary>Creates a folder; with no <paramref name="sortOrder"/> it goes after the existing folders.</summary>
    public async Task<BoardFolder> CreateFolderAsync(string name, int? sortOrder = null, CancellationToken ct = default)
    {
        int order = sortOrder ?? ((await _boards.GetFoldersAsync(ct)).Select(f => f.SortOrder).DefaultIfEmpty(-1).Max() + 1);
        BoardFolder folder = BoardFolder.Create(name, order, _clock.UtcNow);
        await _boards.SaveFolderAsync(folder, ct);
        _logger.LogInformation("Created board folder {FolderId} ({Name})", folder.Id, folder.Name);
        return folder;
    }

    public Task RenameFolderAsync(Guid folderId, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Folder name cannot be empty.", nameof(name));
        }

        return _boards.RenameFolderAsync(folderId, name.Trim(), _clock.UtcNow, ct);
    }

    public Task SetFolderCollapsedAsync(Guid folderId, bool isCollapsed, CancellationToken ct = default) =>
        _boards.SetFolderCollapsedAsync(folderId, isCollapsed, _clock.UtcNow, ct);

    /// <summary>Deletes a folder. Its pads are kept and become ungrouped.</summary>
    public Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default) =>
        _boards.DeleteFolderAsync(folderId, ct);

    /// <summary>Drag-and-drop core for folders: places a folder before or after another one.</summary>
    public Task<bool> MoveFolderAsync(Guid folderId, Guid anchorFolderId, bool placeAfter, CancellationToken ct = default) =>
        ReorderFoldersAsync(order => PadOrdering.PlaceNextTo(order, folderId, anchorFolderId, placeAfter), ct);

    /// <summary>↑/↓ reorder of folders.</summary>
    public Task<bool> MoveFolderByAsync(Guid folderId, int delta, CancellationToken ct = default) =>
        ReorderFoldersAsync(order => PadOrdering.MoveBy(order, folderId, delta), ct);

    /// <summary>Full-row upsert, meant for inserting new folders. Use the targeted methods above for edits.</summary>
    public Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default) =>
        _boards.SaveFolderAsync(folder, ct);

    /// <summary>
    /// Full-row upsert, meant for inserting new pads. Never use it to edit an existing pad: a cached copy would
    /// overwrite fields changed elsewhere. Use the targeted Set*/Move*/Rename* methods instead.
    /// </summary>
    public Task SaveBoardAsync(Board board, CancellationToken ct = default) =>
        _boards.SaveAsync(board, ct);

    private async Task<HashSet<Guid>> GetFolderIdsAsync(CancellationToken ct) =>
        (await _boards.GetFoldersAsync(ct)).Select(f => f.Id).ToHashSet();

    private static IReadOnlyList<Guid> PadIdsInSection(IReadOnlyList<Board> boards, PadSectionRef section, IReadOnlySet<Guid> folderIds) =>
        PadOrdering.PadsInSection(boards, b => b, section, folderIds).Select(b => b.Id).ToList();

    private async Task ApplySectionOrderAsync(IReadOnlyList<Board> boards, IReadOnlyList<Guid> desiredSectionOrder, CancellationToken ct)
    {
        IReadOnlyList<SortOrderAssignment> changes = PadOrdering.ReorderSection(boards, desiredSectionOrder);
        if (changes.Count > 0)
        {
            await _boards.SetSortOrdersAsync(changes, _clock.UtcNow, ct);
        }
    }

    private async Task<bool> ReorderFoldersAsync(Func<IReadOnlyList<Guid>, IReadOnlyList<Guid>?> reorder, CancellationToken ct)
    {
        IReadOnlyList<BoardFolder> folders = PadOrdering.SortFolders(await _boards.GetFoldersAsync(ct), f => f);
        IReadOnlyList<Guid>? desired = reorder(folders.Select(f => f.Id).ToList());
        if (desired is null)
        {
            return false;
        }

        IReadOnlyList<SortOrderAssignment> changes = PadOrdering.Densify(desired, folders.ToDictionary(f => f.Id, f => f.SortOrder));
        if (changes.Count > 0)
        {
            await _boards.SetFolderSortOrdersAsync(changes, _clock.UtcNow, ct);
        }

        return true;
    }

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
