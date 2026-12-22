using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Domain.Entities;

/// <summary>A positioned multimedia or text card inside a <see cref="Board"/>.</summary>
public sealed class CanvasItem
{
    private CanvasItem(
        Guid id,
        Guid boardId,
        CanvasItemType itemType,
        string title,
        string? textContent,
        StorageMode storageMode,
        string? filePath,
        string? originalFileName,
        string? mimeType,
        long? fileSizeBytes,
        long? durationMs,
        CanvasRect bounds,
        int zIndex,
        string? accentColor,
        bool isMinimal,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        BoardId = boardId;
        ItemType = itemType;
        Title = title;
        TextContent = textContent;
        StorageMode = storageMode;
        FilePath = filePath;
        OriginalFileName = originalFileName;
        MimeType = mimeType;
        FileSizeBytes = fileSizeBytes;
        DurationMs = durationMs;
        Bounds = bounds;
        ZIndex = zIndex;
        AccentColor = accentColor;
        IsMinimal = isMinimal;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public Guid BoardId { get; }
    public CanvasItemType ItemType { get; }
    public string Title { get; private set; }
    public string? TextContent { get; private set; }
    public StorageMode StorageMode { get; private set; }
    public string? FilePath { get; private set; }
    public string? OriginalFileName { get; }
    public string? MimeType { get; }
    public long? FileSizeBytes { get; private set; }
    public long? DurationMs { get; }
    public CanvasRect Bounds { get; private set; }
    public int ZIndex { get; private set; }
    public string? AccentColor { get; private set; }
    public bool IsMinimal { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Creates a new canvas item with validated bounds.</summary>
    public static CanvasItem Create(
        Guid boardId,
        CanvasItemType itemType,
        string title,
        CanvasRect bounds,
        StorageMode storageMode,
        DateTimeOffset now,
        string? textContent = null,
        string? filePath = null,
        string? originalFileName = null,
        string? mimeType = null,
        long? fileSizeBytes = null,
        long? durationMs = null,
        int zIndex = 0,
        string? accentColor = null,
        bool isMinimal = false)
    {
        if (boardId == Guid.Empty)
        {
            throw new ArgumentException("BoardId is required.", nameof(boardId));
        }

        string safeTitle = string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim();
        return new CanvasItem(
            Guid.NewGuid(),
            boardId,
            itemType,
            safeTitle,
            textContent,
            storageMode,
            filePath,
            originalFileName,
            mimeType,
            fileSizeBytes,
            durationMs,
            bounds,
            zIndex,
            accentColor,
            isMinimal,
            now,
            now);
    }

    /// <summary>Restores a persisted canvas item.</summary>
    public static CanvasItem Rehydrate(
        Guid id,
        Guid boardId,
        CanvasItemType itemType,
        string title,
        string? textContent,
        StorageMode storageMode,
        string? filePath,
        string? originalFileName,
        string? mimeType,
        long? fileSizeBytes,
        long? durationMs,
        CanvasRect bounds,
        int zIndex,
        string? accentColor,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        bool isMinimal = false) =>
        new(
            id,
            boardId,
            itemType,
            string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim(),
            textContent,
            storageMode,
            filePath,
            originalFileName,
            mimeType,
            fileSizeBytes,
            durationMs,
            bounds,
            zIndex,
            accentColor,
            isMinimal,
            createdAt,
            updatedAt);

    public void SetMinimal(bool isMinimal, DateTimeOffset now)
    {
        IsMinimal = isMinimal;
        UpdatedAt = now;
    }

    public void MoveTo(double x, double y, DateTimeOffset now)
    {
        Bounds = CanvasRect.Create(x, y, Bounds.Width, Bounds.Height);
        UpdatedAt = now;
    }

    public void MoveBy(double dx, double dy, DateTimeOffset now)
    {
        Bounds = Bounds.Translate(dx, dy);
        UpdatedAt = now;
    }

    public void Resize(double width, double height, DateTimeOffset now)
    {
        Bounds = Bounds.Resize(width, height);
        UpdatedAt = now;
    }

    public void UpdateText(string? textContent, DateTimeOffset now)
    {
        TextContent = textContent;
        UpdatedAt = now;
    }

    public void Rename(string title, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Item title cannot be empty.", nameof(title));
        }

        Title = title.Trim();
        UpdatedAt = now;
    }

    public void SetZIndex(int zIndex, DateTimeOffset now)
    {
        ZIndex = zIndex;
        UpdatedAt = now;
    }

    public void SetAccentColor(string? accentColor, DateTimeOffset now)
    {
        AccentColor = string.IsNullOrWhiteSpace(accentColor) ? null : accentColor.Trim();
        UpdatedAt = now;
    }

    /// <summary>Updates storage metadata after copying an externally linked file into the local vault.</summary>
    public void ConvertToVaultManaged(string vaultRelativePath, long? fileSizeBytes, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(vaultRelativePath))
        {
            throw new ArgumentException("Vault path is required.", nameof(vaultRelativePath));
        }

        StorageMode = StorageMode.VaultManaged;
        FilePath = vaultRelativePath;
        FileSizeBytes = fileSizeBytes ?? FileSizeBytes;
        UpdatedAt = now;
    }
}
