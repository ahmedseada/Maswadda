using Maswadda.Application.Models;
using Maswadda.Domain.Entities;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Ports;

/// <summary>Persistence port for scratchpad boards and grouping folders.</summary>
public interface IBoardRepository
{
    Task<IReadOnlyList<Board>> GetAllAsync(CancellationToken ct = default);
    Task<Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default);
    Task SaveAsync(Board board, CancellationToken ct = default);
    Task DeleteAsync(Guid boardId, CancellationToken ct = default);

    Task<IReadOnlyList<BoardFolder>> GetFoldersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<BoardFolder>>([]);

    Task SaveFolderAsync(BoardFolder folder, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>Per-pad last edit time (the pad or any card on it) and open / done task counts.</summary>
    async Task<IReadOnlyList<PadActivity>> GetPadActivityAsync(CancellationToken ct = default) =>
        (await GetAllAsync(ct).ConfigureAwait(false)).Select(b => new PadActivity(b.Id, b.UpdatedAt, 0, 0)).ToList();

    // Column-scoped edits. Each one changes ONLY its own column(s) plus updated_at, so an edit can never write back
    // a stale copy of other fields (the old "renamed pad reverts" bug). The defaults reload, mutate and save, which is
    // enough for in-memory fakes; the SQLite repository overrides them with targeted UPDATE statements.

    Task RenameAsync(Guid boardId, string title, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.Rename(title, updatedAt), ct);

    Task SetFolderAsync(Guid boardId, Guid? folderId, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.MoveToFolder(folderId, updatedAt), ct);

    Task SetPinnedAsync(Guid boardId, bool isPinned, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetPinned(isPinned, updatedAt), ct);

    async Task SetSortOrdersAsync(IReadOnlyList<SortOrderAssignment> orders, DateTimeOffset updatedAt, CancellationToken ct = default)
    {
        foreach (SortOrderAssignment order in orders)
        {
            await MutateBoardAsync(order.Id, b => b.SetSortOrder(order.SortOrder, updatedAt), ct).ConfigureAwait(false);
        }
    }

    Task SetViewportAsync(Guid boardId, ViewportState viewport, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.UpdateViewport(viewport, updatedAt), ct);

    Task SetGridSnapAsync(Guid boardId, bool enabled, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetGridSnap(enabled, updatedAt), ct);

    Task SetShowCodeLineNumbersAsync(Guid boardId, bool enabled, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetShowCodeLineNumbers(enabled, updatedAt), ct);

    Task SetCanvasBackgroundAsync(Guid boardId, string? style, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetCanvasBackgroundStyle(style, updatedAt), ct);

    Task SetProjectFolderAsync(Guid boardId, string? folder, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetProjectFolder(folder, updatedAt), ct);

    Task SetAgentCommandAsync(Guid boardId, string? agent, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateBoardAsync(boardId, b => b.SetAgentCommand(agent, updatedAt), ct);

    Task RenameFolderAsync(Guid folderId, string name, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateFolderAsync(folderId, f => f.Rename(name, updatedAt), ct);

    Task SetFolderCollapsedAsync(Guid folderId, bool isCollapsed, DateTimeOffset updatedAt, CancellationToken ct = default) =>
        MutateFolderAsync(folderId, f => f.SetCollapsed(isCollapsed, updatedAt), ct);

    async Task SetFolderSortOrdersAsync(IReadOnlyList<SortOrderAssignment> orders, DateTimeOffset updatedAt, CancellationToken ct = default)
    {
        foreach (SortOrderAssignment order in orders)
        {
            await MutateFolderAsync(order.Id, f => f.SetSortOrder(order.SortOrder, updatedAt), ct).ConfigureAwait(false);
        }
    }

    private async Task MutateBoardAsync(Guid boardId, Action<Board> mutate, CancellationToken ct)
    {
        Board? board = await GetByIdAsync(boardId, ct).ConfigureAwait(false);
        if (board is null)
        {
            return;
        }

        mutate(board);
        await SaveAsync(board, ct).ConfigureAwait(false);
    }

    private async Task MutateFolderAsync(Guid folderId, Action<BoardFolder> mutate, CancellationToken ct)
    {
        BoardFolder? folder = (await GetFoldersAsync(ct).ConfigureAwait(false)).FirstOrDefault(f => f.Id == folderId);
        if (folder is null)
        {
            return;
        }

        mutate(folder);
        await SaveFolderAsync(folder, ct).ConfigureAwait(false);
    }
}

/// <summary>Persistence port for positioned items on boards.</summary>
public interface ICanvasItemRepository
{
    Task<IReadOnlyList<CanvasItem>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default);
    Task<CanvasItem?> GetByIdAsync(Guid itemId, CancellationToken ct = default);
    Task SaveAsync(CanvasItem item, CancellationToken ct = default);
    Task SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct = default);
    Task DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default);
    Task<IReadOnlyList<SearchMatch>> SearchAsync(string query, Guid? boardId = null, CancellationToken ct = default);
}

/// <summary>Persistence port for mind-map connectors between items.</summary>
public interface IConnectionRepository
{
    Task<IReadOnlyList<CanvasConnection>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default);
    Task<CanvasConnection?> GetByIdAsync(Guid connectionId, CancellationToken ct = default);
    Task SaveAsync(CanvasConnection connection, CancellationToken ct = default);
    Task DeleteAsync(Guid connectionId, CancellationToken ct = default);
    Task DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default);
}
