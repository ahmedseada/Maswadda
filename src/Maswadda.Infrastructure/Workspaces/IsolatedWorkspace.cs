using System.Text;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Infrastructure.Workspaces;

/// <summary>One isolated workspace created by <see cref="IsolatedWorkspaceFactory"/>.</summary>
internal sealed class IsolatedWorkspace : IIsolatedWorkspace
{
    private readonly IsolatedWorkspaceFactory _factory;
    private readonly WorkspaceFolder _folder;
    private readonly string? _repository;
    private readonly string? _worktreeTop;
    private readonly bool _deleteBranch;
    private readonly Dictionary<string, FileStamp> _baseline;
    private int _disposed;

    public IsolatedWorkspace(
        IsolatedWorkspaceFactory factory,
        WorkspaceFolder folder,
        IsolatedWorkspaceKind kind,
        string sourceFolder,
        string rootPath,
        string? repository,
        string? worktreeTop,
        string? baseCommit,
        string? branchName,
        bool deleteBranch,
        IReadOnlyList<string> notes)
    {
        _factory = factory;
        _folder = folder;
        Kind = kind;
        SourceFolder = sourceFolder;
        RootPath = Path.GetFullPath(rootPath).TrimEnd('\\', '/');
        _repository = repository;
        _worktreeTop = worktreeTop is null ? null : Path.GetFullPath(worktreeTop).TrimEnd('\\', '/');
        BaseCommit = baseCommit;
        BranchName = branchName;
        _deleteBranch = deleteBranch;
        Notes = notes;
        _baseline = Snapshot(RootPath);
    }

    public string Id => _folder.Id;
    public IsolatedWorkspaceKind Kind { get; }
    public string SourceFolder { get; }
    public string RootPath { get; }
    public string TempDirectory => _folder.TempPath;
    public string ArtifactsDirectory => _folder.ArtifactsPath;
    public string? BranchName { get; }
    public string? BaseCommit { get; }
    public IReadOnlyList<string> Notes { get; }

    public string MapToSource(string path)
    {
        if (Kind == IsolatedWorkspaceKind.Empty || string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        try
        {
            string full = Path.GetFullPath(path);
            if (IsUnder(full, RootPath, out string relative))
            {
                return relative.Length == 0 ? SourceFolder : Path.Combine(SourceFolder, relative);
            }

            if (_worktreeTop is not null && _repository is not null && IsUnder(full, _worktreeTop, out string repoRelative))
            {
                return Path.Combine(_repository, repoRelative);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return path;
    }

    public async Task<string> WriteFileAsync(string relativePath, string content, CancellationToken ct = default)
    {
        string full = ResolveInside(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
        return full;
    }

    public Task<IReadOnlyList<WorkspaceFileChange>> GetChangesAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<WorkspaceFileChange>>(() =>
        {
            Dictionary<string, FileStamp> now = Snapshot(RootPath);
            var changes = new List<WorkspaceFileChange>();
            foreach ((string relative, FileStamp stamp) in now)
            {
                ct.ThrowIfCancellationRequested();
                if (!_baseline.TryGetValue(relative, out FileStamp before))
                {
                    changes.Add(new WorkspaceFileChange(relative, WorkspaceChangeKind.Added));
                }
                else if (before != stamp && !SameAsOriginal(relative))
                {
                    changes.Add(new WorkspaceFileChange(relative, WorkspaceChangeKind.Modified));
                }
            }

            changes.AddRange(_baseline.Keys.Where(k => !now.ContainsKey(k)).Select(k => new WorkspaceFileChange(k, WorkspaceChangeKind.Deleted)));
            return changes.OrderBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);

    public async Task<string> GetUnifiedDiffAsync(CancellationToken ct = default)
    {
        IReadOnlyList<WorkspaceFileChange> changes = await GetChangesAsync(ct).ConfigureAwait(false);
        var diff = new StringBuilder();
        foreach (WorkspaceFileChange change in changes)
        {
            string label = change.RelativePath.Replace('\\', '/');
            string workspaceFile = Path.Combine(RootPath, change.RelativePath);
            string? original = SourceFolder.Length == 0 ? null : Path.Combine(SourceFolder, change.RelativePath);
            switch (change.Kind)
            {
                case WorkspaceChangeKind.Added:
                    AppendWholeFile(diff, label, workspaceFile, added: true);
                    break;
                case WorkspaceChangeKind.Deleted:
                    if (original is not null && File.Exists(original))
                    {
                        AppendWholeFile(diff, label, original, added: false);
                    }
                    else
                    {
                        diff.Append("diff --git a/").Append(label).Append(" b/").Append(label).Append("\ndeleted file\n");
                    }

                    break;
                default:
                    if (original is null || !File.Exists(original))
                    {
                        AppendWholeFile(diff, label, workspaceFile, added: true);
                        break;
                    }

                    SandboxRunResult result = await _factory.GitAsync(_folder.Path, ct,
                        "diff", "--no-index", "--no-ext-diff", "--no-textconv", "--no-color", "--", original, workspaceFile).ConfigureAwait(false);
                    if (result.WasRefused || result.ExitCode is not (0 or 1))
                    {
                        diff.Append("diff --git a/").Append(label).Append(" b/").Append(label).Append('\n')
                            .Append("(no diff available: ").Append(result.Refusal ?? result.Output.Trim()).Append(")\n");
                    }
                    else
                    {
                        diff.Append(RelabelHeader(result.Output, label));
                    }

                    break;
            }
        }

        return diff.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (Kind == IsolatedWorkspaceKind.GitWorktree && _repository is not null && _worktreeTop is not null)
            {
                await _factory.RemoveWorktreeAsync(_repository, _worktreeTop, _folder.NoHooksPath, _deleteBranch ? BranchName : null, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Folder removal below still runs; startup cleanup prunes what is left.
        }

        await _folder.DeleteAsync(_factory.Logger).ConfigureAwait(false);
    }

    private string ResolveInside(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException($"'{relativePath}' must be a path relative to the workspace.", nameof(relativePath));
        }

        string full = Path.GetFullPath(Path.Combine(RootPath, relativePath));
        if (!IsUnder(full, RootPath, out string inner) || inner.Length == 0)
        {
            throw new ArgumentException($"'{relativePath}' points outside the workspace.", nameof(relativePath));
        }

        return full;
    }

    private bool SameAsOriginal(string relative)
    {
        if (SourceFolder.Length == 0)
        {
            return false;
        }

        try
        {
            string original = Path.Combine(SourceFolder, relative);
            string current = Path.Combine(RootPath, relative);
            var a = new FileInfo(original);
            var b = new FileInfo(current);
            if (!a.Exists || !b.Exists || a.Length != b.Length || a.Length > 32 * 1024 * 1024)
            {
                return false;
            }

            return File.ReadAllBytes(original).AsSpan().SequenceEqual(File.ReadAllBytes(current));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void AppendWholeFile(StringBuilder diff, string label, string file, bool added)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllText(file).Replace("\r\n", "\n").Split('\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lines = [];
        }

        if (lines.Length > 0 && lines[^1].Length == 0)
        {
            lines = lines[..^1];
        }

        diff.Append("diff --git a/").Append(label).Append(" b/").Append(label).Append('\n');
        diff.Append(added ? "new file\n--- /dev/null\n+++ b/" : "deleted file\n--- a/").Append(label).Append('\n');
        if (!added)
        {
            diff.Append("+++ /dev/null\n");
        }

        if (lines.Length == 0)
        {
            return;
        }

        diff.Append(added ? $"@@ -0,0 +1,{lines.Length} @@\n" : $"@@ -1,{lines.Length} +0,0 @@\n");
        char sign = added ? '+' : '-';
        foreach (string line in lines)
        {
            diff.Append(sign).Append(line).Append('\n');
        }
    }

    /// <summary>git diff --no-index names the absolute files; show them as a/&lt;relative&gt; b/&lt;relative&gt;.</summary>
    private static string RelabelHeader(string gitDiff, string label)
    {
        var result = new StringBuilder();
        bool inHeader = true;
        foreach (string line in gitDiff.Replace("\r\n", "\n").Split('\n'))
        {
            if (inHeader && line.StartsWith("@@", StringComparison.Ordinal))
            {
                inHeader = false;
            }

            string output = !inHeader ? line
                : line.StartsWith("diff --git ", StringComparison.Ordinal) ? $"diff --git a/{label} b/{label}"
                : line.StartsWith("--- ", StringComparison.Ordinal) ? $"--- a/{label}"
                : line.StartsWith("+++ ", StringComparison.Ordinal) ? $"+++ b/{label}"
                : line;
            result.Append(output).Append('\n');
        }

        return result.ToString().TrimEnd('\n') + "\n";
    }

    private static bool IsUnder(string full, string root, out string relative)
    {
        relative = string.Empty;
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string prefix = root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        relative = full[prefix.Length..];
        return true;
    }

    private readonly record struct FileStamp(long Length, long LastWriteTicks);

    private static Dictionary<string, FileStamp> Snapshot(string root)
    {
        var stamps = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return stamps;
        }

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (FileSystemInfo entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (!IsolatedWorkspaceFactory.ExcludedDirectoryNames.Contains(entry.Name))
                    {
                        pending.Push(entry.FullName);
                    }
                }
                else if (entry is FileInfo file && !(file.Name == ".git" && dir.Equals(root, StringComparison.OrdinalIgnoreCase)))
                {
                    // The folder can still list the old size and time of a file that was just written.
                    file.Refresh();
                    if (!file.Exists)
                    {
                        continue;
                    }

                    stamps[Path.GetRelativePath(root, file.FullName)] = new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks);
                }
            }
        }

        return stamps;
    }
}
