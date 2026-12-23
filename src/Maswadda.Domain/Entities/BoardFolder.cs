namespace Maswadda.Domain.Entities;

/// <summary>Folder container for grouping scratchpad boards in the sidebar.</summary>
public sealed class BoardFolder
{
    private BoardFolder(
        Guid id,
        string name,
        bool isCollapsed,
        int sortOrder,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Name = name;
        IsCollapsed = isCollapsed;
        SortOrder = sortOrder;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public string Name { get; private set; }
    public bool IsCollapsed { get; private set; }
    public int SortOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static BoardFolder Create(string name, int sortOrder, DateTimeOffset now) =>
        new(Guid.NewGuid(), NormalizeName(name), isCollapsed: false, sortOrder, now, now);

    public static BoardFolder Rehydrate(
        Guid id,
        string name,
        bool isCollapsed,
        int sortOrder,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt) =>
        new(id, NormalizeName(name), isCollapsed, sortOrder, createdAt, updatedAt);

    public void Rename(string name, DateTimeOffset now)
    {
        Name = NormalizeName(name);
        UpdatedAt = now;
    }

    public void SetCollapsed(bool isCollapsed, DateTimeOffset now)
    {
        IsCollapsed = isCollapsed;
        UpdatedAt = now;
    }

    public void SetSortOrder(int sortOrder, DateTimeOffset now)
    {
        SortOrder = sortOrder;
        UpdatedAt = now;
    }

    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Folder name cannot be empty.", nameof(name));
        }

        return name.Trim();
    }
}
