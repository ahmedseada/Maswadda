namespace Maswadda.App.StagedWriting;

/// <summary>A folder the user can target (the pad's project folder, a FolderShortcut card on the pad, or the draft folder).</summary>
public sealed record FolderChoice(string Title, string Path)
{
    /// <summary>The draft folder the app makes around the task's code (made when it is chosen).</summary>
    public static FolderChoice Draft { get; } = new("Draft folder (this code only)", string.Empty);

    public string Label => ReferenceEquals(this, Draft) ? Title : string.IsNullOrWhiteSpace(Title) ? Path : $"{Title}  ·  {Path}";

    public override string ToString() => Label;
}

/// <summary>What happened when a result was saved as a card.</summary>
public enum ResultCardOutcome
{
    /// <summary>No pad is open.</summary>
    NotAdded = 0,

    /// <summary>Added, but the original card is not on the open pad, so there is no link.</summary>
    Added = 1,

    /// <summary>Added and linked to the original card.</summary>
    AddedAndLinked = 2
}

/// <summary>What the staged writer needs from the current pad (kept small so the window does not depend on the board view model).</summary>
public interface IStagedWriterBoardBridge
{
    /// <summary>The current pad's project folder (while it exists), then its FolderShortcut cards.</summary>
    IReadOnlyList<FolderChoice> GetFolderShortcuts();

    /// <summary>Adds the record card (Markdown in a Code card) to the current pad; false when no pad is open.</summary>
    Task<bool> AddRecordCardAsync(string title, string markdown);

    /// <summary>
    /// Adds a new Code card with a result, next to the card it came from and linked to it. The original card is not changed.
    /// </summary>
    /// <param name="index">0 for the first card of one save, 1 for the next one: they are placed under each other.</param>
    Task<ResultCardOutcome> AddCodeCardAsync(Guid? sourceCardId, string title, string code, string language, string linkLabel, int index);
}

/// <summary>Used where no pad is available (tests): no folder cards, no record card.</summary>
public sealed class NullStagedWriterBoardBridge : IStagedWriterBoardBridge
{
    public IReadOnlyList<FolderChoice> GetFolderShortcuts() => [];

    public Task<bool> AddRecordCardAsync(string title, string markdown) => Task.FromResult(false);

    public Task<ResultCardOutcome> AddCodeCardAsync(Guid? sourceCardId, string title, string code, string language, string linkLabel, int index) =>
        Task.FromResult(ResultCardOutcome.NotAdded);
}
