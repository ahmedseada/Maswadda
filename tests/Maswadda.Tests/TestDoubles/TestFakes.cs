using System.Collections.Concurrent;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Deterministic clock for unit tests.</summary>
public sealed class FakeDateTimeProvider : IDateTimeProvider
{
    public FakeDateTimeProvider(DateTimeOffset? initialUtcNow = null)
    {
        UtcNow = initialUtcNow ?? new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    }

    public DateTimeOffset UtcNow { get; set; }

    public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
}

/// <summary>In-memory clipboard double for paste and copy assertions.</summary>
public sealed class FakeClipboardPort : IClipboardPort
{
    public ClipboardPayload NextPayload { get; set; } = new(ClipboardPayloadKind.Empty);
    public string? LastSetText { get; private set; }
    public string? LastSetImagePath { get; private set; }

    public Task<ClipboardPayload> InspectClipboardAsync() => Task.FromResult(NextPayload);

    public void SetText(string text)
    {
        LastSetText = text;
        LastSetCards = null;
        NextPayload = new ClipboardPayload(ClipboardPayloadKind.Text, Text: text);
    }

    /// <summary>What the private format holds, exactly as the real clipboard would keep it.</summary>
    public string? LastSetCards { get; private set; }

    public void SetCards(ClipboardCards cards, string text)
    {
        LastSetText = text;
        LastSetCards = cards.Write();
        NextPayload = text.Length == 0 ? new(ClipboardPayloadKind.Empty) : new(ClipboardPayloadKind.Text, Text: text);
    }

    public Task<ClipboardCards?> GetCardsAsync() => Task.FromResult(ClipboardCards.Read(LastSetCards));

    public void SetImageFromFile(string imagePath)
    {
        LastSetImagePath = imagePath;
    }
}

/// <summary>Records shell launch and Explorer reveal calls without invoking OS processes.</summary>
public sealed class FakeShellLauncher : IShellLauncherPort
{
    private readonly List<string> _openedPaths = [];
    private readonly List<string> _revealedPaths = [];

    public bool ReturnValue { get; set; } = true;
    public IReadOnlyList<string> OpenedPaths => _openedPaths;
    public IReadOnlyList<string> RevealedPaths => _revealedPaths;

    public bool OpenInDefaultApp(string pathOrUrl)
    {
        _openedPaths.Add(pathOrUrl);
        return ReturnValue;
    }

    public bool RevealInExplorer(string filePath)
    {
        _revealedPaths.Add(filePath);
        return ReturnValue;
    }
}

/// <summary>Thread-safe in-memory repository for <see cref="CanvasItem"/> unit tests.</summary>
public sealed class InMemoryCanvasItemRepository : ICanvasItemRepository
{
    private readonly ConcurrentDictionary<Guid, CanvasItem> _items = new();

    public int SaveBatchCallCount { get; private set; }

    public Task<IReadOnlyList<CanvasItem>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<CanvasItem> results = _items.Values
            .Where(i => i.BoardId == boardId)
            .OrderBy(i => i.ZIndex)
            .ThenBy(i => i.CreatedAt)
            .ToList();
        return Task.FromResult(results);
    }

    public Task<CanvasItem?> GetByIdAsync(Guid itemId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _items.TryGetValue(itemId, out CanvasItem? item);
        return Task.FromResult(item);
    }

    public Task SaveAsync(CanvasItem item, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _items[item.Id] = item;
        return Task.CompletedTask;
    }

    public Task SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SaveBatchCallCount++;
        foreach (CanvasItem item in items)
        {
            _items[item.Id] = item;
        }

        return Task.CompletedTask;
    }

    public Task DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        foreach (Guid id in itemIds)
        {
            _items.TryRemove(id, out _);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SearchMatch>> SearchAsync(string query, Guid? boardId = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult<IReadOnlyList<SearchMatch>>([]);
        }

        string trimmed = query.Trim();
        IReadOnlyList<SearchMatch> matches = _items.Values
            .Where(i => (!boardId.HasValue || i.BoardId == boardId.Value) &&
                        (i.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                         (i.TextContent?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false) ||
                         (i.OriginalFileName?.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ?? false)))
            .Select(i => new SearchMatch(i.Id, i.BoardId, "Test Board", i.Title, i.ItemType, i.TextContent))
            .ToList();

        return Task.FromResult(matches);
    }
}

/// <summary>In-memory repository for <see cref="CanvasConnection"/> unit tests.</summary>
public sealed class InMemoryConnectionRepository : IConnectionRepository
{
    private readonly ConcurrentDictionary<Guid, CanvasConnection> _connections = new();

    public Task<IReadOnlyList<CanvasConnection>> GetByBoardIdAsync(Guid boardId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<CanvasConnection> results = _connections.Values
            .Where(c => c.BoardId == boardId)
            .OrderBy(c => c.CreatedAt)
            .ToList();
        return Task.FromResult(results);
    }

    public Task SaveAsync(CanvasConnection connection, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _connections[connection.Id] = connection;
        return Task.CompletedTask;
    }

    public Task<CanvasConnection?> GetByIdAsync(Guid connectionId, CancellationToken ct = default) => Task.FromResult(_connections.GetValueOrDefault(connectionId));

    public Task DeleteAsync(Guid connectionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _connections.TryRemove(connectionId, out _);
        return Task.CompletedTask;
    }

    public Task DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        HashSet<Guid> idSet = [.. itemIds];
        foreach (KeyValuePair<Guid, CanvasConnection> pair in _connections)
        {
            if (idSet.Contains(pair.Value.SourceItemId) || idSet.Contains(pair.Value.TargetItemId))
            {
                _connections.TryRemove(pair.Key, out _);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>Temporary-directory-backed <see cref="IVaultStorageService"/> double for unit tests.</summary>
public sealed class FakeVaultStorageService : IVaultStorageService
{
    private readonly string _vaultRoot;
    private readonly List<string> _deletedRelativePaths = [];

    public FakeVaultStorageService(string vaultRoot)
    {
        _vaultRoot = Path.GetFullPath(vaultRoot);
        Directory.CreateDirectory(_vaultRoot);
    }

    public IReadOnlyList<string> DeletedRelativePaths => _deletedRelativePaths;

    public async Task<string> SaveBytesAsync(Guid boardId, string fileExtension, byte[] content, CancellationToken ct = default)
    {
        string fullPath = AllocateVaultFilePath(boardId, fileExtension, out string relativePath);
        await File.WriteAllBytesAsync(fullPath, content, ct);
        return relativePath;
    }

    public Task<string> CopyFileToVaultAsync(Guid boardId, string sourceFilePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string ext = Path.GetExtension(sourceFilePath);
        string fullPath = AllocateVaultFilePath(boardId, ext, out string relativePath);
        File.Copy(sourceFilePath, fullPath, overwrite: true);
        return Task.FromResult(relativePath);
    }

    public string AllocateVaultFilePath(Guid boardId, string fileExtension, out string relativePath)
    {
        string safeExt = string.IsNullOrWhiteSpace(fileExtension)
            ? string.Empty
            : (fileExtension.StartsWith('.') ? fileExtension : $".{fileExtension}");
        string boardFolder = boardId.ToString("D");
        string fileName = $"{Guid.NewGuid():N}{safeExt}";
        relativePath = Path.Combine(boardFolder, fileName);

        string fullPath = Path.Combine(_vaultRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        return fullPath;
    }

    public string ResolveAbsolutePath(string storedPath)
    {
        if (Path.IsPathRooted(storedPath))
        {
            return Path.GetFullPath(storedPath);
        }

        return Path.GetFullPath(Path.Combine(_vaultRoot, storedPath));
    }

    public Task DeleteManagedFileAsync(string relativePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _deletedRelativePaths.Add(relativePath);
        string fullPath = ResolveAbsolutePath(relativePath);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    public Task DeleteBoardVaultAsync(Guid boardId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string boardDir = Path.Combine(_vaultRoot, boardId.ToString("D"));
        if (Directory.Exists(boardDir))
        {
            Directory.Delete(boardDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    public bool FileExists(string storedPath) => File.Exists(ResolveAbsolutePath(storedPath));

    public long? GetFileSize(string storedPath)
    {
        string fullPath = ResolveAbsolutePath(storedPath);
        return File.Exists(fullPath) ? new FileInfo(fullPath).Length : null;
    }
}
