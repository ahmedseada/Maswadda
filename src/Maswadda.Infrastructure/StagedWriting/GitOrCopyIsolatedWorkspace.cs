using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.StagedWriting;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.StagedWriting;

/// <summary>
/// <see cref="IIsolatedWorkspace"/> on disk under <c>&lt;data folder&gt;\Staging\&lt;id&gt;</c>. For a git repository it adds a
/// temporary <c>git worktree</c> on a new branch (<c>maswadda/staged-&lt;id&gt;</c>) and copies the folder's uncommitted and
/// untracked files over it, keeping their original bytes as the base snapshot; otherwise it makes a plain copy plus a base
/// copy. The source folder is only read (git commands that read it run with GIT_OPTIONAL_LOCKS=0).
/// </summary>
public sealed partial class GitOrCopyIsolatedWorkspace : IIsolatedWorkspace
{
    public const string BranchPrefix = "maswadda/staged-";
    public const long MaxCopyBytes = 400L * 1024 * 1024;
    public const int MaxCopyFiles = 30_000;
    public const long MaxOverlayBytes = 200L * 1024 * 1024;

    private const string RecordFileName = "workspace.json";
    private const string WorkFolderName = "work";
    private const string BaseFolderName = "base";

    private static readonly HashSet<string> CopySkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "__pycache__", ".venv", "TestResults"
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _stagingRoot;
    private readonly GitCommandRunner _git;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, WorkspaceRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]?> _baseCache = new(StringComparer.OrdinalIgnoreCase);

    public GitOrCopyIsolatedWorkspace(MaswaddaStorageOptions options, ILogger<GitOrCopyIsolatedWorkspace>? logger = null)
        : this(Path.Combine(options.DataDirectory, "Staging"), new GitCommandRunner(), logger)
    {
    }

    public GitOrCopyIsolatedWorkspace(string stagingRoot, GitCommandRunner git, ILogger? logger = null, Func<DateTimeOffset>? clock = null)
    {
        _stagingRoot = Path.GetFullPath(stagingRoot);
        _git = git;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The folder holding every workspace.</summary>
    public string StagingRoot => _stagingRoot;

    public async Task<IsolatedWorkspaceInfo> CreateAsync(
        string sourceFolder,
        IsolatedWorkspaceRequest request,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string source = Path.GetFullPath((sourceFolder ?? string.Empty).Trim().Trim('"'));
        if (!Directory.Exists(source))
        {
            throw new IsolatedWorkspaceException($"Folder not found: {source}");
        }

        if (IsUnder(source, _stagingRoot))
        {
            throw new IsolatedWorkspaceException("This folder is itself a staging copy. Pick the original folder.");
        }

        string id = Guid.NewGuid().ToString("N")[..8];
        string root = Path.Combine(_stagingRoot, id);
        string work = Path.Combine(root, WorkFolderName);
        Directory.CreateDirectory(root);

        progress?.Report("Looking for a git repository…");
        (string? top, string? head) = await FindRepositoryAsync(source, ct).ConfigureAwait(false);
        try
        {
            WorkspaceRecord record = top is not null && head is not null
                ? await CreateWorktreeAsync(id, source, top, head, root, work, request, progress, ct).ConfigureAwait(false)
                : await CreateCopyAsync(id, source, root, work, request, progress, ct).ConfigureAwait(false);
            await SaveRecordAsync(record, ct).ConfigureAwait(false);
            _records[id] = record;
            progress?.Report("Staging copy ready.");
            _logger.LogInformation("Created isolated workspace {Id} ({Kind}) for {Source} at {Work}.", id, record.Kind, source, work);
            return record.ToInfo();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Creating isolated workspace for {Source} failed; cleaning up.", source);
            await CleanupFailedCreateAsync(top, work, id, root).ConfigureAwait(false);
            if (ex is OperationCanceledException or IsolatedWorkspaceException)
            {
                throw;
            }

            throw new IsolatedWorkspaceException("Could not make the staging copy: " + ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<string>> ListChangedFilesAsync(IsolatedWorkspaceInfo workspace, CancellationToken ct = default)
    {
        WorkspaceRecord record = GetRecord(workspace);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (record.Kind == IsolatedWorkspaceKind.GitWorktree)
        {
            GitResult status = await _git.RunAsync(record.WorkFolder, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], ct).ConfigureAwait(false);
            if (!status.Succeeded)
            {
                throw new IsolatedWorkspaceException("git status failed in the staging copy: " + status.Error);
            }

            foreach (string path in ParsePorcelainPaths(status.Output))
            {
                candidates.Add(path);
            }

            if (record.BaseCommit is not null)
            {
                GitResult diff = await _git.RunAsync(record.WorkFolder, ["diff", "--name-only", "--no-renames", "-z", record.BaseCommit], ct).ConfigureAwait(false);
                if (diff.Succeeded)
                {
                    foreach (string path in GitCommandRunner.SplitNul(diff.Output))
                    {
                        candidates.Add(path);
                    }
                }
            }

            foreach (string path in record.Overlay.Keys)
            {
                candidates.Add(path);
            }
        }
        else
        {
            foreach (string path in EnumerateRelativeFiles(record.WorkFolder).Concat(EnumerateRelativeFiles(Path.Combine(record.RootFolder, BaseFolderName))))
            {
                candidates.Add(path);
            }
        }

        var changed = new List<string>();
        foreach (string path in candidates.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (StagedWritingSession.IsInternalPath(path))
            {
                continue;
            }

            string full = Path.Combine(record.WorkFolder, path.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(full))
            {
                continue; // a submodule or nested repository
            }

            byte[]? current = await FileBytes.ReadOrNullAsync(full, ct).ConfigureAwait(false);
            byte[]? original = await ReadBaseFileAsync(workspace, path, ct).ConfigureAwait(false);
            if (!FileBytes.SameContent(current, original))
            {
                changed.Add(path);
            }
        }

        return changed;
    }

    public async Task<byte[]?> ReadBaseFileAsync(IsolatedWorkspaceInfo workspace, string relativePath, CancellationToken ct = default)
    {
        WorkspaceRecord record = GetRecord(workspace);
        string path = relativePath.Replace('\\', '/').TrimStart('/');
        string cacheKey = record.Id + "|" + path;
        if (_baseCache.TryGetValue(cacheKey, out byte[]? cached))
        {
            return cached;
        }

        byte[]? bytes;
        if (record.Kind == IsolatedWorkspaceKind.FolderCopy)
        {
            bytes = await FileBytes.ReadOrNullAsync(StagedWritingSession.ResolveInside(Path.Combine(record.RootFolder, BaseFolderName), path), ct).ConfigureAwait(false);
        }
        else if (record.Overlay.TryGetValue(path, out bool existed))
        {
            bytes = existed
                ? await FileBytes.ReadOrNullAsync(StagedWritingSession.ResolveInside(Path.Combine(record.RootFolder, BaseFolderName), path), ct).ConfigureAwait(false)
                : null;
        }
        else
        {
            string treePath = ActualCasing(record.WorkFolder, path) ?? path;
            GitResult show = await _git.RunAsync(record.WorkFolder, ["cat-file", "--filters", $"{record.BaseCommit}:{treePath}"], ct).ConfigureAwait(false);
            bytes = show.Succeeded ? show.Output : null;
        }

        _baseCache[cacheKey] = bytes;
        return bytes;
    }

    public async Task RemoveAsync(IsolatedWorkspaceInfo workspace, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        string root = Path.GetFullPath(workspace.RootFolder);
        if (!IsUnder(root, _stagingRoot) || string.Equals(root.TrimEnd('\\'), _stagingRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            throw new IsolatedWorkspaceException($"Refusing to remove {root}: it is not a staging copy.");
        }

        if (workspace.Kind == IsolatedWorkspaceKind.GitWorktree && Directory.Exists(workspace.SourceRoot))
        {
            GitResult remove = await _git.RunAsync(workspace.SourceRoot, ["worktree", "remove", "--force", workspace.WorkFolder], ct).ConfigureAwait(false);
            if (!remove.Succeeded)
            {
                _logger.LogInformation("git worktree remove failed for {Work}: {Error}; deleting the folder and pruning.", workspace.WorkFolder, remove.Error);
            }
        }

        try
        {
            DeleteDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IsolatedWorkspaceException(
                "Could not remove the staging copy because a program is still using it (close its terminal tab and editors, then try again): " + ex.Message, ex);
        }

        if (workspace.Kind == IsolatedWorkspaceKind.GitWorktree && Directory.Exists(workspace.SourceRoot))
        {
            await _git.RunAsync(workspace.SourceRoot, ["worktree", "prune"], ct).ConfigureAwait(false);
            if (workspace.BranchName is { } branch && branch.StartsWith(BranchPrefix, StringComparison.Ordinal))
            {
                GitResult deleteBranch = await _git.RunAsync(workspace.SourceRoot, ["branch", "-D", branch], ct).ConfigureAwait(false);
                if (!deleteBranch.Succeeded)
                {
                    _logger.LogInformation("Could not delete staging branch {Branch}: {Error}", branch, deleteBranch.Error);
                }
            }
        }

        _records.TryRemove(workspace.Id, out _);
        foreach (string key in _baseCache.Keys.Where(k => k.StartsWith(workspace.Id + "|", StringComparison.Ordinal)).ToList())
        {
            _baseCache.TryRemove(key, out _);
        }

        _logger.LogInformation("Removed isolated workspace {Id}.", workspace.Id);
    }

    public IReadOnlyList<IsolatedWorkspaceInfo> ListExisting()
    {
        if (!Directory.Exists(_stagingRoot))
        {
            return [];
        }

        var result = new List<IsolatedWorkspaceInfo>();
        foreach (string directory in Directory.EnumerateDirectories(_stagingRoot))
        {
            WorkspaceRecord? record = TryLoadRecord(Path.GetFileName(directory));
            if (record is not null)
            {
                result.Add(record.ToInfo());
            }
        }

        return result.OrderByDescending(r => r.CreatedAt).ToList();
    }

    // ------------------------------------------------------------------ creation

    private async Task<(string? Top, string? Head)> FindRepositoryAsync(string source, CancellationToken ct)
    {
        GitResult top = await _git.RunAsync(source, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        if (!top.Succeeded)
        {
            return (null, null);
        }

        string topLevel = Path.GetFullPath(top.Text.Trim().Replace('/', Path.DirectorySeparatorChar));
        GitResult head = await _git.RunAsync(topLevel, ["rev-parse", "--verify", "HEAD^{commit}"], ct).ConfigureAwait(false);
        return head.Succeeded ? (topLevel, head.Text.Trim()) : (null, null);
    }

    private async Task<WorkspaceRecord> CreateWorktreeAsync(
        string id,
        string source,
        string top,
        string head,
        string root,
        string work,
        IsolatedWorkspaceRequest request,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        string slug = Slug(request.Label);
        string branch = BranchPrefix + id + (slug.Length > 0 ? "-" + slug : string.Empty);

        progress?.Report($"Creating a git worktree on branch {branch}…");
        GitResult add = await _git.RunAsync(top, ["worktree", "add", "-b", branch, work, head], ct).ConfigureAwait(false);
        if (!add.Succeeded)
        {
            throw new IsolatedWorkspaceException("git worktree add failed: " + add.Error);
        }

        progress?.Report("Copying your uncommitted changes into the staging copy…");
        GitResult status = await _git.RunAsync(top, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], ct).ConfigureAwait(false);
        if (!status.Succeeded)
        {
            throw new IsolatedWorkspaceException("git status failed: " + status.Error);
        }

        var overlay = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string baseFolder = Path.Combine(root, BaseFolderName);
        long copied = 0;
        int skipped = 0;
        foreach (string path in ParsePorcelainPaths(status.Output))
        {
            ct.ThrowIfCancellationRequested();
            if (StagedWritingSession.IsInternalPath(path))
            {
                continue;
            }

            string sourceFile = StagedWritingSession.ResolveInside(top, path);
            string workFile = StagedWritingSession.ResolveInside(work, path);
            if (Directory.Exists(sourceFile))
            {
                continue; // submodule
            }

            if (request.SkipCredentialFiles && CredentialFileDetector.Detect(path) is not null)
            {
                skipped++;
                continue; // stays only in the user's folder; the worktree keeps the committed version, if any
            }

            if (File.Exists(sourceFile))
            {
                long length = new FileInfo(sourceFile).Length;
                copied += length;
                if (copied > MaxOverlayBytes)
                {
                    throw new IsolatedWorkspaceException(
                        $"The folder has more than {MaxOverlayBytes / (1024 * 1024)} MB of uncommitted changes. Commit or stash some of them, then try again.");
                }

                byte[] bytes = await File.ReadAllBytesAsync(sourceFile, ct).ConfigureAwait(false);
                await FileBytes.WriteAtomicAsync(workFile, bytes, ct).ConfigureAwait(false);
                await FileBytes.WriteAtomicAsync(StagedWritingSession.ResolveInside(baseFolder, path), bytes, ct).ConfigureAwait(false);
                overlay[path] = true;
            }
            else
            {
                if (File.Exists(workFile))
                {
                    File.Delete(workFile);
                }

                overlay[path] = false;
            }
        }

        if (skipped > 0)
        {
            progress?.Report($"Left {skipped} file(s) that look like credentials out of the staging copy.");
        }

        return new WorkspaceRecord(id, source, top, root, work, IsolatedWorkspaceKind.GitWorktree, branch, head, _clock(), request.Purpose, overlay);
    }

    private async Task<WorkspaceRecord> CreateCopyAsync(
        string id,
        string source,
        string root,
        string work,
        IsolatedWorkspaceRequest request,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        progress?.Report("Not a git repository: making a plain copy…");
        var files = new List<string>();
        long total = 0;
        int skipped = 0;
        foreach (string relative in EnumerateRelativeFiles(source))
        {
            ct.ThrowIfCancellationRequested();
            if (request.SkipCredentialFiles && CredentialFileDetector.Detect(relative) is not null)
            {
                skipped++;
                continue;
            }

            files.Add(relative);
            total += new FileInfo(Path.Combine(source, relative)).Length;
            if (files.Count > MaxCopyFiles || total > MaxCopyBytes)
            {
                throw new IsolatedWorkspaceException(
                    $"The folder is too large to copy for staging (over {MaxCopyFiles:N0} files or {MaxCopyBytes / (1024 * 1024)} MB). Pick a smaller folder, or make it a git repository so a worktree can be used.");
            }
        }

        string baseFolder = Path.Combine(root, BaseFolderName);
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(baseFolder);
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string relative = files[i];
            string from = Path.Combine(source, relative);
            CopyFile(from, Path.Combine(work, relative));
            CopyFile(from, Path.Combine(baseFolder, relative));
            if (i % 200 == 0)
            {
                progress?.Report($"Copying files ({i + 1:N0} of {files.Count:N0})…");
            }
        }

        if (skipped > 0)
        {
            progress?.Report($"Left {skipped} file(s) that look like credentials out of the staging copy.");
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return new WorkspaceRecord(id, source, source, root, work, IsolatedWorkspaceKind.FolderCopy, null, null, _clock(), request.Purpose,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase));
    }

    private async Task CleanupFailedCreateAsync(string? top, string work, string id, string root)
    {
        try
        {
            if (top is not null)
            {
                await _git.RunAsync(top, ["worktree", "remove", "--force", work]).ConfigureAwait(false);
            }

            if (Directory.Exists(root))
            {
                DeleteDirectory(root);
            }

            if (top is not null)
            {
                await _git.RunAsync(top, ["worktree", "prune"]).ConfigureAwait(false);
                GitResult branches = await _git.RunAsync(top, ["branch", "--list", BranchPrefix + id + "*", "--format=%(refname:short)"]).ConfigureAwait(false);
                foreach (string branch in branches.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    await _git.RunAsync(top, ["branch", "-D", branch]).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cleanup after a failed staging copy left files behind in {Root}.", root);
        }
    }

    // ------------------------------------------------------------------ records

    private WorkspaceRecord GetRecord(IsolatedWorkspaceInfo workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return _records.TryGetValue(workspace.Id, out WorkspaceRecord? record)
            ? record
            : TryLoadRecord(workspace.Id) ?? throw new IsolatedWorkspaceException($"Staging copy {workspace.Id} no longer exists.");
    }

    private WorkspaceRecord? TryLoadRecord(string id)
    {
        try
        {
            string path = Path.Combine(_stagingRoot, id, RecordFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            WorkspaceRecord? record = JsonSerializer.Deserialize<WorkspaceRecord>(File.ReadAllText(path), JsonOptions);
            if (record is null)
            {
                return null;
            }

            record = record with { Overlay = new Dictionary<string, bool>(record.Overlay, StringComparer.OrdinalIgnoreCase) };
            _records[id] = record;
            return record;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Unreadable staging record {Id}.", id);
            return null;
        }
    }

    private static async Task SaveRecordAsync(WorkspaceRecord record, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(record, JsonOptions);
        await FileBytes.WriteAtomicAsync(Path.Combine(record.RootFolder, RecordFileName), Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Paths from <c>git status --porcelain=v1 -z</c>, including both sides of renames.</summary>
    public static IReadOnlyList<string> ParsePorcelainPaths(byte[] output)
    {
        IReadOnlyList<string> tokens = GitCommandRunner.SplitNul(output);
        var paths = new List<string>();
        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (token.Length < 4)
            {
                continue;
            }

            string status = token[..2];
            paths.Add(token[3..]);
            if ((status.Contains('R') || status.Contains('C')) && i + 1 < tokens.Count)
            {
                paths.Add(tokens[++i]);
            }
        }

        return paths;
    }

    private static IEnumerable<string> EnumerateRelativeFiles(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string directory = stack.Pop();
            IEnumerable<string> files;
            IEnumerable<string> subdirectories;
            try
            {
                files = Directory.EnumerateFiles(directory).ToList();
                subdirectories = Directory.EnumerateDirectories(directory).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in files)
            {
                yield return Path.GetRelativePath(root, file).Replace('\\', '/');
            }

            foreach (string sub in subdirectories)
            {
                var info = new DirectoryInfo(sub);
                if (CopySkippedFolders.Contains(info.Name) || info.Name.Equals(".maswadda", StringComparison.OrdinalIgnoreCase)
                    || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                stack.Push(sub);
            }
        }
    }

    private static void CopyFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
        File.SetAttributes(to, File.GetAttributes(to) & ~FileAttributes.ReadOnly);
    }

    /// <summary>The path with each segment in its on-disk casing (git trees are case-sensitive); null when the file is missing.</summary>
    private static string? ActualCasing(string root, string relativePath)
    {
        string current = root;
        var parts = new List<string>();
        foreach (string segment in relativePath.Split('/'))
        {
            string? match = null;
            try
            {
                match = Directory.EnumerateFileSystemEntries(current)
                    .Select(Path.GetFileName)
                    .FirstOrDefault(name => string.Equals(name, segment, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            if (match is null)
            {
                return null;
            }

            parts.Add(match);
            current = Path.Combine(current, match);
        }

        return string.Join('/', parts);
    }

    private static bool IsUnder(string path, string root)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            FileAttributes attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }

        Directory.Delete(directory, recursive: true);
    }

    private static string Slug(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        string slug = NonSlug().Replace(label.Trim().ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 24 ? slug[..24].Trim('-') : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    private sealed record WorkspaceRecord(
        string Id,
        string SourceFolder,
        string SourceRoot,
        string RootFolder,
        string WorkFolder,
        IsolatedWorkspaceKind Kind,
        string? BranchName,
        string? BaseCommit,
        DateTimeOffset CreatedAt,
        string Purpose,
        Dictionary<string, bool> Overlay)
    {
        public IsolatedWorkspaceInfo ToInfo() =>
            new(Id, SourceFolder, SourceRoot, RootFolder, WorkFolder, Kind, BranchName, BaseCommit, CreatedAt, Purpose);
    }
}
