namespace Maswadda.Application.Git;

/// <summary>What happened to a file.</summary>
public enum GitFileKind
{
    Modified = 0,
    Added = 1,
    Deleted = 2,
    Renamed = 3,

    /// <summary>A new file git does not know yet.</summary>
    Untracked = 4,

    /// <summary>Both sides of a merge changed it, and nobody has decided yet.</summary>
    Conflict = 5
}

/// <summary>A changed file.</summary>
/// <param name="Path">From the repository's top folder, with forward slashes.</param>
/// <param name="OldPath">Its path before a rename.</param>
public sealed record GitFile(string Path, GitFileKind Kind, string? OldPath = null);

/// <summary>An operation that was started and is not finished.</summary>
public enum GitOperation
{
    None = 0,
    Merge = 1,
    Rebase = 2,
    CherryPick = 3,
    Revert = 4
}

/// <summary>Where a repository is on disk.</summary>
/// <param name="Root">Its top folder.</param>
/// <param name="GitFolder">The folder with HEAD and the index (another one for a linked worktree).</param>
/// <param name="CommonFolder">The folder with the branches.</param>
public sealed record GitLocation(string Root, string GitFolder, string CommonFolder);

/// <summary>The state of a repository now. Ahead and behind compare with what was last fetched: nothing is fetched here.</summary>
/// <param name="Head">The commit the folder is on; null before the first commit.</param>
/// <param name="Branch">Null when HEAD is on a commit and not on a branch.</param>
/// <param name="Ahead">Null when there is nothing to compare with.</param>
public sealed record GitStatus(
    GitLocation Location,
    string? Head,
    string? Branch,
    string? Upstream,
    int? Ahead,
    int? Behind,
    GitOperation Operation,
    IReadOnlyList<GitFile> Staged,
    IReadOnlyList<GitFile> NotStaged)
{
    public bool HasConflicts => NotStaged.Any(f => f.Kind == GitFileKind.Conflict);
}

/// <summary>What a label on a commit names.</summary>
public enum GitLabelKind
{
    Branch = 0,
    CurrentBranch = 1,
    RemoteBranch = 2,
    Tag = 3,

    /// <summary>HEAD, when it is not on a branch.</summary>
    Head = 4
}

public sealed record GitLabel(string Name, GitLabelKind Kind);

/// <summary>One commit.</summary>
/// <param name="Body">The message after its first line.</param>
public sealed record GitCommit(
    string Hash,
    IReadOnlyList<string> Parents,
    string Author,
    DateTimeOffset Date,
    IReadOnlyList<GitLabel> Labels,
    string Subject,
    string Body)
{
    public string ShortHash => Hash[..Math.Min(8, Hash.Length)];
}

/// <summary>The kind of a line in a file's diff.</summary>
public enum GitDiffLineKind
{
    Context = 0,
    Added = 1,
    Removed = 2,

    /// <summary>Where the next lines are, or a note of git.</summary>
    Heading = 3
}

public sealed record GitDiffLine(GitDiffLineKind Kind, string Text, int? OldLine = null, int? NewLine = null)
{
    public string Mark => Kind switch { GitDiffLineKind.Added => "+", GitDiffLineKind.Removed => "-", _ => string.Empty };
}

/// <summary>A file's diff.</summary>
/// <param name="Note">Why there are no lines, or what is missing; null when all is shown.</param>
public sealed record GitDiff(IReadOnlyList<GitDiffLine> Lines, string? Note = null);

/// <summary>What git answered. <see cref="Error"/> is for the user, in git's own words where git spoke.</summary>
public sealed record GitResult<T>(T? Value, string? Error)
{
    public bool IsSuccess => Error is null;
}

/// <summary>Makes <see cref="GitResult{T}"/>s.</summary>
public static class GitResult
{
    public static GitResult<T> Ok<T>(T value) => new(value, null);

    public static GitResult<T> Fail<T>(string error) => new(default, error);
}
