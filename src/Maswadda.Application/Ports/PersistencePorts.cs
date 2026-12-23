using Maswadda.Application.Models;
using Maswadda.Domain.Entities;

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
    Task SaveAsync(CanvasConnection connection, CancellationToken ct = default);
    Task DeleteAsync(Guid connectionId, CancellationToken ct = default);
    Task DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default);
}
