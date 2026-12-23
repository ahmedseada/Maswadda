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
        ItemTextAlignment textAlignment,
        string? fontFamily,
        double? fontSize,
        bool isBold,
        bool isItalic,
        string? textColor,
        string? backgroundColor,
        bool isCollapsed,
        bool isTask,
        bool isTaskDone,
        string? borderColor,
        string? codeLanguage,
        bool? showCodeLineNumbers,
        string? bulletMarkerStyle,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        string? metadata)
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
        TextAlignment = textAlignment;
        FontFamily = fontFamily;
        FontSize = fontSize;
        IsBold = isBold;
        IsItalic = isItalic;
        TextColor = textColor;
        BackgroundColor = backgroundColor;
        IsCollapsed = isCollapsed;
        IsTask = isTask;
        IsTaskDone = isTaskDone;
        BorderColor = borderColor;
        CodeLanguage = codeLanguage;
        ShowCodeLineNumbers = showCodeLineNumbers;
        BulletMarkerStyle = bulletMarkerStyle;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        Metadata = NormalizeMetadata(metadata);
    }

    public Guid Id { get; }
    public Guid BoardId { get; }
    public CanvasItemType ItemType { get; }
    public string Title { get; private set; }
    public string? TextContent { get; private set; }
    public StorageMode StorageMode { get; private set; }
    public string? FilePath { get; private set; }
    public string? OriginalFileName { get; private set; }
    public string? MimeType { get; }
    public long? FileSizeBytes { get; private set; }
    public long? DurationMs { get; }
    public CanvasRect Bounds { get; private set; }
    public int ZIndex { get; private set; }
    public string? AccentColor { get; private set; }
    public bool IsMinimal { get; private set; }
    public ItemTextAlignment TextAlignment { get; private set; }
    public string? FontFamily { get; private set; }
    public double? FontSize { get; private set; }
    public bool IsBold { get; private set; }
    public bool IsItalic { get; private set; }
    public string? TextColor { get; private set; }
    public string? BackgroundColor { get; private set; }
    public bool IsCollapsed { get; private set; }
    public bool IsTask { get; private set; }
    public bool IsTaskDone { get; private set; }
    public string? BorderColor { get; private set; }
    public string? CodeLanguage { get; private set; }
    public bool? ShowCodeLineNumbers { get; private set; }
    public string? BulletMarkerStyle { get; private set; }

    /// <summary>
    /// Common card metadata as JSON (reactions, reaction-strip visibility, future per-card settings), owned by the
    /// application layer's <c>CardMetadata</c>. Null when the card has none.
    /// </summary>
    public string? Metadata { get; private set; }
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
        bool isMinimal = false,
        ItemTextAlignment textAlignment = ItemTextAlignment.Left,
        string? fontFamily = null,
        double? fontSize = null,
        bool isBold = false,
        bool isItalic = false,
        string? textColor = null,
        string? backgroundColor = null,
        bool isCollapsed = false,
        bool isTask = false,
        bool isTaskDone = false,
        string? borderColor = null,
        string? codeLanguage = null,
        bool? showCodeLineNumbers = null,
        string? bulletMarkerStyle = null,
        string? metadata = null)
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
            NormalizeHex(accentColor),
            isMinimal,
            textAlignment,
            NormalizeFontFamily(fontFamily),
            NormalizeFontSize(fontSize),
            isBold,
            isItalic,
            NormalizeHex(textColor),
            NormalizeHex(backgroundColor),
            isCollapsed,
            isTask,
            isTask && isTaskDone,
            NormalizeHex(borderColor),
            string.IsNullOrWhiteSpace(codeLanguage) ? null : codeLanguage.Trim(),
            showCodeLineNumbers,
            string.IsNullOrWhiteSpace(bulletMarkerStyle) ? null : bulletMarkerStyle.Trim(),
            now,
            now,
            metadata);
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
        bool isMinimal = false,
        ItemTextAlignment textAlignment = ItemTextAlignment.Left,
        string? fontFamily = null,
        double? fontSize = null,
        bool isBold = false,
        bool isItalic = false,
        string? textColor = null,
        string? backgroundColor = null,
        bool isCollapsed = false,
        bool isTask = false,
        bool isTaskDone = false,
        string? borderColor = null,
        string? codeLanguage = null,
        bool? showCodeLineNumbers = null,
        string? bulletMarkerStyle = null,
        string? metadata = null) =>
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
            NormalizeHex(accentColor),
            isMinimal,
            textAlignment,
            NormalizeFontFamily(fontFamily),
            NormalizeFontSize(fontSize),
            isBold,
            isItalic,
            NormalizeHex(textColor),
            NormalizeHex(backgroundColor),
            isCollapsed,
            isTask,
            isTask && isTaskDone,
            NormalizeHex(borderColor),
            string.IsNullOrWhiteSpace(codeLanguage) ? null : codeLanguage.Trim(),
            showCodeLineNumbers,
            string.IsNullOrWhiteSpace(bulletMarkerStyle) ? null : bulletMarkerStyle.Trim(),
            createdAt,
            updatedAt,
            metadata);

    public void SetCollapsed(bool isCollapsed, DateTimeOffset now)
    {
        IsCollapsed = isCollapsed;
        UpdatedAt = now;
    }

    public void SetTask(bool isTask, DateTimeOffset now)
    {
        IsTask = isTask;
        if (!isTask)
        {
            IsTaskDone = false;
        }

        UpdatedAt = now;
    }

    public void SetTaskDone(bool isTaskDone, DateTimeOffset now)
    {
        if (!IsTask && isTaskDone)
        {
            IsTask = true;
        }

        IsTaskDone = isTaskDone;
        UpdatedAt = now;
    }

    public void SetBorderColor(string? borderColor, DateTimeOffset now)
    {
        BorderColor = NormalizeHex(borderColor);
        UpdatedAt = now;
    }

    public void SetCodeLanguage(string? codeLanguage, DateTimeOffset now)
    {
        CodeLanguage = string.IsNullOrWhiteSpace(codeLanguage) ? null : codeLanguage.Trim();
        UpdatedAt = now;
    }

    public void SetShowCodeLineNumbers(bool? showCodeLineNumbers, DateTimeOffset now)
    {
        ShowCodeLineNumbers = showCodeLineNumbers;
        UpdatedAt = now;
    }

    public void SetBulletMarkerStyle(string? markerStyle, DateTimeOffset now)
    {
        BulletMarkerStyle = string.IsNullOrWhiteSpace(markerStyle) ? null : markerStyle.Trim();
        UpdatedAt = now;
    }

    /// <summary>Replaces the common card metadata JSON (null or blank clears it).</summary>
    public void SetMetadata(string? metadata, DateTimeOffset now)
    {
        Metadata = NormalizeMetadata(metadata);
        UpdatedAt = now;
    }

    public void SetMinimal(bool isMinimal, DateTimeOffset now)
    {
        IsMinimal = isMinimal;
        UpdatedAt = now;
    }

    public void SetTextAlignment(ItemTextAlignment textAlignment, DateTimeOffset now)
    {
        TextAlignment = textAlignment;
        UpdatedAt = now;
    }

    public void SetFontFamily(string? fontFamily, DateTimeOffset now)
    {
        FontFamily = NormalizeFontFamily(fontFamily);
        UpdatedAt = now;
    }

    public void SetFontSize(double? fontSize, DateTimeOffset now)
    {
        FontSize = NormalizeFontSize(fontSize);
        UpdatedAt = now;
    }

    public void SetBold(bool isBold, DateTimeOffset now)
    {
        IsBold = isBold;
        UpdatedAt = now;
    }

    public void SetItalic(bool isItalic, DateTimeOffset now)
    {
        IsItalic = isItalic;
        UpdatedAt = now;
    }

    public void SetTextColor(string? textColor, DateTimeOffset now)
    {
        TextColor = NormalizeHex(textColor);
        UpdatedAt = now;
    }

    public void SetBackgroundColor(string? backgroundColor, DateTimeOffset now)
    {
        BackgroundColor = NormalizeHex(backgroundColor);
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

    /// <summary>
    /// Points an externally linked shortcut (folder or app card) at another path on disk; the path is also the card's
    /// text, as when it was created.
    /// </summary>
    public void RelinkExternal(string path, string? originalFileName, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A path is required.", nameof(path));
        }

        StorageMode = StorageMode.ExternalLinked;
        FilePath = path.Trim();
        TextContent = path.Trim();
        OriginalFileName = string.IsNullOrWhiteSpace(originalFileName) ? null : originalFileName.Trim();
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

    private static string? NormalizeMetadata(string? metadata) =>
        string.IsNullOrWhiteSpace(metadata) ? null : metadata.Trim();

    private static string? NormalizeHex(string? hex) =>
        string.IsNullOrWhiteSpace(hex) ? null : hex.Trim();

    private static string? NormalizeFontFamily(string? fontFamily) =>
        string.IsNullOrWhiteSpace(fontFamily) || string.Equals(fontFamily.Trim(), "Default", StringComparison.OrdinalIgnoreCase)
            ? null
            : fontFamily.Trim();

    private static double? NormalizeFontSize(double? fontSize) =>
        fontSize.HasValue && !double.IsNaN(fontSize.Value) && !double.IsInfinity(fontSize.Value)
            ? Math.Clamp(fontSize.Value, 8.0, 72.0)
            : null;
}
