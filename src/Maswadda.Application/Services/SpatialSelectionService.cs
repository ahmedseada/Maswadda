using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Services;

/// <summary>Handles marquee multi-selection, batch movement, resizing, z-ordering, and batch deletion.</summary>
public sealed class SpatialSelectionService
{
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly IVaultStorageService _vault;
    private readonly IDateTimeProvider _clock;
    private readonly IOperationTracker? _tracker;

    public SpatialSelectionService(
        ICanvasItemRepository items,
        IConnectionRepository connections,
        IVaultStorageService vault,
        IDateTimeProvider clock,
        IOperationTracker? tracker = null)
    {
        _items = items;
        _connections = connections;
        _vault = vault;
        _clock = clock;
        _tracker = tracker;
    }

    /// <summary>Returns all items whose spatial bounds intersect the marquee rectangle.</summary>
    public IReadOnlyList<CanvasItem> FindItemsInMarquee(IEnumerable<CanvasItem> boardItems, CanvasRect marquee) =>
        boardItems.Where(item => item.Bounds.Intersects(marquee)).ToList();

    /// <summary>Atomically saves updated positions for one or more dragged items.</summary>
    public async Task SaveMovedItemsAsync(IReadOnlyList<CanvasItem> movedItems, CancellationToken ct = default)
    {
        if (movedItems.Count == 0)
        {
            return;
        }

        using IOperationHandle? op = _tracker?.Begin(
            movedItems.Count == 1 ? "Saving item position" : $"Saving {movedItems.Count} positions");
        try
        {
            CanvasItem[] states = [.. movedItems.Select(CanvasItemCopy.Clone)]; // the cards go on changing while this waits
            await CardWrites.OneByOneAsync(_items, () => _items.SaveBatchAsync(states, ct), ct);
            op?.Complete();
        }
        catch (Exception ex)
        {
            op?.Fail("Failed to save item positions", ex);
            throw;
        }
    }

    /// <summary>Translates all provided items by the same delta and persists atomically.</summary>
    public async Task MoveByDeltaAsync(IReadOnlyList<CanvasItem> items, double dx, double dy, CancellationToken ct = default)
    {
        if (items.Count == 0)
        {
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        foreach (CanvasItem item in items)
        {
            item.MoveBy(dx, dy, now);
        }

        await _items.SaveBatchAsync(items, ct);
    }

    public async Task ResizeItemAsync(CanvasItem item, double width, double height, CancellationToken ct = default)
    {
        item.Resize(width, height, _clock.UtcNow);
        await _items.SaveAsync(item, ct);
    }

    public async Task BringToFrontAsync(CanvasItem target, IReadOnlyList<CanvasItem> allBoardItems, CancellationToken ct = default)
    {
        int maxZ = allBoardItems.Count == 0 ? 0 : allBoardItems.Max(i => i.ZIndex);
        if (target.ZIndex <= maxZ)
        {
            target.SetZIndex(maxZ + 1, _clock.UtcNow);
            await _items.SaveAsync(target, ct);
        }
    }

    public async Task SendToBackAsync(CanvasItem target, IReadOnlyList<CanvasItem> allBoardItems, CancellationToken ct = default)
    {
        int minZ = allBoardItems.Count == 0 ? 0 : allBoardItems.Min(i => i.ZIndex);
        if (target.ZIndex >= minZ)
        {
            target.SetZIndex(minZ - 1, _clock.UtcNow);
            await _items.SaveAsync(target, ct);
        }
    }

    public async Task DeleteItemsAsync(IReadOnlyList<CanvasItem> itemsToDelete, CancellationToken ct = default)
    {
        if (itemsToDelete.Count == 0)
        {
            return;
        }

        using IOperationHandle? op = _tracker?.Begin(
            $"Deleting {itemsToDelete.Count} item(s)",
            "Removing links and database records...",
            0);
        try
        {
            List<Guid> ids = itemsToDelete.Select(i => i.Id).ToList();
            await _connections.DeleteForItemsAsync(ids, ct);
            op?.Report(40, "Removing items from board...");
            await _items.DeleteBatchAsync(ids, ct);

            List<string> managedPaths = itemsToDelete
                .Where(item => item.StorageMode == StorageMode.VaultManaged && !string.IsNullOrWhiteSpace(item.FilePath))
                .Select(item => item.FilePath!)
                .ToList();

            if (managedPaths.Count > 0)
            {
                op?.Report(70, $"Cleaning {managedPaths.Count} vault file(s)...");
                await Parallel.ForEachAsync(
                    managedPaths,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
                        CancellationToken = ct
                    },
                    async (path, token) => await _vault.DeleteManagedFileAsync(path, token));
            }

            op?.Complete($"Deleted {itemsToDelete.Count} item(s)");
        }
        catch (Exception ex)
        {
            op?.Fail("Delete failed", ex);
            throw;
        }
    }
}
