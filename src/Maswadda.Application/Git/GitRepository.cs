using System.Text;
using Maswadda.Application.Documents;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;

namespace Maswadda.Application.Git;

/// <summary>
/// A git repository for the Git window: its state, history and diffs, stage and unstage, and one commit. It never changes a
/// file of the folder, a branch other than by that commit, or anything on a server (<see cref="GitPanelAllowlist"/>).
/// </summary>
/// <param name="commands">A runner that checks <see cref="GitPanelAllowlist"/>.</param>
/// <param name="environment">Extra variables for git (tests keep the user's own git settings out with them).</param>
public sealed class GitRepository(ISandboxedCommandRunner commands, IReadOnlyDictionary<string, string>? environment = null)
{
    public const int PageSize = 200;

    private const int MaxOutput = 8_000_000;

    /// <summary>The state of the repository that holds <paramref name="folder"/>.</summary>
    public async Task<GitResult<GitStatus>> ReadStatusAsync(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
        {
            return GitResult.Fail<GitStatus>($"The folder was not found: {folder}");
        }

        GitResult<string> where = await ReadAsync(folder, ct, "rev-parse", "--show-toplevel", "--absolute-git-dir", "--git-common-dir").ConfigureAwait(false);
        string[] places = where.IsSuccess ? where.Value!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        if (places.Length != 3)
        {
            return GitResult.Fail<GitStatus>(where.Error ?? "Git did not say where the repository is.");
        }

        var location = new GitLocation(Path.GetFullPath(places[0]), Path.GetFullPath(places[1]), Path.GetFullPath(places[2], folder));
        GitResult<string> status = await ReadAsync(location.Root, ct, "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all").ConfigureAwait(false);
        return status.IsSuccess
            ? GitResult.Ok(GitParsers.Status(status.Value!, location, OperationOf(location.GitFolder)))
            : GitResult.Fail<GitStatus>(status.Error!);
    }

    /// <summary>The address of the remote "origin" as git keeps it. It can hold a user name or a token: clean it before showing or keeping it.</summary>
    public async Task<GitResult<string>> ReadOriginAsync(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder))
        {
            return GitResult.Fail<string>($"The folder was not found: {folder}");
        }

        GitResult<string> where = await ReadAsync(folder, ct, "rev-parse", "--git-dir").ConfigureAwait(false);
        if (!where.IsSuccess)
        {
            return where;
        }

        GitResult<string> origin = await ReadAsync(folder, ct, "config", "--local", "--get", "remote.origin.url").ConfigureAwait(false);
        return origin.IsSuccess && origin.Value!.Trim() is { Length: > 0 } address
            ? GitResult.Ok(address)
            : GitResult.Fail<string>("The repository of this folder has no remote called \"origin\".");
    }

    /// <summary>The next commits of all branches and tags, children before parents.</summary>
    public async Task<GitResult<IReadOnlyList<GitCommit>>> ReadLogAsync(GitStatus status, int skip, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        string[] from = status.Head is null ? [] : ["HEAD"];
        GitResult<string> log = await ReadAsync(
            status.Location.Root, ct,
            ["log", "-z", "--topo-order", "--decorate=full", "--no-color", "--encoding=UTF-8", $"--max-count={PageSize}", $"--skip={skip}", GitParsers.LogFormat, "--branches", "--remotes", "--tags", .. from, "--"]).ConfigureAwait(false);
        return log.IsSuccess ? GitResult.Ok(GitParsers.Log(log.Value!)) : GitResult.Fail<IReadOnlyList<GitCommit>>(log.Error!);
    }

    /// <summary>The files of a commit, compared with its first parent.</summary>
    public async Task<GitResult<IReadOnlyList<GitFile>>> ReadCommitFilesAsync(string root, GitCommit commit, CancellationToken ct = default)
    {
        GitResult<string> files = await ReadAsync(root, ct, [.. CommitDiff(commit), "-z", "--name-status", .. Trees(commit), "--"]).ConfigureAwait(false);
        return files.IsSuccess ? GitResult.Ok(GitParsers.NameStatus(files.Value!)) : GitResult.Fail<IReadOnlyList<GitFile>>(files.Error!);
    }

    /// <summary>What a commit changed in one file.</summary>
    public async Task<GitDiff> ReadCommitDiffAsync(string root, GitCommit commit, GitFile file, CancellationToken ct = default) =>
        ToDiff(await ReadAsync(root, ct, [.. CommitDiff(commit), "-p", "--no-color", .. Trees(commit), "--", .. PathsOf(file)]).ConfigureAwait(false));

    /// <summary>What is staged in one file, or what changed in it after that.</summary>
    public async Task<GitDiff> ReadDiffAsync(string root, GitFile file, bool isStaged, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Kind == GitFileKind.Untracked)
        {
            (string? text, string? problem) = await ReadFileAsync(Path.Combine(root, file.Path), ct).ConfigureAwait(false);
            return text is null ? new GitDiff([], $"The file is not shown: {problem}.") : GitParsers.NewFile(text);
        }

        string[] side = isStaged ? ["--cached"] : file.Kind == GitFileKind.Conflict ? ["--ours"] : [];
        GitDiff diff = ToDiff(await ReadAsync(root, ct, ["diff", .. side, "--find-renames", "--no-ext-diff", "--no-textconv", "--no-color", "--", .. PathsOf(file)]).ConfigureAwait(false));
        return file.Kind == GitFileKind.Conflict ? diff with { Note = "Both sides changed this file. Choose what stays in your editor, then stage it. Compared with your side here." } : diff;
    }

    /// <summary>The files among <paramref name="files"/> that usually hold keys or passwords, each with the reason.</summary>
    public static Task<IReadOnlyList<(GitFile File, string Reason)>> FindKeyFilesAsync(string root, IReadOnlyList<GitFile> files, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<(GitFile, string)>>(
            async () =>
            {
                var found = new List<(GitFile, string)>();
                foreach (GitFile file in files.Where(f => f.Kind != GitFileKind.Deleted))
                {
                    ct.ThrowIfCancellationRequested();
                    string? reason = CredentialFileDetector.Detect(file.Path);
                    if (reason is null && (await ReadFileAsync(Path.Combine(root, file.Path), ct).ConfigureAwait(false)).Text is { } text)
                    {
                        reason = CredentialFileDetector.Detect(file.Path, text);
                    }

                    if (reason is not null)
                    {
                        found.Add((file, reason));
                    }
                }

                return found;
            },
            ct);

    /// <summary>Puts the files as they are now into the next commit. The folder does not change. Null when it worked.</summary>
    public Task<string?> StageAsync(string root, IReadOnlyList<GitFile> files) => WithPathsAsync(root, files, "add", "-A");

    /// <summary>Takes the files out of the next commit again. The folder does not change. Null when it worked.</summary>
    public Task<string?> UnstageAsync(GitStatus status, IReadOnlyList<GitFile> files)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Head is null
            ? WithPathsAsync(status.Location.Root, files, "rm", "--cached", "-r", "-f", "-q") // there is no commit to go back to
            : WithPathsAsync(status.Location.Root, files, "restore", "--staged");
    }

    /// <summary>
    /// Commits what is staged, with the user's own git settings, hooks and signing. Not cancelled half way. The answer is in
    /// git's own words when it did not work.
    /// </summary>
    public async Task<GitResult<string>> CommitAsync(string root, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return GitResult.Fail<string>("Write a commit message first.");
        }

        string file = NewTempFile();
        try
        {
            await File.WriteAllTextAsync(file, message.ReplaceLineEndings("\n").Trim() + "\n", new UTF8Encoding(false)).ConfigureAwait(false);
            // The runner's "CI" is for test runs: the user's hooks run here as they do in a terminal.
            var own = new Dictionary<string, string>(environment ?? new Dictionary<string, string>()) { ["CI"] = string.Empty };
            if (Environment.GetEnvironmentVariable("SSH_AUTH_SOCK") is { Length: > 0 } agent)
            {
                own["SSH_AUTH_SOCK"] = agent; // for commits signed with an SSH key
            }

            SandboxRunResult result = await commands.RunAsync(
                new SandboxCommand("git", ["--no-pager", "commit", "-F", file], root) { Timeout = TimeSpan.FromMinutes(10), MaxOutputChars = 20_000, ExtraEnvironment = own }).ConfigureAwait(false);
            return result.Succeeded ? GitResult.Ok(result.Output.Trim()) : GitResult.Fail<string>(ErrorOf(result));
        }
        finally
        {
            DeleteQuietly(file);
        }
    }

    /// <summary>The message git prepared for the merge or cherry-pick that is in progress, or null.</summary>
    public static async Task<string?> ReadPreparedMessageAsync(GitLocation location, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(location);
        string? text = (await ReadFileAsync(Path.Combine(location.GitFolder, "MERGE_MSG"), ct).ConfigureAwait(false)).Text;
        string message = string.Join('\n', (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Where(l => !l.StartsWith('#'))).Trim();
        return message.Length == 0 ? null : message;
    }

    /// <summary>Whether the file still has the lines git puts around the two sides of a conflict.</summary>
    public static async Task<bool> HasConflictMarksAsync(string root, GitFile file, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        return (await ReadFileAsync(Path.Combine(root, file.Path), ct).ConfigureAwait(false)).Text is { } text
            && text.Split('\n').Any(l => l.StartsWith("<<<<<<< ", StringComparison.Ordinal) || l.StartsWith(">>>>>>> ", StringComparison.Ordinal));
    }

    private static string[] CommitDiff(GitCommit commit) =>
        ["diff-tree", "-r", "--find-renames", "--no-ext-diff", "--no-textconv", .. commit.Parents.Count == 0 ? new[] { "--root", "--no-commit-id" } : []];

    private static string[] Trees(GitCommit commit) => commit.Parents.Count == 0 ? [commit.Hash] : [commit.Parents[0], commit.Hash];

    private static string[] PathsOf(GitFile file) => file.OldPath is null ? [file.Path] : [file.OldPath, file.Path];

    private static GitDiff ToDiff(GitResult<string> answer) => answer.IsSuccess ? GitParsers.Diff(answer.Value!) : new GitDiff([], answer.Error);

    private static GitOperation OperationOf(string gitFolder)
    {
        bool Has(string name) => Path.Exists(Path.Combine(gitFolder, name));
        return Has("rebase-merge") || Has("rebase-apply") ? GitOperation.Rebase
            : Has("MERGE_HEAD") ? GitOperation.Merge
            : Has("CHERRY_PICK_HEAD") ? GitOperation.CherryPick
            : Has("REVERT_HEAD") ? GitOperation.Revert
            : GitOperation.None;
    }

    private static async Task<(string? Text, string? Problem)> ReadFileAsync(string path, CancellationToken ct)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return (null, "it is a folder, or it is gone");
            }

            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return (null, "it is a link to another file");
            }

            if (file.Length > FolderText.MaxFileBytes)
            {
                return (null, $"it is larger than {FolderText.MaxFileBytes / 1024} KB");
            }

            byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            return bytes.Contains((byte)0) ? (null, "it is not a text file") : (Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, "it could not be opened");
        }
    }

    // The names go through a file: any number of them fits, and none is read as an option or a pattern.
    private async Task<string?> WithPathsAsync(string root, IReadOnlyList<GitFile> files, params string[] verb)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            return null;
        }

        string list = NewTempFile();
        try
        {
            await File.WriteAllTextAsync(list, string.Join('\0', files.SelectMany(PathsOf).Distinct(StringComparer.Ordinal)), new UTF8Encoding(false)).ConfigureAwait(false);
            string[] arguments = ["--no-pager", "--literal-pathspecs", .. verb, $"--pathspec-from-file={list}", "--pathspec-file-nul"];
            SandboxRunResult result = await commands.RunAsync(
                new SandboxCommand("git", arguments, root) { Timeout = TimeSpan.FromMinutes(5), MaxOutputChars = 20_000, ExtraEnvironment = environment }).ConfigureAwait(false);
            return result.Succeeded ? null : ErrorOf(result);
        }
        finally
        {
            DeleteQuietly(list);
        }
    }

    private async Task<GitResult<string>> ReadAsync(string folder, CancellationToken ct, params string[] arguments)
    {
        var quiet = new Dictionary<string, string>(environment ?? new Dictionary<string, string>());
        foreach ((string name, string value) in GitOutput.Quiet)
        {
            quiet[name] = value;
        }

        var command = new SandboxCommand("git", [.. GitOutput.Safe, "--literal-pathspecs", "-c", "log.showSignature=false", .. arguments], folder)
        {
            Timeout = TimeSpan.FromMinutes(1),
            MaxOutputChars = MaxOutput,
            ExtraEnvironment = quiet
        };
        SandboxRunResult result = await commands.RunAsync(command, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return !result.Succeeded ? GitResult.Fail<string>(ErrorOf(result))
            : result.OutputTruncated ? GitResult.Fail<string>("This is too large to show here.")
            : GitResult.Ok(GitOutput.WithoutWarnings(result.Output));
    }

    private static string ErrorOf(SandboxRunResult result) =>
        result.WasRefused ? $"Git could not be started. Install Git and start Maswadda again. ({result.Refusal})"
        : result.TimedOut ? "Git took too long and was stopped."
        : result.Output.Contains("not a git repository", StringComparison.OrdinalIgnoreCase) ? "This folder is not in a git repository."
        : result.Output.Contains("must be run in a work tree", StringComparison.OrdinalIgnoreCase) ? "This repository has no files of its own to show (a bare repository, or its .git folder)."
        : result.Output.Trim() is { Length: > 0 } said ? said
        : $"Git stopped with code {result.ExitCode} and said nothing.";

    private static string NewTempFile() => Path.Combine(Path.GetTempPath(), $"maswadda-git-{Guid.NewGuid():N}.txt");

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows clears its temp folder.
        }
    }
}
