using System.Text;
using Maswadda.Application.Documents;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;

namespace Maswadda.Application.CodeHelp;

/// <summary>
/// Reads what changed in a folder since its last commit (C9), with git commands that only read. Files that hold keys, files
/// that are not text and very large ones are named but not read.
/// </summary>
public sealed class FolderChangesReader(ISandboxedCommandRunner commands)
{
    /// <summary>More files than this are named, not read: each one is a question to the model.</summary>
    public const int MaxFiles = 60;

    private const int MaxOutput = 4_000_000;

    /// <param name="stagedOnly">Only what is staged for the next commit, as it is staged: later edits of the same files are not read.</param>
    public Task<AiResult<FolderChanges>> ReadAsync(string folder, IProgress<string>? progress = null, CancellationToken ct = default, bool stagedOnly = false) =>
        Directory.Exists(folder)
            ? Task.Run(() => ReadExistingAsync(folder, stagedOnly, progress, ct), ct)
            : Task.FromResult(AiResult<FolderChanges>.Fail($"The folder was not found: {folder}"));

    private async Task<AiResult<FolderChanges>> ReadExistingAsync(string folder, bool stagedOnly, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Reading the changes…");
        SandboxRunResult where = await GitAsync(folder, ct, "rev-parse", "--show-prefix").ConfigureAwait(false);
        if (where.WasRefused)
        {
            return AiResult<FolderChanges>.Fail($"Git could not be started, so the changes cannot be read. Install Git and start Maswadda again. ({where.Refusal})");
        }

        if (!where.Succeeded)
        {
            return AiResult<FolderChanges>.Fail(where.Output.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                ? "This folder is not in a git repository, so there is nothing to compare it with."
                : $"Git could not read this folder: {where.Output.Trim()}");
        }

        SandboxRunResult status = await GitAsync(folder, ct, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--", ".").ConfigureAwait(false);
        if (!status.Succeeded || status.OutputTruncated)
        {
            return AiResult<FolderChanges>.Fail(status.OutputTruncated ? "Too many files changed to list them." : $"Git could not list the changes: {status.Output.Trim()}");
        }

        string prefix = WithoutWarnings(where.Output).Trim();
        List<(string Path, FileChangeKind Kind, string? OldPath)> changed = Parse(WithoutWarnings(status.Output), prefix, stagedOnly);
        if (changed.Count == 0)
        {
            return AiResult<FolderChanges>.Fail(stagedOnly ? "Nothing is staged in this folder." : "There are no uncommitted changes in this folder.");
        }

        var files = new List<FileChange>();
        var notRead = new List<string>();
        foreach ((string path, FileChangeKind kind, string? oldPath) in changed)
        {
            ct.ThrowIfCancellationRequested();
            if (files.Count == MaxFiles)
            {
                notRead.Add($"{path}: only the first {MaxFiles} files are read");
                continue;
            }

            (FileChange? file, string? reason) = stagedOnly
                ? await ReadStagedAsync(folder, path, kind, oldPath, ct).ConfigureAwait(false)
                : await ReadFileAsync(folder, path, kind, oldPath, ct).ConfigureAwait(false);
            if (file is null)
            {
                notRead.Add($"{path}: {reason}");
            }
            else
            {
                files.Add(file);
            }
        }

        return files.Count == 0
            ? AiResult<FolderChanges>.Fail($"Nothing that changed can be read. {string.Join("; ", notRead)}.")
            : AiResult<FolderChanges>.Ok(new FolderChanges(files, notRead));
    }

    private async Task<(FileChange? File, string? NotRead)> ReadFileAsync(string folder, string path, FileChangeKind kind, string? oldPath, CancellationToken ct)
    {
        if (CredentialFileDetector.Detect(path) is { } secret)
        {
            return (null, secret);
        }

        if (kind == FileChangeKind.Deleted)
        {
            return (new FileChange(path, kind, string.Empty), null);
        }

        (string? text, string? problem) = await ReadTextAsync(Path.Combine(folder, path), ct).ConfigureAwait(false);
        if (text is null)
        {
            return (null, problem);
        }

        if (CredentialFileDetector.Detect(path, text) is { } key)
        {
            return (null, key);
        }

        if (kind == FileChangeKind.Added)
        {
            return (new FileChange(path, kind, text), null);
        }

        string[] paths = oldPath is null ? [path] : [oldPath, path];
        SandboxRunResult diff = await GitAsync(folder, ct, ["diff", "HEAD", "--find-renames", "--no-ext-diff", "--no-textconv", "--no-color", "--", .. paths]).ConfigureAwait(false);
        if (!diff.Succeeded || diff.OutputTruncated)
        {
            return (null, diff.OutputTruncated ? "the change is too large to read" : "git could not show the change");
        }

        string lines = WithoutWarnings(diff.Output);
        if (CredentialFileDetector.Detect(path, lines) is { } removedKey)
        {
            return (null, removedKey);
        }

        if (lines.Contains("\nBinary files ", StringComparison.Ordinal))
        {
            return (null, "not a text file");
        }

        int first = lines.IndexOf("\n@@", StringComparison.Ordinal); // what comes before are the file names again
        return (new FileChange(path, kind, first < 0 ? string.Empty : lines[(first + 1)..].TrimEnd(), oldPath), null);
    }

    // Everything comes from the index: the file on disk can differ, or be gone.
    private async Task<(FileChange? File, string? NotRead)> ReadStagedAsync(string folder, string path, FileChangeKind kind, string? oldPath, CancellationToken ct)
    {
        if (CredentialFileDetector.Detect(path) is { } secret)
        {
            return (null, secret);
        }

        if (kind == FileChangeKind.Deleted)
        {
            return (new FileChange(path, kind, string.Empty), null);
        }

        string[] paths = [.. new[] { oldPath, path }.Where(p => p is not null).Select(p => $":(literal){p}")];
        SandboxRunResult diff = await GitAsync(folder, ct, ["diff", "--cached", "--find-renames", "--no-ext-diff", "--no-textconv", "--no-color", "--", .. paths]).ConfigureAwait(false);
        if (!diff.Succeeded || diff.OutputTruncated)
        {
            return (null, diff.OutputTruncated ? "the change is too large to read" : "git could not show the change");
        }

        string lines = WithoutWarnings(diff.Output);
        if (CredentialFileDetector.Detect(path, lines) is { } key)
        {
            return (null, key);
        }

        if (lines.Contains("\nBinary files ", StringComparison.Ordinal))
        {
            return (null, "not a text file");
        }

        if (lines.Length > FolderText.MaxFileBytes)
        {
            return (null, $"larger than {FolderText.MaxFileBytes / 1024} KB");
        }

        int first = lines.IndexOf("\n@@", StringComparison.Ordinal);
        string text = first < 0 ? string.Empty : lines[(first + 1)..].TrimEnd('\n');
        if (kind == FileChangeKind.Added)
        {
            // A new file is read as its text, not as lines with a + each.
            text = string.Concat(text.Split('\n').Where(l => l.StartsWith('+')).Select(l => l[1..] + "\n"));
            if (CredentialFileDetector.Detect(path, text) is { } newKey)
            {
                return (null, newKey);
            }
        }

        return (new FileChange(path, kind, text, oldPath), null);
    }

    private static async Task<(string? Text, string? Problem)> ReadTextAsync(string path, CancellationToken ct)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return (null, "not a file");
            }

            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return (null, "a link to another file");
            }

            if (file.Length > FolderText.MaxFileBytes)
            {
                return (null, $"larger than {FolderText.MaxFileBytes / 1024} KB");
            }

            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            return bytes.Contains((byte)0) ? (null, "not a text file") : (Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, "it could not be opened");
        }
    }

    /// <summary>The files of "git status --porcelain=v1 -z": two letters and a path, and for a rename the old path after it.</summary>
    private static List<(string Path, FileChangeKind Kind, string? OldPath)> Parse(string status, string prefix, bool stagedOnly)
    {
        var found = new List<(string Path, FileChangeKind Kind, string? OldPath)>();
        string[] entries = status.Split('\0');
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i].Trim('\n', '\r');
            if (entry.Length < 4)
            {
                continue;
            }

            char index = entry[0];
            char folder = entry[1];
            string path = InFolder(entry[3..], prefix);
            string? oldPath = index is 'R' or 'C' && i + 1 < entries.Length ? InFolder(entries[++i].Trim('\n', '\r'), prefix) : null;
            if (stagedOnly)
            {
                if (index is not (' ' or '?' or 'U') && folder != 'U' && entry[..2] is not ("AA" or "DD"))
                {
                    FileChangeKind staged = index switch
                    {
                        'A' or 'C' => FileChangeKind.Added,
                        'D' => FileChangeKind.Deleted,
                        'R' => FileChangeKind.Renamed,
                        _ => FileChangeKind.Modified
                    };
                    found.Add((path, staged, staged == FileChangeKind.Renamed ? oldPath : null));
                }

                continue;
            }

            if (index == 'A' && folder == 'D')
            {
                continue; // added and deleted again
            }

            FileChangeKind kind = entry[..2] switch
            {
                "??" or "A " or "AM" => FileChangeKind.Added,
                _ when index == 'U' || folder == 'U' || entry[..2] is "AA" => FileChangeKind.Modified, // a merge that is not finished
                _ when index == 'D' || folder == 'D' => FileChangeKind.Deleted,
                _ when index == 'R' => FileChangeKind.Renamed,
                _ when index == 'C' => FileChangeKind.Added,
                _ => FileChangeKind.Modified
            };
            int before = found.FindIndex(f => f.Path == path);
            if (before >= 0)
            {
                found[before] = (path, FileChangeKind.Modified, null); // deleted for git, but there again
            }
            else
            {
                found.Add((path, kind, kind == FileChangeKind.Renamed ? oldPath : null));
            }
        }

        return found;
    }

    // Git writes the paths from the repository's top folder. A renamed file may come from outside this folder.
    private static string InFolder(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.Ordinal)
            ? path[prefix.Length..]
            : string.Concat(Enumerable.Repeat("../", prefix.Count(c => c == '/'))) + path;

    private static string WithoutWarnings(string output) => GitOutput.WithoutWarnings(output);

    private async Task<SandboxRunResult> GitAsync(string folder, CancellationToken ct, params string[] arguments)
    {
        var command = new SandboxCommand("git", [.. GitOutput.Safe, .. arguments], folder) { Timeout = TimeSpan.FromMinutes(1), MaxOutputChars = MaxOutput, ExtraEnvironment = GitOutput.Quiet };
        SandboxRunResult result = await commands.RunAsync(command, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }
}
