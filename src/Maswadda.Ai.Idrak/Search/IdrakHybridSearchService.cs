using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Models;
using Idrak.Text.Retrieval;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>
/// L3.08 hybrid search across every pad (<see cref="IHybridSearchPort"/>, and the older per-board
/// <see cref="ISemanticSearchPort"/>): BM25 keywords plus the tier's multilingual sentence embedder (e.g.
/// paraphrase-multilingual-MiniLM-L12-v2, Arabic and English) merged with reciprocal rank fusion on Idrak's
/// <see cref="RetrievalIndex"/>. The index loads every card once, then follows saves and deletes through
/// <see cref="SearchIndexChangeFeed"/>. The passages and their vectors are kept in <see cref="SearchIndexLocation"/>'s file,
/// which follows every change shortly after it. Without an embedder (none installed, AI or "search by meaning" off) it searches by
/// keywords only and the result's notice says why and how to fix it.
/// </summary>
public sealed class IdrakHybridSearchService : IdrakAiServiceBase, IHybridSearchPort, ISemanticSearchPort, IDisposable
{
    private readonly IBoardRepository _boards;
    private readonly ICanvasItemRepository _items;
    private readonly SearchIndexChangeFeed _feed;
    private readonly ICardPlainTextPort? _elementText;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

    private readonly SearchIndexFile? _file;
    private readonly HybridSearchIndex _index;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, CanvasItem> _pendingSaves = [];
    private readonly HashSet<Guid> _pendingDeletes = [];
    private Task? _loading;
    private bool _paused;
    private bool _saveWaiting;
    private bool _disposed;
    private HybridSearchStatus _status = new(0, HybridSearchMode.KeywordOnly, null, null, false);

    public IdrakHybridSearchService(
        IdrakAiContext ai,
        IBoardRepository boards,
        ICanvasItemRepository items,
        SearchIndexChangeFeed feed,
        ICardPlainTextPort? elementText = null,
        SearchIndexLocation? location = null)
        : base(ai)
    {
        _file = location is null ? null : new SearchIndexFile(location.FilePath, Logger);
        _index = new HybridSearchIndex(_file);
        _elementText = elementText;
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _feed.ItemsSaved += OnItemsSaved;
        _feed.ItemsDeleted += OnItemsDeleted;
    }

    public event Action<HybridSearchStatus>? StatusChanged;

    public HybridSearchStatus Status => _status;

    /// <summary>Whether card changes wait instead of reaching the index (paused by the user, or the setting is off).</summary>
    public bool IndexingPaused => _paused || !Settings.EnableSearchIndexUpdates;

    /// <inheritdoc />
    public void PauseIndexing()
    {
        _paused = true;
        SetStatus(_status with { IsPaused = true, PendingChanges = PendingCount() });
    }

    /// <inheritdoc />
    public void ResumeIndexing()
    {
        _paused = false;
        _gate.Wait();
        try
        {
            ApplyPendingLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<HybridSearchResult> SearchAsync(string query, int top = 20, Guid? boardId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new HybridSearchResult([], HybridSearchMode.KeywordOnly, null);
        }

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        (IEmbedder? embedder, string? embedderId, string? modelName, string? notice) = ResolveEmbedder();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DropDeletedBoardsAsync(ct).ConfigureAwait(false);
            if (!IndexingPaused)
            {
                ApplyPendingLocked();
            }

            HybridSearchResult result;
            try
            {
                result = await _index.SearchAsync(query.Trim(), Math.Clamp(top, 1, 200), boardId, embedder, embedderId, notice, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (embedder is not null && ex is not OperationCanceledException and not OutOfMemoryException)
            {
                Logger.LogWarning(ex, "Search by meaning failed; searching by keywords only.");
                result = await _index.SearchAsync(query.Trim(), Math.Clamp(top, 1, 200), boardId, null, null,
                    $"Search by meaning failed ({ex.Message}); showing keyword matches only.", ct).ConfigureAwait(false);
                modelName = null;
            }

            SaveSoonLocked();
            SetStatus(new HybridSearchStatus(_index.Count, result.Mode, modelName, result.Notice, false)
            {
                IsPaused = IndexingPaused,
                PendingChanges = PendingCount()
            });
            return IndexingPaused && PendingCount() > 0
                ? result with { Notice = $"Search index updates are paused ({PendingCount()} card change(s) waiting). " + result.Notice }
                : result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task RebuildAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _loading = null;
        }
        finally
        {
            _gate.Release();
        }

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task IndexBoardAsync(Guid boardId, CancellationToken ct = default)
    {
        if (boardId == Guid.Empty)
        {
            return;
        }

        IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _index.RemoveBoard(boardId);
            foreach (CanvasItem item in items)
            {
                _index.Upsert(ToDocument(item));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(Guid boardId, string query, int topK = 10, CancellationToken ct = default)
    {
        HybridSearchResult result = await SearchAsync(query, topK, boardId == Guid.Empty ? null : boardId, ct).ConfigureAwait(false);
        return [.. result.Hits.Select(h => h.ItemId)];
    }

    private SearchDocument ToDocument(CanvasItem item) =>
        new(item.Id, item.BoardId, item.ItemType, item.Title ?? string.Empty, SearchableText.For(item, _elementText));

    // The embedder when search by meaning can run here, else null and the readiness message as the notice.
    private (IEmbedder? Embedder, string? Id, string? ModelName, string? Notice) ResolveEmbedder()
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.HybridSearch);
        if (readiness.State != AiReadinessState.Ready || Ai.Readiness.ResolveModel(AiFeatureId.HybridSearch) is not { } model)
        {
            return (null, null, null, readiness.Message);
        }

        return (new LeasingEmbedder(Ai.Host, model.Path), EmbedderId(model.Path), model.Name, null);
    }

    // The model's folder and its newest file: replacing the weights in place makes it another model for the saved vectors.
    private static string EmbedderId(string path)
    {
        IEnumerable<FileInfo> files = Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles() : [new FileInfo(path)];
        return $"{path}|{files.Max(f => (DateTime?)f.LastWriteTimeUtc)?.Ticks}";
    }

    // Saves the index file a moment from now, once for a run of changes. Caller holds _gate.
    private void SaveSoonLocked()
    {
        if (_file is not null && !_saveWaiting)
        {
            _saveWaiting = true;
            _ = SaveLaterAsync();
        }
    }

    private async Task SaveLaterAsync()
    {
        try
        {
            await Task.Delay(SaveDelay, _stop.Token).ConfigureAwait(false);
            if (_loading is not null || _file!.Exists)
            {
                // Only the full set of cards tells which saved passages are still wanted.
                await EnsureLoadedAsync(_stop.Token).ConfigureAwait(false);
            }

            await _gate.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                _saveWaiting = false;
                SaveLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Closing: Dispose saves.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _saveWaiting = false;
            Logger.LogWarning(ex, "The search index could not be saved.");
        }
    }

    // Until every card is loaded the index would look as if the others were deleted. Caller holds _gate.
    private void SaveLocked()
    {
        if (_loading is { IsCompletedSuccessfully: true })
        {
            _index.Save();
        }
    }

    private Task EnsureLoadedAsync(CancellationToken ct)
    {
        Task? loading = _loading;
        if (loading is { IsFaulted: false, IsCanceled: false })
        {
            return loading;
        }

        loading = LoadAllAsync(ct);
        _loading = loading;
        return loading;
    }

    private async Task LoadAllAsync(CancellationToken ct)
    {
        SetStatus(_status with { IsBuilding = true });
        IReadOnlyList<Board> boards = await _boards.GetAllAsync(ct).ConfigureAwait(false);
        var documents = new List<SearchDocument>();
        foreach (Board board in boards)
        {
            IReadOnlyList<CanvasItem> items = await _items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false);
            documents.AddRange(items.Select(ToDocument));
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (SearchDocument document in documents)
            {
                _index.Upsert(document);
            }
        }
        finally
        {
            _gate.Release();
        }

        SetStatus(_status with { IndexedCards = _index.Count, IsBuilding = false });
    }

    private async Task DropDeletedBoardsAsync(CancellationToken ct)
    {
        IReadOnlyCollection<Guid> indexed = _index.Boards;
        if (indexed.Count == 0)
        {
            return;
        }

        HashSet<Guid> live = [.. (await _boards.GetAllAsync(ct).ConfigureAwait(false)).Select(b => b.Id)];
        foreach (Guid board in indexed.Where(b => !live.Contains(b)))
        {
            _index.RemoveBoard(board);
        }
    }

    private void OnItemsSaved(IReadOnlyList<CanvasItem> items)
    {
        _gate.Wait();
        try
        {
            foreach (CanvasItem item in items)
            {
                _pendingDeletes.Remove(item.Id);
                _pendingSaves[item.Id] = item;
            }

            if (!IndexingPaused)
            {
                ApplyPendingLocked();
            }
            else
            {
                SetStatus(_status with { IsPaused = true, PendingChanges = PendingCount() });
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnItemsDeleted(IReadOnlyList<Guid> ids)
    {
        _gate.Wait();
        try
        {
            foreach (Guid id in ids)
            {
                _pendingSaves.Remove(id);
                _pendingDeletes.Add(id);
            }

            if (!IndexingPaused)
            {
                ApplyPendingLocked();
            }
            else
            {
                SetStatus(_status with { IsPaused = true, PendingChanges = PendingCount() });
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Applies waiting card changes (in-memory only: embeddings are computed at the next search). Caller holds _gate.
    private void ApplyPendingLocked()
    {
        if (PendingCount() == 0)
        {
            if (_status.IsPaused)
            {
                SetStatus(_status with { IsPaused = IndexingPaused, PendingChanges = 0 });
            }

            return;
        }

        SetStatus(_status with { IsBuilding = true });
        foreach (CanvasItem item in _pendingSaves.Values)
        {
            _index.Upsert(ToDocument(item));
        }

        foreach (Guid id in _pendingDeletes)
        {
            _index.Remove(id);
        }

        _pendingSaves.Clear();
        _pendingDeletes.Clear();
        SaveSoonLocked();
        SetStatus(_status with { IndexedCards = _index.Count, IsBuilding = false, IsPaused = IndexingPaused, PendingChanges = 0 });
    }

    private int PendingCount() => _pendingSaves.Count + _pendingDeletes.Count;

    private void SetStatus(HybridSearchStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        // The container disposes this once per port it is registered under.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _feed.ItemsSaved -= OnItemsSaved;
        _feed.ItemsDeleted -= OnItemsDeleted;
        _stop.Cancel();
        if (_saveWaiting && _gate.Wait(SaveDelay))
        {
            SaveLocked();
            _gate.Release();
        }

        _stop.Dispose();
        _gate.Dispose();
    }
}
