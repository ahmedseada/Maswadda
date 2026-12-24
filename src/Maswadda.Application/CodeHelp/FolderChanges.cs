namespace Maswadda.Application.CodeHelp;

/// <summary>What happened to a file since the last commit.</summary>
public enum FileChangeKind
{
    Added = 0,
    Modified = 1,
    Deleted = 2,
    Renamed = 3
}

/// <summary>One changed file.</summary>
/// <param name="Path">Its path in the folder, with forward slashes.</param>
/// <param name="Text">The changed lines as git writes them (+ and -), or the whole text of an added file; empty when there is nothing to read.</param>
public sealed record FileChange(string Path, FileChangeKind Kind, string Text, string? OldPath = null);

/// <summary>A folder's uncommitted changes.</summary>
/// <param name="NotRead">Changed files whose content was not read, each with the reason, for the user.</param>
public sealed record FolderChanges(IReadOnlyList<FileChange> Files, IReadOnlyList<string> NotRead);

/// <summary>What the model wrote about <see cref="FolderChanges"/> (C9).</summary>
/// <param name="Files">Each file that was summarized, and what changed in it.</param>
/// <param name="LeftOut">What the summary or the commit message does not cover, for the user.</param>
public sealed record ChangeSummary(IReadOnlyList<(FileChange File, string Text)> Files, string CommitMessage, IReadOnlyList<string> LeftOut, string Model, string? Notice = null);
