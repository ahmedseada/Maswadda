using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Services;

/// <summary>Handles creating, pasting, dropping, recording, and linking spatial items.</summary>
public sealed class ItemCaptureService
{
    private readonly ICanvasItemRepository _items;
    private readonly IConnectionRepository _connections;
    private readonly IVaultStorageService _vault;
    private readonly IClipboardPort _clipboard;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<ItemCaptureService> _logger;
    private readonly IOperationTracker? _tracker;
    private readonly ISettingsService? _settings;

    public ItemCaptureService(
        ICanvasItemRepository items,
        IConnectionRepository connections,
        IVaultStorageService vault,
        IClipboardPort clipboard,
        IDateTimeProvider clock,
        ILogger<ItemCaptureService> logger,
        IOperationTracker? tracker = null,
        ISettingsService? settings = null)
    {
        _items = items;
        _connections = connections;
        _vault = vault;
        _clipboard = clipboard;
        _clock = clock;
        _logger = logger;
        _tracker = tracker;
        _settings = settings;
    }

    /// <summary>Dropped text files up to this size are read into the card (Settings > General > "Read dropped text files inline").</summary>
    private long InlineTextLimitBytes => TextLimit(_settings?.Current);

    /// <summary>The biggest text file, in bytes, that a card takes in.</summary>
    public static long TextLimit(Models.AppSettings? settings) => Math.Clamp(settings?.MaxInlineTextPreviewKb ?? 256, 16, 4096) * 1024L;

    public async Task<CanvasItem> CreateTextNoteAsync(
        Guid boardId,
        double x,
        double y,
        string? text = null,
        string title = "Note",
        int zIndex = 0,
        bool isMinimal = false,
        ItemTextAlignment textAlignment = ItemTextAlignment.Left,
        string? fontFamily = null,
        double? fontSize = null,
        bool isBold = false,
        bool isItalic = false,
        string? textColor = null,
        string? backgroundColor = null,
        CancellationToken ct = default)
    {
        (double width, double height) = isMinimal
            ? (220.0, 88.0)
            : FileTypeClassifier.GetDefaultSize(CanvasItemType.Text);
        CanvasItem item = CanvasItem.Create(
            boardId,
            CanvasItemType.Text,
            isMinimal && title == "Note" ? "Quick Text" : title,
            CanvasRect.Create(x, y, width, height),
            StorageMode.Inline,
            _clock.UtcNow,
            textContent: text ?? string.Empty,
            zIndex: zIndex,
            isMinimal: isMinimal,
            textAlignment: textAlignment,
            fontFamily: fontFamily,
            fontSize: fontSize,
            isBold: isBold,
            isItalic: isItalic,
            textColor: textColor,
            backgroundColor: backgroundColor);

        await _items.SaveAsync(item, ct);
        _logger.LogInformation("Created text note {ItemId} (Minimal={IsMinimal}) on board {BoardId}", item.Id, isMinimal, boardId);
        return item;
    }

    public async Task<CanvasItem> CreateLinkAsync(
        Guid boardId,
        string url,
        double x,
        double y,
        int zIndex = 0,
        string? title = null,
        CancellationToken ct = default)
    {
        string normalizedUrl = url?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(normalizedUrl) && !normalizedUrl.Contains("://", StringComparison.Ordinal)
            && !normalizedUrl.StartsWith("{{", StringComparison.Ordinal)) // a variable that holds the start of the address
        {
            normalizedUrl = $"https://{normalizedUrl}";
        }

        string safeTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? parsed)
                ? parsed.Host
                : BuildSnippetTitle(normalizedUrl);

        (double width, double height) = FileTypeClassifier.GetDefaultSize(CanvasItemType.Link);
        CanvasItem item = CanvasItem.Create(
            boardId,
            CanvasItemType.Link,
            safeTitle,
            CanvasRect.Create(x, y, width, height),
            StorageMode.Inline,
            _clock.UtcNow,
            textContent: normalizedUrl,
            zIndex: zIndex);

        await _items.SaveAsync(item, ct);
        _logger.LogInformation("Created link card {ItemId} on board {BoardId}", item.Id, boardId);
        return item;
    }

    public async Task<CanvasItem> CreateElementAsync(
        Guid boardId,
        CanvasItemType itemType,
        double x,
        double y,
        int zIndex = 0,
        string? title = null,
        string? textContent = null,
        string? filePath = null,
        string? originalFileName = null,
        string? codeLanguage = null,
        string? bulletMarkerStyle = null,
        string? fontFamily = null,
        string? borderColor = null,
        string? backgroundColor = null,
        CancellationToken ct = default,
        double? width = null,
        double? height = null)
    {
        (double defaultWidth, double defaultHeight) = FileTypeClassifier.GetDefaultSize(itemType);
        CanvasItem item = CanvasItem.Create(
            boardId,
            itemType,
            string.IsNullOrWhiteSpace(title) ? itemType.ToString() : title,
            CanvasRect.Create(x, y, width ?? defaultWidth, height ?? defaultHeight),
            filePath is not null ? StorageMode.ExternalLinked : StorageMode.Inline,
            _clock.UtcNow,
            textContent: textContent,
            filePath: filePath,
            originalFileName: originalFileName,
            zIndex: zIndex,
            fontFamily: fontFamily,
            backgroundColor: backgroundColor,
            borderColor: borderColor,
            codeLanguage: codeLanguage,
            bulletMarkerStyle: bulletMarkerStyle);

        await _items.SaveAsync(item, ct);
        _logger.LogInformation("Created {ItemType} card {ItemId} on board {BoardId}", itemType, item.Id, boardId);
        return item;
    }

    /// <summary>Those of the cards that still exist, as they are stored now, whatever pad they are on.</summary>
    public async Task<IReadOnlyList<CanvasItem>> GetExistingCardsAsync(IEnumerable<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var found = new List<CanvasItem>();
        foreach (Guid id in itemIds.Distinct())
        {
            if (await _items.GetByIdAsync(id, ct) is { } item)
            {
                found.Add(item);
            }
        }

        return found;
    }

    public async Task<IReadOnlyList<CanvasItem>> PasteFromClipboardAsync(
        Guid boardId,
        double targetX,
        double targetY,
        int baseZIndex = 0,
        CancellationToken ct = default)
    {
        using IOperationHandle? op = _tracker?.Begin("Pasting from clipboard", "Inspecting clipboard...");
        try
        {
            ClipboardPayload payload = await _clipboard.InspectClipboardAsync();
            switch (payload.Kind)
            {
                case ClipboardPayloadKind.ImagePng when payload.ImagePngBytes is { Length: > 0 }:
                {
                    op?.Report(40, "Saving clipboard image to vault...");
                    string relPath = await _vault.SaveBytesAsync(boardId, ".png", payload.ImagePngBytes, ct);
                    (double w, double h) = FileTypeClassifier.GetDefaultSize(
                        CanvasItemType.Image,
                        payload.ImageWidth,
                        payload.ImageHeight);
                    CanvasItem imageItem = CanvasItem.Create(
                        boardId,
                        CanvasItemType.Image,
                        $"Snippet {_clock.UtcNow.ToLocalTime():HH:mm}",
                        CanvasRect.Create(targetX, targetY, w, h),
                        StorageMode.VaultManaged,
                        _clock.UtcNow,
                        filePath: relPath,
                        originalFileName: Path.GetFileName(relPath),
                        mimeType: "image/png",
                        fileSizeBytes: payload.ImagePngBytes.LongLength,
                        zIndex: baseZIndex);

                    await _items.SaveAsync(imageItem, ct);
                    _logger.LogInformation("Pasted clipboard image {ItemId} to board {BoardId}", imageItem.Id, boardId);
                    op?.Complete("Pasted image snippet");
                    return [imageItem];
                }

                case ClipboardPayloadKind.Text when !string.IsNullOrWhiteSpace(payload.Text):
                {
                    string text = payload.Text.Trim();
                    if (await Task.Run(() => Directory.Exists(text), ct))
                    {
                        (double fw, double fh) = FileTypeClassifier.GetDefaultSize(CanvasItemType.FolderShortcut);
                        string folderName = Path.GetFileName(text.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        CanvasItem folderItem = CanvasItem.Create(
                            boardId,
                            CanvasItemType.FolderShortcut,
                            string.IsNullOrWhiteSpace(folderName) ? text : folderName,
                            CanvasRect.Create(targetX, targetY, fw, fh),
                            StorageMode.ExternalLinked,
                            _clock.UtcNow,
                            textContent: text,
                            filePath: text,
                            originalFileName: folderName,
                            zIndex: baseZIndex);
                        await _items.SaveAsync(folderItem, ct);
                        op?.Complete("Pasted folder shortcut");
                        return [folderItem];
                    }

                    bool isUrl = FileTypeClassifier.IsWebUrl(text);
                    CanvasItemType type = isUrl ? CanvasItemType.Link : CanvasItemType.Text;
                    (double w, double h) = FileTypeClassifier.GetDefaultSize(type);
                    string title = isUrl ? text : BuildSnippetTitle(text);

                    CanvasItem textItem = CanvasItem.Create(
                        boardId,
                        type,
                        title,
                        CanvasRect.Create(targetX, targetY, w, h),
                        StorageMode.Inline,
                        _clock.UtcNow,
                        textContent: text,
                        zIndex: baseZIndex);

                    await _items.SaveAsync(textItem, ct);
                    _logger.LogInformation("Pasted clipboard {ItemType} {ItemId} to board {BoardId}", type, textItem.Id, boardId);
                    op?.Complete($"Pasted {type.ToString().ToLowerInvariant()}");
                    return [textItem];
                }

                case ClipboardPayloadKind.Files when payload.FilePaths is { Count: > 0 }:
                {
                    op?.Complete("Handing off files to importer");
                    return await ImportFilesAsync(boardId, payload.FilePaths, targetX, targetY, copyToVault: false, baseZIndex, ct);
                }

                default:
                    op?.Complete("Clipboard empty");
                    return [];
            }
        }
        catch (Exception ex)
        {
            op?.Fail("Paste failed", ex);
            throw;
        }
    }

    public async Task<IReadOnlyList<CanvasItem>> ImportFilesAsync(
        Guid boardId,
        IReadOnlyList<string> filePaths,
        double startX,
        double startY,
        bool copyToVault = false,
        int baseZIndex = 0,
        CancellationToken ct = default)
    {
        // Off the window's thread: a network drive can take long to answer.
        List<string> validPaths = await Task.Run(() => filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
            .ToList(), ct);

        if (validPaths.Count == 0)
        {
            return [];
        }

        using IOperationHandle? op = _tracker?.Begin(
            $"Importing {validPaths.Count} file(s)",
            "Preparing items...",
            initialProgress: 0.0);

        try
        {
            int completed = 0;
            CanvasItem[] prepared = new CanvasItem[validPaths.Count];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, validPaths.Count),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
                    CancellationToken = ct
                },
                async (index, token) =>
                {
                    string sourcePath = validPaths[index];
                    double cascade = index * 28.0;
                    if (Directory.Exists(sourcePath))
                    {
                        (double fw, double fh) = FileTypeClassifier.GetDefaultSize(CanvasItemType.FolderShortcut);
                        string folderName = Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        prepared[index] = CanvasItem.Create(
                            boardId,
                            CanvasItemType.FolderShortcut,
                            string.IsNullOrWhiteSpace(folderName) ? sourcePath : folderName,
                            CanvasRect.Create(startX + cascade, startY + cascade, fw, fh),
                            StorageMode.ExternalLinked,
                            _clock.UtcNow,
                            textContent: sourcePath,
                            filePath: sourcePath,
                            originalFileName: folderName,
                            zIndex: baseZIndex + index);
                        int doneDir = Interlocked.Increment(ref completed);
                        op?.Report(doneDir * 100.0 / validPaths.Count, $"Added folder {doneDir}/{validPaths.Count}: {folderName}");
                        return;
                    }

                    bool isApp = FileTypeClassifier.IsExecutableOrShortcut(sourcePath);
                    (CanvasItemType type, string mimeType) = isApp
                        ? (CanvasItemType.AppShortcut, "application/x-ms-shortcut")
                        : FileTypeClassifier.ClassifyFile(sourcePath);
                    (double w, double h) = FileTypeClassifier.GetDefaultSize(type);

                    string? textContent = isApp ? sourcePath : null;
                    long size = new FileInfo(sourcePath).Length;
                    if (!isApp && type == CanvasItemType.Text && size <= InlineTextLimitBytes)
                    {
                        textContent = await File.ReadAllTextAsync(sourcePath, token);
                    }

                    bool effectiveVault = copyToVault && !isApp;
                    string storedPath = effectiveVault
                        ? await _vault.CopyFileToVaultAsync(boardId, sourcePath, token)
                        : sourcePath;

                    StorageMode mode = effectiveVault ? StorageMode.VaultManaged : StorageMode.ExternalLinked;

                    prepared[index] = CanvasItem.Create(
                        boardId,
                        type,
                        Path.GetFileNameWithoutExtension(sourcePath),
                        CanvasRect.Create(startX + cascade, startY + cascade, w, h),
                        mode,
                        _clock.UtcNow,
                        textContent: textContent,
                        filePath: storedPath,
                        originalFileName: Path.GetFileName(sourcePath),
                        mimeType: mimeType,
                        fileSizeBytes: size,
                        zIndex: baseZIndex + index);

                    int done = Interlocked.Increment(ref completed);
                    op?.Report(done * 100.0 / validPaths.Count, $"Processed {done}/{validPaths.Count}: {Path.GetFileName(sourcePath)}");
                });

            List<CanvasItem> created = [.. prepared];

            if (created.Count > 0)
            {
                await _items.SaveBatchAsync(created, ct);
                _logger.LogInformation("Imported {Count} files onto board {BoardId}", created.Count, boardId);
            }

            op?.Complete($"Imported {created.Count} item(s)");
            return created;
        }
        catch (Exception ex)
        {
            op?.Fail("File import failed", ex);
            throw;
        }
    }

    /// <summary>
    /// The empty card <paramref name="empty"/> with a file on this computer in it, not saved yet: its place, style and caption stay.
    /// It becomes the element of that file, so a video chosen in an Image card is a video.
    /// </summary>
    public Task<CanvasItem> WithFileAsync(CanvasItem empty, string path, bool copyToVault, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(empty);
        return Task.Run(async () =>
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new FileNotFoundException(Directory.Exists(path) ? "That is a folder, not a file." : "The file is not there.", path);
            }

            (CanvasItemType type, string mimeType) = FileTypeClassifier.ClassifyFile(path);
            string stored = copyToVault ? await _vault.CopyFileToVaultAsync(empty.BoardId, path, ct).ConfigureAwait(false) : path;
            return Filled(empty, type is CanvasItemType.Image or CanvasItemType.Audio or CanvasItemType.Video or CanvasItemType.Pdf ? type : CanvasItemType.File,
                copyToVault ? StorageMode.VaultManaged : StorageMode.ExternalLinked, stored, file.Name, mimeType, file.Length);
        }, ct);
    }

    /// <summary>The empty card with a picture from the clipboard in it, not saved yet.</summary>
    public Task<CanvasItem> WithImageAsync(CanvasItem empty, byte[] png, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(empty);
        ArgumentNullException.ThrowIfNull(png);
        return Task.Run(async () =>
        {
            string stored = await _vault.SaveBytesAsync(empty.BoardId, ".png", png, ct).ConfigureAwait(false);
            return Filled(empty, CanvasItemType.Image, StorageMode.VaultManaged, stored, $"Snippet {_clock.UtcNow.ToLocalTime():HH.mm}.png", "image/png", png.LongLength);
        }, ct);
    }

    private CanvasItem Filled(CanvasItem empty, CanvasItemType type, StorageMode mode, string path, string name, string mimeType, long size)
    {
        CanvasItemFields fields = CanvasItemFields.From(empty);
        return (fields with
        {
            ItemType = type,
            Title = string.Equals(fields.Title, fields.ItemType.ToString(), StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(name) : fields.Title,
            StorageMode = mode,
            FilePath = path,
            OriginalFileName = name,
            MimeType = mimeType,
            FileSizeBytes = size,
            UpdatedAt = _clock.UtcNow
        }).ToCanvasItem();
    }

    public async Task<CanvasItem> SaveVoiceNoteAsync(
        Guid boardId,
        string vaultRelativeWavPath,
        long durationMs,
        double x,
        double y,
        int zIndex = 0,
        CancellationToken ct = default)
    {
        (double w, double h) = FileTypeClassifier.GetDefaultSize(CanvasItemType.Audio);
        long? fileSize = await Task.Run(() => _vault.GetFileSize(vaultRelativeWavPath), ct);
        CanvasItem voiceItem = CanvasItem.Create(
            boardId,
            CanvasItemType.Audio,
            $"Voice Note {_clock.UtcNow.ToLocalTime():HH:mm:ss}",
            CanvasRect.Create(x, y, w, h),
            StorageMode.VaultManaged,
            _clock.UtcNow,
            filePath: vaultRelativeWavPath,
            originalFileName: Path.GetFileName(vaultRelativeWavPath),
            mimeType: "audio/wav",
            fileSizeBytes: fileSize,
            durationMs: durationMs,
            zIndex: zIndex);

        await _items.SaveAsync(voiceItem, ct);
        _logger.LogInformation("Saved voice note {ItemId} ({DurationMs} ms) on board {BoardId}",
            voiceItem.Id, durationMs, boardId);
        return voiceItem;
    }

    public async Task<CanvasItem?> EmbedLinkedFileAsync(Guid itemId, CancellationToken ct = default)
    {
        using IOperationHandle? op = _tracker?.Begin("Copying file to vault", "Checking source file...", 10);
        try
        {
            CanvasItem? item = await _items.GetByIdAsync(itemId, ct);
            if (item is null || item.StorageMode != StorageMode.ExternalLinked || string.IsNullOrWhiteSpace(item.FilePath))
            {
                op?.Complete("Already stored in vault");
                return item;
            }

            string source = item.FilePath;
            if (!await Task.Run(() => File.Exists(source), ct))
            {
                op?.Fail("Source file was not found on disk");
                return item;
            }

            op?.Report(45, $"Copying {Path.GetFileName(item.FilePath)}...");
            string relPath = await _vault.CopyFileToVaultAsync(item.BoardId, item.FilePath, ct);
            long? size = await Task.Run(() => _vault.GetFileSize(relPath), ct);
            op?.Report(85, "Updating SQLite metadata...");
            await CardWrites.OneByOneAsync(_items, async () =>
            {
                item = await _items.GetByIdAsync(itemId, ct) ?? item; // copying took a while: it can be changed since
                item.ConvertToVaultManaged(relPath, size, _clock.UtcNow);
                await _items.SaveAsync(item, ct);
            }, ct);
            _logger.LogInformation("Embedded linked file for item {ItemId} into vault", itemId);
            op?.Complete("Embedded in vault");
            return item;
        }
        catch (Exception ex)
        {
            op?.Fail("Failed to embed file", ex);
            throw;
        }
    }

    /// <param name="saved">Runs right after the write and before any other change of a card, so undo steps keep their order.</param>
    public Task UpdateItemTextAsync(Guid itemId, string? textContent, CancellationToken ct = default, Action? saved = null) =>
        CardWrites.OneByOneAsync(_items, async () =>
        {
            CanvasItem? item = await _items.GetByIdAsync(itemId, ct);
            if (item is null)
            {
                return;
            }

            item.UpdateText(textContent, _clock.UtcNow);
            await _items.SaveAsync(item, ct);
            saved?.Invoke();
        }, ct);

    /// <summary>Saves the content of one mode of a card (<see cref="ModeContent"/>).</summary>
    public Task UpdateModeContentAsync(Guid itemId, CanvasItemType mode, string? content, CancellationToken ct = default) =>
        CardWrites.OneByOneAsync(_items, async () =>
        {
            if (await _items.GetByIdAsync(itemId, ct) is { } item && ModeContent.Write(item, mode, content, _clock.UtcNow))
            {
                await _items.SaveAsync(item, ct);
            }
        }, ct);

    /// <param name="saved">Runs right after the write and before any other change of a card, so undo steps keep their order.</param>
    public Task RenameItemAsync(Guid itemId, string newTitle, CancellationToken ct = default, Action? saved = null) =>
        CardWrites.OneByOneAsync(_items, async () =>
        {
            CanvasItem? item = await _items.GetByIdAsync(itemId, ct);
            if (item is null)
            {
                return;
            }

            item.Rename(newTitle, _clock.UtcNow);
            await _items.SaveAsync(item, ct);
            saved?.Invoke();
        }, ct);

    public Task SetAccentColorAsync(Guid itemId, string? accentColor, CancellationToken ct = default) =>
        CardWrites.OneByOneAsync(_items, async () =>
        {
            CanvasItem? item = await _items.GetByIdAsync(itemId, ct);
            if (item is null)
            {
                return;
            }

            item.SetAccentColor(accentColor, _clock.UtcNow);
            await _items.SaveAsync(item, ct);
        }, ct);

    public async Task<CanvasConnection> ConnectItemsAsync(
        Guid boardId,
        Guid sourceItemId,
        Guid targetItemId,
        string? label = null,
        ConnectionStyle style = ConnectionStyle.Curved,
        CancellationToken ct = default)
    {
        CanvasConnection connection = CanvasConnection.Create(boardId, sourceItemId, targetItemId, _clock.UtcNow, label, style);
        await _connections.SaveAsync(connection, ct);
        _logger.LogInformation("Connected {SourceId} -> {TargetId} on board {BoardId}", sourceItemId, targetItemId, boardId);
        return connection;
    }

    public Task DeleteConnectionAsync(Guid connectionId, CancellationToken ct = default) =>
        _connections.DeleteAsync(connectionId, ct);

    private static string BuildSnippetTitle(string text)
    {
        string firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Snippet";
        return firstLine.Length <= 36 ? firstLine : $"{firstLine[..33]}...";
    }
}
