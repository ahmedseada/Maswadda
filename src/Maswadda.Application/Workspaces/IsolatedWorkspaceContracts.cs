namespace Maswadda.Application.Workspaces;

/// <summary>
/// Creates isolated copies of a user's folder to build, test or stage edits in, without ever writing into the
/// user's folder: a temporary <c>git worktree</c> for git repositories (detached, or on a new <c>maswadda/…</c>
/// branch), a filtered temp copy for other folders, or an empty scratch folder. Shared by the validation runner
/// (agent L) and the staged multi-file writer (agent P): keep ONE implementation.
/// </summary>
public interface IIsolatedWorkspaceFactory
{
    /// <summary>
    /// Copies <paramref name="sourceFolder"/> into a new workspace. For git repositories the worktree starts at HEAD and
    /// then receives the user's uncommitted and untracked (not ignored) files, so it matches what the user sees.
    /// </summary>
    Task<IIsolatedWorkspace> CreateFromFolderAsync(
        string sourceFolder,
        IsolatedWorkspaceOptions? options = null,
        IProgress<string>? log = null,
        CancellationToken ct = default);

    /// <summary>An empty scratch workspace (e.g. a project scaffolded around a code snippet).</summary>
    Task<IIsolatedWorkspace> CreateEmptyAsync(string purpose, CancellationToken ct = default);

    /// <summary>
    /// Removes workspaces left behind by a crash or a killed app (their worktree registrations included). Workspaces
    /// still in use by any running Maswadda instance are skipped. Returns how many were removed. Call at startup.
    /// </summary>
    Task<int> CleanupLeftoversAsync(CancellationToken ct = default);
}

/// <summary>How a workspace is created.</summary>
public sealed record IsolatedWorkspaceOptions
{
    /// <summary>Bring the user's uncommitted changes and untracked files into a git worktree (default true).</summary>
    public bool IncludeUncommittedChanges { get; init; } = true;

    /// <summary>
    /// Create the worktree on a new branch instead of a detached HEAD. Must start with
    /// <see cref="Validation.CommandAllowlist.WorkspaceBranchPrefix"/> ("maswadda/"); ignored for non-git folders.
    /// </summary>
    public string? BranchName { get; init; }

    /// <summary>Delete <see cref="BranchName"/> again when the workspace is disposed (default true).</summary>
    public bool DeleteBranchOnDispose { get; init; } = true;

    /// <summary>
    /// Folders (relative to the source folder) copied in even though git ignores them, e.g. <c>node_modules</c> so
    /// tests can run without a network install.
    /// </summary>
    public IReadOnlyList<string> SeedFolders { get; init; } = [];

    /// <summary>Force a plain copy even for git repositories.</summary>
    public bool ForceCopy { get; init; }

    /// <summary>
    /// A plain copy for a program or a model that works on its own: without the repository, so that nothing done there can
    /// reach the user's branches or history, and without files that look like credentials (named in
    /// <see cref="IIsolatedWorkspace.Notes"/>). Of a git repository it has the files as they are now, except the ignored ones.
    /// </summary>
    public bool FilesOnly { get; init; }

    /// <summary>Largest total size copied (copy mode, untracked files and seed folders); bigger sources are refused.</summary>
    public long MaxCopyBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>A short label stored in the manifest (shown in logs), e.g. "validation" or "staged-writer".</summary>
    public string Purpose { get; init; } = "workspace";
}

/// <summary>How the workspace was made.</summary>
public enum IsolatedWorkspaceKind
{
    Empty = 0,
    GitWorktree = 1,
    Copy = 2
}

/// <summary>What happened to a file since the workspace was created.</summary>
public enum WorkspaceChangeKind
{
    Added = 0,
    Modified = 1,
    Deleted = 2
}

/// <summary>A file changed in the workspace, relative to <see cref="IIsolatedWorkspace.RootPath"/>.</summary>
public sealed record WorkspaceFileChange(string RelativePath, WorkspaceChangeKind Kind);

/// <summary>
/// One isolated workspace. Disposing it removes the folder and, for git worktrees, the worktree registration (and the
/// workspace's own branch when <see cref="IsolatedWorkspaceOptions.DeleteBranchOnDispose"/>). Build outputs
/// (bin, obj, target, node_modules, __pycache__, TestResults…) are never reported as changes.
/// </summary>
public interface IIsolatedWorkspace : IAsyncDisposable
{
    string Id { get; }

    IsolatedWorkspaceKind Kind { get; }

    /// <summary>The user's folder this workspace copies (read-only; empty for <see cref="IsolatedWorkspaceKind.Empty"/>).</summary>
    string SourceFolder { get; }

    /// <summary>The workspace folder that corresponds to <see cref="SourceFolder"/>: work here.</summary>
    string RootPath { get; }

    /// <summary>Private TEMP folder for programs run in this workspace (outside <see cref="RootPath"/>).</summary>
    string TempDirectory { get; }

    /// <summary>Folder for test reports and other artefacts (outside <see cref="RootPath"/>).</summary>
    string ArtifactsDirectory { get; }

    /// <summary>The branch the worktree is on, when one was requested.</summary>
    string? BranchName { get; }

    /// <summary>The commit the worktree started from (git worktrees only).</summary>
    string? BaseCommit { get; }

    /// <summary>Warnings raised while creating it, e.g. "uncommitted changes could not be applied".</summary>
    IReadOnlyList<string> Notes { get; }

    /// <summary>Maps a path inside the workspace to the same path in the user's folder (other paths unchanged).</summary>
    string MapToSource(string path);

    /// <summary>Writes a file under <see cref="RootPath"/>; refuses paths that escape it. Returns the full path.</summary>
    Task<string> WriteFileAsync(string relativePath, string content, CancellationToken ct = default);

    /// <summary>Files added, modified or deleted since the workspace was created (compared with the user's folder).</summary>
    Task<IReadOnlyList<WorkspaceFileChange>> GetChangesAsync(CancellationToken ct = default);

    /// <summary>A unified diff of <see cref="GetChangesAsync"/> against the user's folder (a/ = original, b/ = workspace).</summary>
    Task<string> GetUnifiedDiffAsync(CancellationToken ct = default);
}
