using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Models;
using Idrak.Text.Retrieval;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Search;

/// <summary>
/// L3.08 hybrid search across every pad (<see cref="IHybridSearchPort"/>, and the older per-board
/// <see cref="ISemanticSearchPort"/>): BM25 keywords plus the user's multilingual sentence embedder (e.g.
/// paraphrase-multilingual-MiniLM-L12-v2, Arabic and English) merged with reciprocal rank fusion on Idrak's
/// <see cref="RetrievalIndex"/>. The index loads every card once, then follows saves and deletes through
/// <see cref="SearchIndexChangeFeed"/>. The passages and their vectors are kept in <see cref="SearchIndexLocation"/>'s file,
/// which follows every change shortly after it. Without an embedder (none installed, AI or "search by meaning" off) it searches by
/// keywords only and the result's notice says why and how to fix it. The same passages and vectors answer
/// <see cref="IRelatedCardsPort"/>, which has no keyword fallback.
/// </summary>
public sealed class IdrakHybridSearchService : IdrakAiServiceBase, IHybridSearchPort, IRelatedCardsPort, ISemanticSearchPort, IDisposable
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
    private readonly Lock _pendingLock = new();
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
            ReleaseGate();
        }
    }

    /// <inheritdoc />
    public Task<HybridSearchResult> SearchAsync(string query, int top = 20, Guid? boardId = null, CancellationToken ct = default) =>
        SearchAsync(query, top, boardId, everyPassage: false, ct);

    /// <summary>The best passages of all pads for <paramref name="query"/>; a card can be listed for more than one.</summary>
    internal Task<HybridSearchResult> SearchPassagesAsync(string query, int top, CancellationToken ct) =>
        SearchAsync(query, top, null, everyPassage: true, ct);

    private async Task<HybridSearchResult> SearchAsync(string query, int top, Guid? boardId, bool everyPassage, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new HybridSearchResult([], HybridSearchMode.KeywordOnly, null);
        }

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        (IEmbedder? embedder, string? embedderId, string? modelName, string? notice) = ResolveEmbedder(AiFeatureId.HybridSearch);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DropDeletedBoardsAsync(ct).ConfigureAwait(false);
            if (IndexingPaused)
            {
                RemovePendingSecretsLocked();
            }
            else
            {
                ApplyPendingLocked();
            }

            HybridSearchResult result;
            try
            {
                result = await _index.SearchAsync(query.Trim(), Math.Clamp(top, 1, 200), boardId, embedder, embedderId, notice, ct, everyPassage).ConfigureAwait(false);
            }
            catch (Exception ex) when (embedder is not null && ex is InsufficientMemoryException or (not OperationCanceledException and not OutOfMemoryException))
            {
                Logger.LogWarning(ex, "Search by meaning failed; searching by keywords only.");
                result = await _index.SearchAsync(query.Trim(), Math.Clamp(top, 1, 200), boardId, null, null,
                    $"Search by meaning failed ({IdrakErrors.Reason(ex).TrimEnd('.')}); showing keyword matches only.", ct, everyPassage).ConfigureAwait(false);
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
            ReleaseGate();
        }
    }

    /// <inheritdoc />
    public Task<RelatedCardsResult> FindForCardAsync(Guid itemId, int top = 5, Guid? boardId = null, CancellationToken ct = default) =>
        CompareAsync(
            (embedder, id) => _index.RelatedAsync(itemId, top, boardId, embedder, id, ct),
            () => _index.Contains(itemId),
            (cards, state, message) => new RelatedCardsResult(cards, state, message),
            ct);

    /// <inheritdoc />
    public Task<RelatedCardsResult> FindForTextAsync(string text, int top = 5, Guid? boardId = null, CancellationToken ct = default) =>
        CompareAsync(
            (embedder, id) => _index.RelatedAsync(text, top, boardId, embedder, id, ct),
            () => !string.IsNullOrWhiteSpace(text),
            (cards, state, message) => new RelatedCardsResult(cards, state, message),
            ct);

    /// <inheritdoc />
    public Task<RelatedPairsResult> FindPairsAsync(Guid boardId, int top = 20, CancellationToken ct = default) =>
        CompareAsync(
            (embedder, id) => _index.RelatedPairsAsync(boardId, top, embedder, id, ct),
            () => _index.Boards.Contains(boardId),
            (pairs, state, message) => new RelatedPairsResult(pairs, state, message),
            ct);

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
            ReleaseGate();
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
            ReleaseGate();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> QuerySimilarItemsAsync(Guid boardId, string query, int topK = 10, CancellationToken ct = default)
    {
        HybridSearchResult result = await SearchAsync(query, topK, boardId == Guid.Empty ? null : boardId, ct).ConfigureAwait(false);
        return [.. result.Hits.Select(h => h.ItemId)];
    }

    // Runs one comparison over the kept vectors; there is no keyword fallback, so it says why when the embedder cannot run.
    private Task<TResult> CompareAsync<TItem, TResult>(
        Func<IEmbedder, string?, Task<IReadOnlyList<TItem>>> compare,
        Func<bool> hasText,
        Func<IReadOnlyList<TItem>, RelatedCardsState, string?, TResult> result,
        CancellationToken ct) => Task.Run(async () =>
    {
        (IEmbedder? embedder, string? embedderId, _, string? reason) = ResolveEmbedder(AiFeatureId.RelatedCards);
        if (embedder is null)
        {
            return result([], RelatedCardsState.Unavailable, reason);
        }

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DropDeletedBoardsAsync(ct).ConfigureAwait(false);
            if (IndexingPaused)
            {
                RemovePendingSecretsLocked();
            }
            else
            {
                ApplyPendingLocked();
            }

            if (!hasText())
            {
                return result([], RelatedCardsState.NothingToCompare, null);
            }

            IReadOnlyList<TItem> found = await compare(embedder, embedderId).ConfigureAwait(false);
            SaveSoonLocked();
            return result(found, RelatedCardsState.Compared, null);
        }
        catch (Exception ex) when (ex is InsufficientMemoryException or (not OperationCanceledException and not OutOfMemoryException))
        {
            Logger.LogWarning(ex, "Cards could not be compared by meaning.");
            return result([], RelatedCardsState.Unavailable, IdrakErrors.Failed("Related cards", ex));
        }
        finally
        {
            ReleaseGate();
        }
    }, ct);

    // Paused updates may wait, but a card that became Secret may not stay readable. Caller holds _gate.
    private void RemovePendingSecretsLocked()
    {
        List<Guid> secrets;
        lock (_pendingLock)
        {
            secrets = [.. _pendingSaves.Values.Where(i => i.ItemType == CanvasItemType.Secret).Select(i => i.Id)];
        }

        secrets.ForEach(id => _index.Remove(id));
    }

    private SearchDocument ToDocument(CanvasItem item) =>
        new(item.Id, item.BoardId, item.ItemType, item.Title ?? string.Empty, SearchableText.For(item, _elementText));

    // The embedder when search by meaning can run here, else null and the readiness message as the notice.
    private (IEmbedder? Embedder, string? Id, string? ModelName, string? Notice) ResolveEmbedder(AiFeatureId feature)
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(feature);
        if (readiness.State != AiReadinessState.Ready || Ai.Readiness.ResolveModel(feature) is not { } model)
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
                ReleaseGate();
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
        // Loading serves every caller, so the one that started it cannot cancel it for the others.
        Task? loading = _loading;
        if (loading is null or { IsFaulted: true } or { IsCanceled: true })
        {
            _loading = loading = LoadAllAsync(_stop.Token);
        }

        return loading.WaitAsync(ct);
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
            ReleaseGate();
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
        lock (_pendingLock)
        {
            foreach (CanvasItem item in items)
            {
                _pendingDeletes.Remove(item.Id);
                _pendingSaves[item.Id] = item;
            }
        }

        OnPendingChanged();
    }

    private void OnItemsDeleted(IReadOnlyList<Guid> ids)
    {
        lock (_pendingLock)
        {
            foreach (Guid id in ids)
            {
                _pendingSaves.Remove(id);
                _pendingDeletes.Add(id);
            }
        }

        OnPendingChanged();
    }

    private void OnPendingChanged()
    {
        if (IndexingPaused)
        {
            SetStatus(_status with { IsPaused = true, PendingChanges = PendingCount() });
        }
        else if (_gate.Wait(0))
        {
            try
            {
                ApplyPendingLocked();
            }
            finally
            {
                ReleaseGate();
            }
        }
    }

    // Card changes wait for a search that is still reading cards rather than hold up the save; they are applied when it ends.
    private void ReleaseGate()
    {
        _gate.Release();
        while (!_disposed && !IndexingPaused && PendingCount() > 0 && _gate.Wait(0))
        {
            try
            {
                ApplyPendingLocked();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    // Applies waiting card changes (in-memory only: embeddings are computed at the next search). Caller holds _gate.
    private void ApplyPendingLocked()
    {
        List<CanvasItem> saves;
        List<Guid> deletes;
        lock (_pendingLock)
        {
            (saves, deletes) = ([.. _pendingSaves.Values], [.. _pendingDeletes]);
            _pendingSaves.Clear();
            _pendingDeletes.Clear();
        }

        if (saves.Count + deletes.Count == 0)
        {
            if (_status.IsPaused)
            {
                SetStatus(_status with { IsPaused = IndexingPaused, PendingChanges = 0 });
            }

            return;
        }

        SetStatus(_status with { IsBuilding = true });
        foreach (CanvasItem item in saves)
        {
            _index.Upsert(ToDocument(item));
        }

        foreach (Guid id in deletes)
        {
            _index.Remove(id);
        }

        SaveSoonLocked();
        SetStatus(_status with { IndexedCards = _index.Count, IsBuilding = false, IsPaused = IndexingPaused, PendingChanges = 0 });
    }

    private int PendingCount()
    {
        lock (_pendingLock)
        {
            return _pendingSaves.Count + _pendingDeletes.Count;
        }
    }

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
            ApplyPendingLocked();
            SaveLocked();
            _gate.Release();
        }

        _stop.Dispose();
        _gate.Dispose();
    }
}
