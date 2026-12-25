using Maswadda.Domain.ValueObjects;

namespace Maswadda.Domain.Entities;

/// <summary>Container scratchpad holding positioned multimedia items, mind-map links, and workspace preferences.</summary>
public sealed class Board
{
    private Board(
        Guid id,
        string title,
        string? description,
        ViewportState viewport,
        bool isGridSnapEnabled,
        Guid? folderId,
        bool isPinned,
        int sortOrder,
        bool showCodeLineNumbers,
        string? canvasBackgroundStyle,
        string? projectFolder,
        string? agentCommand,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        Id = id;
        Title = title;
        Description = description;
        Viewport = viewport;
        IsGridSnapEnabled = isGridSnapEnabled;
        FolderId = folderId;
        IsPinned = isPinned;
        SortOrder = sortOrder;
        ShowCodeLineNumbers = showCodeLineNumbers;
        CanvasBackgroundStyle = canvasBackgroundStyle;
        ProjectFolder = projectFolder;
        AgentCommand = agentCommand;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public string Title { get; private set; }
    public string? Description { get; private set; }
    public ViewportState Viewport { get; private set; }
    public bool IsGridSnapEnabled { get; private set; }
    public Guid? FolderId { get; private set; }
    public bool IsPinned { get; private set; }
    public int SortOrder { get; private set; }
    public bool ShowCodeLineNumbers { get; private set; }
    public string? CanvasBackgroundStyle { get; private set; }

    /// <summary>The project folder on this computer that work started from this pad uses by default. It may no longer exist.</summary>
    public string? ProjectFolder { get; private set; }

    /// <summary>The command name of the agent that "Send to Agent" starts with on this pad; null uses the one from Settings.</summary>
    public string? AgentCommand { get; private set; }

    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Creates a new scratchpad board.</summary>
    public static Board Create(
        string title,
        string? description,
        DateTimeOffset now,
        Guid? folderId = null,
        bool isPinned = false,
        int sortOrder = 0,
        bool showCodeLineNumbers = true,
        string? canvasBackgroundStyle = null)
    {
        string normalized = NormalizeTitle(title);
        return new Board(
            Guid.NewGuid(),
            normalized,
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            ViewportState.Default,
            isGridSnapEnabled: false,
            folderId,
            isPinned,
            sortOrder,
            showCodeLineNumbers,
            string.IsNullOrWhiteSpace(canvasBackgroundStyle) ? null : canvasBackgroundStyle.Trim(),
            projectFolder: null,
            agentCommand: null,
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
        DateTimeOffset updatedAt,
        Guid? folderId = null,
        bool isPinned = false,
        int sortOrder = 0,
        bool showCodeLineNumbers = true,
        string? canvasBackgroundStyle = null,
        string? projectFolder = null,
        string? agentCommand = null) =>
        new(
            id,
            NormalizeTitle(title),
            description,
            viewport,
            isGridSnapEnabled,
            folderId,
            isPinned,
            sortOrder,
            showCodeLineNumbers,
            string.IsNullOrWhiteSpace(canvasBackgroundStyle) ? null : canvasBackgroundStyle.Trim(),
            string.IsNullOrWhiteSpace(projectFolder) ? null : projectFolder.Trim(),
            string.IsNullOrWhiteSpace(agentCommand) ? null : agentCommand.Trim(),
            createdAt,
            updatedAt);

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

    public void MoveToFolder(Guid? folderId, DateTimeOffset now)
    {
        FolderId = folderId == Guid.Empty ? null : folderId;
        UpdatedAt = now;
    }

    public void SetPinned(bool pinned, DateTimeOffset now)
    {
        IsPinned = pinned;
        UpdatedAt = now;
    }

    public void SetSortOrder(int sortOrder, DateTimeOffset now)
    {
        SortOrder = sortOrder;
        UpdatedAt = now;
    }

    public void SetShowCodeLineNumbers(bool enabled, DateTimeOffset now)
    {
        ShowCodeLineNumbers = enabled;
        UpdatedAt = now;
    }

    public void SetCanvasBackgroundStyle(string? style, DateTimeOffset now)
    {
        CanvasBackgroundStyle = string.IsNullOrWhiteSpace(style) ? null : style.Trim();
        UpdatedAt = now;
    }

    /// <summary>Links the pad to a project folder, or unlinks it with null.</summary>
    public void SetProjectFolder(string? folder, DateTimeOffset now)
    {
        ProjectFolder = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        UpdatedAt = now;
    }

    /// <summary>Gives the pad its own agent, or with null the one from Settings again.</summary>
    public void SetAgentCommand(string? agent, DateTimeOffset now)
    {
        AgentCommand = string.IsNullOrWhiteSpace(agent) ? null : agent.Trim();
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
