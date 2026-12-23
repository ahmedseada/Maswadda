namespace Maswadda.App.StagedWriting;

/// <summary>A folder the user can target (a FolderShortcut card on the current pad).</summary>
public sealed record FolderChoice(string Title, string Path)
{
    public string Label => string.IsNullOrWhiteSpace(Title) ? Path : $"{Title}  ·  {Path}";

    public override string ToString() => Label;
}

/// <summary>What the staged writer needs from the current pad (kept small so the window does not depend on the board view model).</summary>
public interface IStagedWriterBoardBridge
{
    /// <summary>FolderShortcut cards on the current pad.</summary>
    IReadOnlyList<FolderChoice> GetFolderShortcuts();

    /// <summary>Adds the record card (Markdown in a Code card) to the current pad; false when no pad is open.</summary>
    Task<bool> AddRecordCardAsync(string title, string markdown);
}

/// <summary>Used where no pad is available (tests): no folder cards, no record card.</summary>
public sealed class NullStagedWriterBoardBridge : IStagedWriterBoardBridge
{
    public IReadOnlyList<FolderChoice> GetFolderShortcuts() => [];

    public Task<bool> AddRecordCardAsync(string title, string markdown) => Task.FromResult(false);
}
