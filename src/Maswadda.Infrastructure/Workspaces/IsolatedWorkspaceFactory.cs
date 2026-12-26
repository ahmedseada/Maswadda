using System.Text.Json;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Workspaces;

/// <summary>
/// The one isolated-workspace implementation (validation runs, the staged multi-file writer). Layout of a workspace
/// under <see cref="RootDirectory"/>: <c>&lt;id&gt;/.lock</c> (held open, deleted by the OS when the owning process
/// ends), <c>manifest.json</c>, <c>w/</c> (the worktree or copy), <c>tmp/</c>, <c>artifacts/</c>, <c>nohooks/</c>.
/// git runs only through <see cref="ISandboxedCommandRunner"/> with repository hooks and fsmonitor disabled, so
/// creating a worktree never executes code from the user's repository.
/// </summary>
public sealed class IsolatedWorkspaceFactory : IIsolatedWorkspaceFactory
{
    /// <summary>Build outputs and dependency/tool folders: never copied, never reported as changes.</summary>
    public static readonly IReadOnlySet<string> ExcludedDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "target", "__pycache__", ".pytest_cache", ".mypy_cache",
        ".tox", "TestResults", ".venv", "venv", ".next", ".turbo", "coverage"
    };

    internal const string LockFileName = ".lock";
    internal const string ManifestFileName = "manifest.json";
    internal static readonly TimeSpan GitTimeout = TimeSpan.FromMinutes(3);

    private readonly ISandboxedCommandRunner _runner;
    private readonly ILogger _logger;

    public IsolatedWorkspaceFactory(ISandboxedCommandRunner runner, string? rootDirectory = null, ILogger<IsolatedWorkspaceFactory>? logger = null)
    {
        _runner = runner;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        // Short on purpose: deep repositories stay under MAX_PATH.
        RootDirectory = rootDirectory ?? Path.Combine(Path.GetTempPath(), "msw-ws");
    }

    public string RootDirectory { get; }

    internal ISandboxedCommandRunner Runner => _runner;

    internal ILogger Logger => _logger;

    public async Task<IIsolatedWorkspace> CreateFromFolderAsync(
        string sourceFolder,
        IsolatedWorkspaceOptions? options = null,
        IProgress<string>? log = null,
        CancellationToken ct = default)
    {
        options ??= new IsolatedWorkspaceOptions();
        string source = Path.GetFullPath(sourceFolder.Trim().Trim('"')).TrimEnd('\\', '/');
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException($"Folder not found: {source}");
        }

        if (options.BranchName is { } branch && !branch.StartsWith(CommandAllowlist.WorkspaceBranchPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Workspace branches must start with '{CommandAllowlist.WorkspaceBranchPrefix}'.", nameof(options));
        }

        WorkspaceFolder folder = WorkspaceFolder.Allocate(RootDirectory);
        var notes = new List<string>();
        try
        {
            if (!options.ForceCopy && !options.FilesOnly && await TryCreateWorktreeAsync(folder, source, options, notes, log, ct).ConfigureAwait(false) is { } gitWorkspace)
            {
                return gitWorkspace;
            }

            folder.WriteManifest(new WorkspaceManifest("copy", source, null, null, null, false, options.Purpose, DateTimeOffset.Now, Environment.ProcessId));
            long budget = options.MaxCopyBytes;
            int files;
            if (options.FilesOnly)
            {
                log?.Report("Making a safe copy of the folder…");
                (files, budget) = await CopyFilesOnlyAsync(folder, source, notes, budget, ct).ConfigureAwait(false);
            }
            else
            {
                log?.Report("Copying the folder into a temporary sandbox (it is not a git repository)…");
                files = FileCopy.CopyTree(source, folder.WorkPath, ExcludedDirectoryNames, ref budget, ct);
            }

            CopySeeds(source, folder.WorkPath, options, ref budget, log, ct);
            log?.Report($"Sandbox ready: {files} files copied to {folder.WorkPath}");
            return new IsolatedWorkspace(this, folder, IsolatedWorkspaceKind.Copy, source, folder.WorkPath, null, null, null, null, false, notes);
        }
        catch
        {
            await folder.DeleteAsync(_logger).ConfigureAwait(false);
            throw;
        }
    }

    public Task<IIsolatedWorkspace> CreateEmptyAsync(string purpose, CancellationToken ct = default)
    {
        WorkspaceFolder folder = WorkspaceFolder.Allocate(RootDirectory);
        folder.WriteManifest(new WorkspaceManifest("empty", string.Empty, null, null, null, false, purpose, DateTimeOffset.Now, Environment.ProcessId));
        IIsolatedWorkspace workspace = new IsolatedWorkspace(this, folder, IsolatedWorkspaceKind.Empty, string.Empty, folder.WorkPath, null, null, null, null, false, []);
        return Task.FromResult(workspace);
    }

    public async Task<int> CleanupLeftoversAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(RootDirectory))
        {
            return 0;
        }

        int removed = 0;
        foreach (string dir in Directory.EnumerateDirectories(RootDirectory))
        {
            ct.ThrowIfCancellationRequested();
            if (!WorkspaceFolder.IsOwned(RootDirectory, dir) || !WorkspaceFolder.IsAbandoned(dir))
            {
                continue;
            }

            try
            {
                WorkspaceManifest? manifest = WorkspaceFolder.ReadManifest(dir);
                if (manifest is { Kind: "git", Repository: { } repo, Worktree: { } worktree } && Directory.Exists(repo)
                    && Path.GetFullPath(worktree).StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    await RemoveWorktreeAsync(repo, worktree, Path.Combine(dir, "nohooks"), manifest.DeleteBranch ? manifest.Branch : null, ct).ConfigureAwait(false);
                }

                if (await WorkspaceFolder.DeleteDirectoryAsync(dir, _logger).ConfigureAwait(false))
                {
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(ex, "Could not remove leftover workspace {Dir}.", dir);
            }
        }

        if (removed > 0)
        {
            _logger.LogInformation("Removed {Count} leftover isolated workspace(s) from {Root}.", removed, RootDirectory);
        }

        return removed;
    }

    // ---- git -----------------------------------------------------------------------------------------------

    private async Task<IsolatedWorkspace?> TryCreateWorktreeAsync(
        WorkspaceFolder folder,
        string source,
        IsolatedWorkspaceOptions options,
        List<string> notes,
        IProgress<string>? log,
        CancellationToken ct)
    {
        SandboxRunResult top = await GitAsync(folder.Path, ct, "-C", source, "rev-parse", "--show-toplevel").ConfigureAwait(false);
        if (top.WasRefused || top.ExitCode != 0)
        {
            return null; // not a repository, or git is not installed: plain copy
        }

        string repo = Path.GetFullPath(top.Output.Trim().Split('\n')[0].Trim()).TrimEnd('\\', '/');
        SandboxRunResult head = await GitAsync(folder.Path, ct, "-C", repo, "rev-parse", "--verify", "HEAD").ConfigureAwait(false);
        if (head.ExitCode != 0)
        {
            notes.Add("The repository has no commits yet, so the folder was copied instead of using a git worktree.");
            return null;
        }

        string baseCommit = head.Output.Trim().Split('\n')[0].Trim();
        string? branch = options.BranchName;
        folder.WriteManifest(new WorkspaceManifest("git", source, repo, folder.WorkPath, branch, branch is not null && options.DeleteBranchOnDispose, options.Purpose, DateTimeOffset.Now, Environment.ProcessId));

        log?.Report($"Creating a temporary git worktree of {repo} at {baseCommit[..Math.Min(10, baseCommit.Length)]}…");
        string[] add = branch is null
            ? ["worktree", "add", "--detach", folder.WorkPath, baseCommit]
            : ["worktree", "add", "-b", branch, folder.WorkPath, baseCommit];
        SandboxRunResult created = await GitAsync(folder.Path, ct, [.. SafeGitConfig(folder.NoHooksPath), "-C", repo, .. add]).ConfigureAwait(false);
        if (created.ExitCode != 0)
        {
            notes.Add($"git worktree failed ({FirstLine(created.Output)}); the folder was copied instead.");
            await RemoveWorktreeAsync(repo, folder.WorkPath, folder.NoHooksPath, null, ct).ConfigureAwait(false);
            if (Directory.Exists(folder.WorkPath))
            {
                await WorkspaceFolder.DeleteDirectoryAsync(folder.WorkPath, _logger).ConfigureAwait(false);
            }

            Directory.CreateDirectory(folder.WorkPath);
            return null;
        }

        string relative = Path.GetRelativePath(repo, source);
        string root = relative == "." ? folder.WorkPath : Path.Combine(folder.WorkPath, relative);
        long budget = options.MaxCopyBytes;
        if (options.IncludeUncommittedChanges)
        {
            await ApplyUncommittedAsync(folder, repo, notes, log, ct).ConfigureAwait(false);
            await CopyUntrackedAsync(folder, repo, notes, log, budget, ct).ConfigureAwait(false);
        }

        CopySeeds(source, root, options, ref budget, log, ct);
        Directory.CreateDirectory(root);
        log?.Report($"Sandbox ready: {root}");
        return new IsolatedWorkspace(this, folder, IsolatedWorkspaceKind.GitWorktree, source, root, repo, folder.WorkPath, baseCommit, branch,
            branch is not null && options.DeleteBranchOnDispose, notes);
    }

    /// <summary>The files of <see cref="IsolatedWorkspaceOptions.FilesOnly"/>.</summary>
    private async Task<(int Files, long Budget)> CopyFilesOnlyAsync(WorkspaceFolder folder, string source, List<string> notes, long budget, CancellationToken ct)
    {
        var leftOut = new List<string>();
        bool IsWanted(FileInfo file, string relative)
        {
            if (!CredentialFiles.IsOne(file, relative))
            {
                return true;
            }

            leftOut.Add(relative.Replace('\\', '/'));
            return false;
        }

        // git knows what the project ignores: build output, local settings, worktrees kept inside the folder.
        SandboxRunResult list = await GitAsync(folder.Path, ct,
            [.. SafeGitConfig(folder.NoHooksPath), "-C", source, "ls-files", "--cached", "--others", "--exclude-standard", "-z"]).ConfigureAwait(false);
        int files;
        if (list is { WasRefused: false, ExitCode: 0 } && list.Output.Length > 0)
        {
            if (list.OutputTruncated)
            {
                throw new InvalidOperationException("The folder has too many files for a safe copy. Choose a smaller part of the project.");
            }

            IEnumerable<string> paths = list.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('\n', '\r').Replace('/', Path.DirectorySeparatorChar))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            files = FileCopy.CopyFiles(source, folder.WorkPath, paths, ExcludedDirectoryNames, ref budget, IsWanted, ct);
        }
        else
        {
            files = FileCopy.CopyTree(source, folder.WorkPath, ExcludedDirectoryNames, ref budget, ct, IsWanted);
        }

        if (leftOut.Count > 0)
        {
            notes.Add($"Left out because {(leftOut.Count == 1 ? "it looks" : "they look")} like credentials: {string.Join(", ", leftOut.Take(5))}{(leftOut.Count > 5 ? $" and {leftOut.Count - 5} more" : string.Empty)}.");
        }

        return (files, budget);
    }

    private async Task ApplyUncommittedAsync(WorkspaceFolder folder, string repo, List<string> notes, IProgress<string>? log, CancellationToken ct)
    {
        string patch = Path.Combine(folder.Path, "uncommitted.patch");
        SandboxRunResult diff = await GitAsync(folder.Path, ct, "-C", repo, "diff", "HEAD", "--binary", "--no-ext-diff", "--no-textconv", "--no-color", "--output=" + patch).ConfigureAwait(false);
        if (diff.ExitCode != 0)
        {
            notes.Add($"Uncommitted changes could not be read ({FirstLine(diff.Output)}); the last commit was tested.");
            return;
        }

        if (!File.Exists(patch) || new FileInfo(patch).Length == 0)
        {
            return;
        }

        SandboxRunResult apply = await GitAsync(folder.Path, ct, "-C", folder.WorkPath, "apply", "--whitespace=nowarn", patch).ConfigureAwait(false);
        if (apply.ExitCode != 0)
        {
            notes.Add($"Uncommitted changes could not be applied ({FirstLine(apply.Output)}); the last commit was tested.");
        }
        else
        {
            log?.Report("Applied your uncommitted changes to the sandbox.");
        }
    }

    private async Task CopyUntrackedAsync(WorkspaceFolder folder, string repo, List<string> notes, IProgress<string>? log, long maxBytes, CancellationToken ct)
    {
        SandboxRunResult list = await GitAsync(folder.Path, ct, "-C", repo, "ls-files", "--others", "--exclude-standard", "-z").ConfigureAwait(false);
        if (list.ExitCode != 0)
        {
            return;
        }

        if (list.OutputTruncated)
        {
            notes.Add("There are too many untracked files; some were not copied into the sandbox.");
        }

        long budget = maxBytes;
        int copied = 0;
        foreach (string entry in list.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            ct.ThrowIfCancellationRequested();
            string relative = entry.Trim('\n', '\r').Replace('/', Path.DirectorySeparatorChar);
            if (relative.Length == 0 || relative.Split(Path.DirectorySeparatorChar).Any(p => p == ".." || ExcludedDirectoryNames.Contains(p)))
            {
                continue;
            }

            string from = Path.Combine(repo, relative);
            string to = Path.Combine(folder.WorkPath, relative);
            if (!File.Exists(from))
            {
                continue;
            }

            long size = new FileInfo(from).Length;
            if (size > budget)
            {
                notes.Add($"Untracked files over the size limit were not copied (first: {relative}).");
                break;
            }

            budget -= size;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
            copied++;
        }

        if (copied > 0)
        {
            log?.Report($"Copied {copied} untracked file(s) into the sandbox.");
        }
    }

    internal async Task RemoveWorktreeAsync(string repo, string worktree, string noHooksPath, string? branch, CancellationToken ct)
    {
        Directory.CreateDirectory(noHooksPath);
        await GitAsync(Path.GetDirectoryName(worktree) ?? Path.GetTempPath(), ct, [.. SafeGitConfig(noHooksPath), "-C", repo, "worktree", "remove", "--force", "--force", worktree]).ConfigureAwait(false);
        await GitAsync(Path.GetDirectoryName(worktree) ?? Path.GetTempPath(), ct, [.. SafeGitConfig(noHooksPath), "-C", repo, "worktree", "prune"]).ConfigureAwait(false);
        if (branch is not null && branch.StartsWith(CommandAllowlist.WorkspaceBranchPrefix, StringComparison.Ordinal))
        {
            await GitAsync(Path.GetDirectoryName(worktree) ?? Path.GetTempPath(), ct, [.. SafeGitConfig(noHooksPath), "-C", repo, "branch", "-D", branch]).ConfigureAwait(false);
        }
    }

    internal Task<SandboxRunResult> GitAsync(string workingDirectory, CancellationToken ct, params string[] args)
    {
        Directory.CreateDirectory(workingDirectory);
        return _runner.RunAsync(new SandboxCommand("git", args, workingDirectory) { Timeout = GitTimeout, MaxOutputChars = 4_000_000 }, null, ct);
    }

    /// <summary>Repository hooks and fsmonitor would run the repository's own programs: point them at nothing.</summary>
    private static string[] SafeGitConfig(string noHooksPath) =>
        ["-c", "core.hooksPath=" + noHooksPath, "-c", "core.fsmonitor=false", "-c", "core.longpaths=true", "-c", "advice.detachedHead=false"];

    private static void CopySeeds(string source, string root, IsolatedWorkspaceOptions options, ref long budget, IProgress<string>? log, CancellationToken ct)
    {
        foreach (string seed in options.SeedFolders)
        {
            if (Path.IsPathRooted(seed) || seed.Split('\\', '/').Contains(".."))
            {
                continue;
            }

            string from = Path.Combine(source, seed);
            string to = Path.Combine(root, seed);
            if (!Directory.Exists(from) || Directory.Exists(to))
            {
                continue;
            }

            log?.Report($"Copying {seed} into the sandbox (dependencies are copied, never installed)…");
            FileCopy.CopyTree(from, to, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".cache" }, ref budget, ct);
        }
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no output";
}

/// <summary>What a workspace folder holds, for cleanup after a crash.</summary>
internal sealed record WorkspaceManifest(
    string Kind,
    string Source,
    string? Repository,
    string? Worktree,
    string? Branch,
    bool DeleteBranch,
    string Purpose,
    DateTimeOffset CreatedAt,
    int ProcessId);
