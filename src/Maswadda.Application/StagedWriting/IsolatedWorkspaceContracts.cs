namespace Maswadda.Application.StagedWriting;

// WAVE2-MERGE: unify with L. Agent L (code-validate) builds the same isolated temp worktree/copy for sandboxed
// build/test runs. There must be ONE shared service: keep this interface (or L's, whichever lands first) and register
// one implementation (Maswadda.Infrastructure.StagedWriting.GitOrCopyIsolatedWorkspace) for both features.

/// <summary>How an isolated workspace was made.</summary>
public enum IsolatedWorkspaceKind
{
    /// <summary>A temporary <c>git worktree</c> on a new branch, plus the folder's uncommitted changes.</summary>
    GitWorktree = 0,

    /// <summary>A plain copy of the folder (not a git repository, or a repository with no commits).</summary>
    FolderCopy = 1
}

/// <summary>What the isolated workspace is for (shown to the user and stored with it).</summary>
/// <param name="Purpose">Short label, e.g. "Staged code changes".</param>
/// <param name="Label">Optional task title, used in the branch name and the leftover list.</param>
/// <param name="SkipCredentialFiles">
/// Leave files that look like credentials (.env, keys, certificates) out of what is copied from the folder, so tools run in
/// the copy (Claude Code) never see them. Files committed to the repository are still checked out by git.
/// </param>
public sealed record IsolatedWorkspaceRequest(string Purpose, string? Label = null, bool SkipCredentialFiles = true);

/// <summary>An isolated copy of a folder. Work happens in <see cref="WorkFolder"/>; the source is never touched.</summary>
/// <param name="Id">Short id (8 hex characters).</param>
/// <param name="SourceFolder">The folder the user picked.</param>
/// <param name="SourceRoot">The repository root (git) or <see cref="SourceFolder"/> (copy); relative paths are relative to it.</param>
/// <param name="RootFolder">The workspace's own folder (holds the work copy, the base snapshot and its record).</param>
/// <param name="WorkFolder">The isolated copy of <see cref="SourceRoot"/>.</param>
/// <param name="Kind">Git worktree or folder copy.</param>
/// <param name="BranchName">The temporary branch (git only).</param>
/// <param name="BaseCommit">The commit the worktree was made from (git only).</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="Purpose">What it is for.</param>
public sealed record IsolatedWorkspaceInfo(
    string Id,
    string SourceFolder,
    string SourceRoot,
    string RootFolder,
    string WorkFolder,
    IsolatedWorkspaceKind Kind,
    string? BranchName,
    string? BaseCommit,
    DateTimeOffset CreatedAt,
    string Purpose)
{
    /// <summary><see cref="SourceFolder"/> inside the work copy (the same folder when the user picked the root).</summary>
    public string WorkSubfolder
    {
        get
        {
            string relative = Path.GetRelativePath(SourceRoot, SourceFolder);
            return relative is "." || relative.StartsWith("..", StringComparison.Ordinal)
                ? WorkFolder
                : Path.Combine(WorkFolder, relative);
        }
    }

    /// <summary>One line for the UI, e.g. "git worktree on branch maswadda/staged-1a2b3c4d".</summary>
    public string Description => Kind == IsolatedWorkspaceKind.GitWorktree
        ? $"git worktree on branch {BranchName}"
        : "folder copy";
}

/// <summary>Raised when an isolated workspace cannot be made or removed; the message is for the user.</summary>
public sealed class IsolatedWorkspaceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Makes and cleans up isolated copies of a folder (shared by the staged writer and the validation runner). The source
/// folder is only read: changes are made in the copy and reach the source only through an explicit, user-approved apply.
/// </summary>
public interface IIsolatedWorkspace
{
    /// <summary>
    /// Makes an isolated copy of <paramref name="sourceFolder"/>: a <c>git worktree</c> on a new branch with the folder's
    /// uncommitted and untracked (not ignored) files copied over, or a plain copy when the folder is not a repository.
    /// </summary>
    Task<IsolatedWorkspaceInfo> CreateAsync(
        string sourceFolder,
        IsolatedWorkspaceRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default);

    /// <summary>Relative paths ('/'-separated) whose content in the work copy differs from the base snapshot (added, changed or deleted).</summary>
    Task<IReadOnlyList<string>> ListChangedFilesAsync(IsolatedWorkspaceInfo workspace, CancellationToken ct = default);

    /// <summary>A file's bytes as they were when the workspace was made; null when it did not exist then.</summary>
    Task<byte[]?> ReadBaseFileAsync(IsolatedWorkspaceInfo workspace, string relativePath, CancellationToken ct = default);

    /// <summary>Removes the work copy (and the temporary branch). The source folder is not touched.</summary>
    Task RemoveAsync(IsolatedWorkspaceInfo workspace, CancellationToken ct = default);

    /// <summary>Workspaces still on disk (e.g. left by a closed session), newest first.</summary>
    IReadOnlyList<IsolatedWorkspaceInfo> ListExisting();
}
