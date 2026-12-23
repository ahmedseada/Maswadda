using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>Card changes as they are persisted, for indexes that follow them (hybrid search).</summary>
public sealed class SearchIndexChangeFeed
{
    public event Action<IReadOnlyList<CanvasItem>>? ItemsSaved;

    public event Action<IReadOnlyList<Guid>>? ItemsDeleted;

    public void PublishSaved(IReadOnlyList<CanvasItem> items) => ItemsSaved?.Invoke(items);

    public void PublishDeleted(IReadOnlyList<Guid> itemIds) => ItemsDeleted?.Invoke(itemIds);
}

/// <summary>
/// The card repository with change notifications: every save and delete goes to the real repository first, then to the
/// <see cref="SearchIndexChangeFeed"/>, so the search index follows card creation, edits and deletion.
/// </summary>
// WAVE2-MERGE: a member added to ICanvasItemRepository on another branch must be forwarded here (a default interface
// member would otherwise run its default instead of the real repository's).
public sealed class IndexingCanvasItemRepository(ICanvasItemRepository inner, SearchIndexChangeFeed feed) : ICanvasItemRepository
{
    public Task<IReadOnlyList<CanvasItem>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default) => inner.GetByBoardIdAsync(boardId, ct);

    public Task<CanvasItem?> GetByIdAsync(Guid itemId, CancellationToken ct = default) => inner.GetByIdAsync(itemId, ct);

    public async Task SaveAsync(CanvasItem item, CancellationToken ct = default)
    {
        await inner.SaveAsync(item, ct).ConfigureAwait(false);
        Notify(() => feed.PublishSaved([item]));
    }

    public async Task SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct = default)
    {
        await inner.SaveBatchAsync(items, ct).ConfigureAwait(false);
        Notify(() => feed.PublishSaved(items));
    }

    public async Task DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        await inner.DeleteBatchAsync(itemIds, ct).ConfigureAwait(false);
        Notify(() => feed.PublishDeleted(itemIds));
    }

    public Task<IReadOnlyList<SearchMatch>> SearchAsync(string query, Guid? boardId = null, CancellationToken ct = default) => inner.SearchAsync(query, boardId, ct);

    // An index problem must never fail a save.
    private static void Notify(Action publish)
    {
        try
        {
            publish();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Search index notification failed: {ex.Message}");
        }
    }
}
