using Maswadda.Domain.ValueObjects;

namespace Maswadda.Domain.Entities;

/// <summary>Container scratchpad holding positioned multimedia items and mind-map links.</summary>
public sealed class Board
{
    private Board(
        Guid id,
        string title,
        string? description,
        ViewportState viewport,
        bool isGridSnapEnabled,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Title = title;
        Description = description;
        Viewport = viewport;
        IsGridSnapEnabled = isGridSnapEnabled;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public string Title { get; private set; }
    public string? Description { get; private set; }
    public ViewportState Viewport { get; private set; }
    public bool IsGridSnapEnabled { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Creates a new scratchpad board.</summary>
    public static Board Create(string title, string? description, DateTimeOffset now)
    {
        string normalized = NormalizeTitle(title);
        return new Board(
            Guid.NewGuid(),
            normalized,
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            ViewportState.Default,
            isGridSnapEnabled: false,
            now,
            now);
    }

    /// <summary>Restores a persisted board from storage.</summary>
    public static Board Rehydrate(
        Guid id,
        string title,
        string? description,
        ViewportState viewport,
        bool isGridSnapEnabled,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt) =>
        new(id, NormalizeTitle(title), description, viewport, isGridSnapEnabled, createdAt, updatedAt);

    public void Rename(string title, DateTimeOffset now)
    {
        Title = NormalizeTitle(title);
        UpdatedAt = now;
    }

    public void UpdateDescription(string? description, DateTimeOffset now)
    {
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        UpdatedAt = now;
    }

    public void UpdateViewport(ViewportState viewport, DateTimeOffset now)
    {
        Viewport = ViewportState.Create(viewport.PanX, viewport.PanY, viewport.Zoom);
        UpdatedAt = now;
    }

    public void SetGridSnap(bool enabled, DateTimeOffset now)
    {
        IsGridSnapEnabled = enabled;
        UpdatedAt = now;
    }

    private static string NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Board title cannot be empty.", nameof(title));
        }

        return title.Trim();
    }
}
