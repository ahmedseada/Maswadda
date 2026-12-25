using System.IO;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Tests.Validation;
using Xunit;

namespace Maswadda.Tests.Git;

/// <summary>The Git window's git, on throwaway repositories.</summary>
public sealed class GitRepositoryTests
{
    private const string Odd = "a dir/-x [1] 'q' ملف.txt";

    [Fact]
    public async Task Status_NamesEveryKindOfChange_WithOddNames()
    {
        using var repo = new GitSandbox();
        repo.Write("gone.txt", "gone\n");
        repo.Write("old name.txt", "one\ntwo\nthree\nfour\n");
        repo.Commit(Odd, "one\n", "first");
        repo.Write(Odd, "two\n");
        File.Delete(Path.Combine(repo.Path, "gone.txt"));
        repo.Git("mv", "old name.txt", "اسم جديد.txt");
        repo.Write("new/file.txt", "new\n");

        GitStatus status = await repo.StatusAsync();

        Assert.Equal("main", status.Branch);
        Assert.Equal([new GitFile("اسم جديد.txt", GitFileKind.Renamed, "old name.txt")], status.Staged);
        Assert.Equal(
            [new GitFile(Odd, GitFileKind.Modified), new GitFile("gone.txt", GitFileKind.Deleted), new GitFile("new/file.txt", GitFileKind.Untracked)],
            status.NotStaged.OrderBy(f => f.Path, StringComparer.Ordinal));
        Assert.Null(status.Ahead);
        Assert.Equal(status.Location.Root, (await repo.Repository.ReadStatusAsync(Path.Combine(repo.Path, "new"))).Value!.Location.Root); // from inside too
    }

    [Fact]
    public async Task StageAndUnstage_TakeOnlyTheNamedFiles_AndNeverChangeTheFolder()
    {
        using var repo = new GitSandbox();
        repo.Write("other.txt", "one\n");
        repo.Commit(Odd, "one\n", "first");
        repo.Write(Odd, "two\n");
        repo.Write("other.txt", "two\n");
        string root = repo.Path;

        Assert.Null(await repo.Repository.StageAsync(root, [new GitFile(Odd, GitFileKind.Modified)]));
        GitStatus staged = await repo.StatusAsync();
        Assert.Equal([Odd], staged.Staged.Select(f => f.Path));
        Assert.Equal(["other.txt"], staged.NotStaged.Select(f => f.Path));

        Assert.Null(await repo.Repository.UnstageAsync(staged, staged.Staged));
        GitStatus back = await repo.StatusAsync();
        Assert.Empty(back.Staged);
        Assert.Equal(2, back.NotStaged.Count);
        Assert.Equal("two\n", File.ReadAllText(Path.Combine(root, Odd)));

        // A name is never a pattern.
        Assert.NotNull(await repo.Repository.StageAsync(root, [new GitFile("*.txt", GitFileKind.Modified)]));
        Assert.Empty((await repo.StatusAsync()).Staged);
    }

    [Fact]
    public async Task ARenameAndADeletedFile_CanBeStagedAndUnstaged()
    {
        using var repo = new GitSandbox();
        repo.Write("a.txt", "one\ntwo\nthree\n");
        repo.Commit("b.txt", "b\n", "first");
        repo.Git("mv", "a.txt", "c.txt");
        File.Delete(Path.Combine(repo.Path, "b.txt"));

        GitStatus status = await repo.StatusAsync();
        Assert.Null(await repo.Repository.StageAsync(repo.Path, status.NotStaged));
        GitStatus all = await repo.StatusAsync();
        Assert.Equal([GitFileKind.Deleted, GitFileKind.Renamed], all.Staged.Select(f => f.Kind).Order());

        Assert.Null(await repo.Repository.UnstageAsync(all, all.Staged));
        Assert.Empty((await repo.StatusAsync()).Staged);
        Assert.True(File.Exists(Path.Combine(repo.Path, "c.txt")));
    }

    [Fact]
    public async Task Commit_TakesOnlyWhatIsStaged_AndKeepsTheMessageAsWritten()
    {
        using var repo = new GitSandbox();
        repo.Write("b.txt", "one\n");
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "staged\n");
        await repo.Repository.StageAsync(repo.Path, [new GitFile("a.txt", GitFileKind.Modified)]);
        repo.Write("a.txt", "later\n");
        repo.Write("b.txt", "two\n");
        const string message = "إصلاح \"$(whoami)\" `x`\n\n# not a comment\n-F --amend";

        GitResult<string> result = await repo.Repository.CommitAsync(repo.Path, message);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(message, repo.Git("log", "-1", "--format=%B").Trim());
        Assert.Equal("staged\n", repo.Git("show", "HEAD:a.txt"));
        Assert.Equal("one\n", repo.Git("show", "HEAD:b.txt"));
        Assert.Equal(["a.txt", "b.txt"], (await repo.StatusAsync()).NotStaged.Select(f => f.Path));
        Assert.Equal("2", repo.Git("rev-list", "--count", "HEAD").Trim());
        Assert.False((await repo.Repository.CommitAsync(repo.Path, "  \n")).IsSuccess);
    }

    [Fact]
    public async Task AFailingHook_AndAMissingIdentity_AreShownInTheirOwnWords()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        repo.Write(".git/hooks/pre-commit", "#!/bin/sh\necho 'The lint found 3 problems'\nexit 1\n");
        repo.Write("a.txt", "two\n");
        repo.Git("add", "a.txt");

        GitResult<string> refused = await repo.Repository.CommitAsync(repo.Path, "second");
        Assert.Contains("The lint found 3 problems", refused.Error, StringComparison.Ordinal);
        Assert.Equal(["a.txt"], (await repo.StatusAsync()).Staged.Select(f => f.Path)); // still staged

        File.Delete(Path.Combine(repo.Path, ".git/hooks/pre-commit"));
        repo.Git("config", "--unset", "user.email");
        repo.Git("config", "user.useConfigOnly", "true");
        GitResult<string> nobody = await repo.Repository.CommitAsync(repo.Path, "second");
        Assert.Contains("user.email", nobody.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyRepository_CanBeReadStagedUnstagedAndCommitted()
    {
        using var repo = new GitSandbox();
        GitStatus empty = await repo.StatusAsync();
        Assert.Null(empty.Head);
        Assert.Equal("main", empty.Branch);
        Assert.Empty((await repo.Repository.ReadLogAsync(empty, 0)).Value!);

        repo.Write("a.txt", "one\n");
        Assert.Null(await repo.Repository.StageAsync(repo.Path, (await repo.StatusAsync()).NotStaged));
        GitStatus staged = await repo.StatusAsync();
        Assert.Equal([new GitFile("a.txt", GitFileKind.Added)], staged.Staged);
        Assert.Contains((await repo.Repository.ReadDiffAsync(repo.Path, staged.Staged[0], isStaged: true)).Lines, l => l.Text == "one");

        Assert.Null(await repo.Repository.UnstageAsync(staged, staged.Staged));
        Assert.Equal([GitFileKind.Untracked], (await repo.StatusAsync()).NotStaged.Select(f => f.Kind));
        Assert.True(File.Exists(Path.Combine(repo.Path, "a.txt")));

        await repo.Repository.StageAsync(repo.Path, (await repo.StatusAsync()).NotStaged);
        Assert.True((await repo.Repository.CommitAsync(repo.Path, "first")).IsSuccess);
        GitStatus after = await repo.StatusAsync();
        GitCommit first = Assert.Single((await repo.Repository.ReadLogAsync(after, 0)).Value!);
        Assert.Equal([new GitFile("a.txt", GitFileKind.Added)], (await repo.Repository.ReadCommitFilesAsync(repo.Path, first)).Value);
    }

    [Fact]
    public async Task FoldersThatAreNotARepository_GetAClearAnswer()
    {
        using var folder = new GitSandbox(init: false);
        Assert.Equal("This folder is not in a git repository.", (await folder.Repository.ReadStatusAsync(folder.Path)).Error);
        Assert.Contains("not found", (await folder.Repository.ReadStatusAsync(Path.Combine(folder.Path, "no"))).Error, StringComparison.Ordinal);

        folder.Git("init", "-q", "--bare");
        Assert.Contains("bare", (await folder.Repository.ReadStatusAsync(folder.Path)).Error, StringComparison.Ordinal);

        var none = new GitRepository(new NoGit());
        Assert.Contains("Install Git", (await none.ReadStatusAsync(folder.Path)).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheHistory_HasAllBranches_Labels_Merges_AndPages()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        repo.Git("tag", "v1");
        repo.Git("switch", "-q", "-c", "feature/ميزة");
        repo.Commit("b.txt", "b\n", "on the branch\n\nMore about it.\nAnd more.");
        repo.Git("switch", "-q", "main");
        repo.Commit("a.txt", "two\n", "on main");
        repo.Git("merge", "-q", "--no-ff", "-m", "merge it", "feature/ميزة");
        repo.Git("switch", "-q", "-c", "side", "v1");
        repo.Commit("c.txt", "c\n", "not merged");
        repo.Git("switch", "-q", "main");

        GitStatus status = await repo.StatusAsync();
        IReadOnlyList<GitCommit> log = (await repo.Repository.ReadLogAsync(status, 0)).Value!;

        Assert.Equal(["first", "merge it", "not merged", "on main", "on the branch"], log.Select(c => c.Subject).Order(StringComparer.Ordinal));
        GitCommit merge = log.Single(c => c.Subject == "merge it");
        Assert.Equal(2, merge.Parents.Count);
        Assert.Equal([new GitLabel("main", GitLabelKind.CurrentBranch)], merge.Labels);
        GitCommit branch = log.Single(c => c.Subject == "on the branch");
        Assert.Equal([new GitLabel("feature/ميزة", GitLabelKind.Branch)], branch.Labels);
        Assert.Equal("More about it.\nAnd more.", branch.Body);
        Assert.Equal([new GitLabel("v1", GitLabelKind.Tag)], log.Single(c => c.Subject == "first").Labels);
        Assert.Equal(("Tests", 2026), (merge.Author, merge.Date.Year));
        Assert.Equal(log.Skip(2).Select(c => c.Hash), (await repo.Repository.ReadLogAsync(status, 2)).Value!.Select(c => c.Hash));
        Assert.True(log.Select(new CommitGraph().Add).Max(r => r.LaneCount) >= 2);

        // A merge shows what it brought into the branch.
        GitFile file = Assert.Single((await repo.Repository.ReadCommitFilesAsync(repo.Path, merge)).Value!);
        Assert.Equal(new GitFile("b.txt", GitFileKind.Added), file);
        Assert.Contains((await repo.Repository.ReadCommitDiffAsync(repo.Path, merge, file)).Lines, l => l is { Kind: GitDiffLineKind.Added, Text: "b", NewLine: 1 });
    }

    [Fact]
    public async Task ADetachedHead_IsInTheHistory_AndHasNoBranch()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        repo.Git("checkout", "-q", "--detach");
        repo.Commit("a.txt", "two\n", "alone");

        GitStatus status = await repo.StatusAsync();

        Assert.Null(status.Branch);
        GitCommit alone = (await repo.Repository.ReadLogAsync(status, 0)).Value![0];
        Assert.Equal("alone", alone.Subject);
        Assert.Equal([new GitLabel("HEAD", GitLabelKind.Head)], alone.Labels);
    }

    [Fact]
    public async Task AMergeWithAConflict_IsSeen_AndACommitFinishesIt()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        repo.Git("switch", "-q", "-c", "other");
        repo.Commit("a.txt", "theirs\n", "theirs");
        repo.Git("switch", "-q", "main");
        repo.Commit("a.txt", "ours\n", "ours");
        Assert.NotEqual(0, repo.TryGit("merge", "other").Code);

        GitStatus status = await repo.StatusAsync();
        GitFile file = Assert.Single(status.NotStaged);
        Assert.Equal((GitOperation.Merge, GitFileKind.Conflict), (status.Operation, file.Kind));
        Assert.True(await GitRepository.HasConflictMarksAsync(repo.Path, file));
        Assert.Contains((await repo.Repository.ReadDiffAsync(repo.Path, file, isStaged: false)).Lines, l => l.Text == "theirs");
        Assert.Equal("Merge branch 'other'", await GitRepository.ReadPreparedMessageAsync(status.Location));

        repo.Write("a.txt", "both\n");
        Assert.Null(await repo.Repository.StageAsync(repo.Path, [file]));
        Assert.True((await repo.Repository.CommitAsync(repo.Path, "merged")).IsSuccess);
        GitStatus after = await repo.StatusAsync();
        Assert.Equal(GitOperation.None, after.Operation);
        Assert.Equal(2, (await repo.Repository.ReadLogAsync(after, 0)).Value![0].Parents.Count);
    }

    [Fact]
    public async Task ALinkedWorktree_AndItsUpstream_AreRead()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        repo.Git("switch", "-q", "-c", "work");
        repo.Git("branch", "-q", "--set-upstream-to=main");
        repo.Commit("a.txt", "two\n", "second");
        GitStatus ahead = await repo.StatusAsync();
        Assert.Equal(("main", 1, 0), (ahead.Upstream, ahead.Ahead, ahead.Behind));

        repo.Git("worktree", "add", "-q", "linked", "main");
        GitStatus linked = (await repo.Repository.ReadStatusAsync(Path.Combine(repo.Path, "linked"))).Value!;
        Assert.Equal("main", linked.Branch);
        Assert.EndsWith("linked", linked.Location.Root, StringComparison.Ordinal);
        Assert.Equal(ahead.Location.GitFolder, linked.Location.CommonFolder);
        Assert.NotEqual(linked.Location.CommonFolder, linked.Location.GitFolder);
    }

    [Fact]
    public async Task Diffs_SplitStagedFromLater_AndSayWhatTheyCannotShow()
    {
        using var repo = new GitSandbox();
        repo.Write("picture.bin", "a\0b");
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "staged\n");
        repo.Git("add", "a.txt");
        repo.Write("a.txt", "later\n");
        repo.Write("picture.bin", "a\0c");
        repo.Write("empty.txt", string.Empty);
        var file = new GitFile("a.txt", GitFileKind.Modified);

        Assert.Equal(["one", "staged"], Changed(await repo.Repository.ReadDiffAsync(repo.Path, file, isStaged: true)));
        Assert.Equal(["staged", "later"], Changed(await repo.Repository.ReadDiffAsync(repo.Path, file, isStaged: false)));
        Assert.Contains("not a text file", (await repo.Repository.ReadDiffAsync(repo.Path, new GitFile("picture.bin", GitFileKind.Modified), false)).Note, StringComparison.Ordinal);
        Assert.Contains("empty", (await repo.Repository.ReadDiffAsync(repo.Path, new GitFile("empty.txt", GitFileKind.Untracked), false)).Note, StringComparison.Ordinal);

        repo.Write("long.txt", string.Join('\n', Enumerable.Range(0, GitParsers.MaxDiffLines + 10)));
        GitDiff cut = await repo.Repository.ReadDiffAsync(repo.Path, new GitFile("long.txt", GitFileKind.Untracked), false);
        Assert.Equal(GitParsers.MaxDiffLines, cut.Lines.Count);
        Assert.NotNull(cut.Note);

        static string[] Changed(GitDiff diff) => [.. diff.Lines.Where(l => l.Kind is GitDiffLineKind.Added or GitDiffLineKind.Removed).Select(l => l.Text)];
    }

    [Fact]
    public async Task ReadingNeverRunsWhatTheFolderAsksFor_AndLeavesNoLock()
    {
        using var repo = new GitSandbox();
        repo.Write(".gitattributes", "*.txt diff=evil\n");
        repo.Commit("a.txt", "one\n", "first");
        string trap = Path.Combine(repo.Path, "ran").Replace('\\', '/');
        repo.Git("config", "diff.evil.textconv", $"touch '{trap}'; cat");
        repo.Git("config", "diff.evil.command", $"touch '{trap}'");
        repo.Git("config", "diff.external", $"touch '{trap}'");
        repo.Git("config", "core.fsmonitor", $"touch '{trap}'");
        repo.Write("a.txt", "two\n");
        DateTime index = File.GetLastWriteTimeUtc(Path.Combine(repo.Path, ".git", "index"));

        GitStatus status = await repo.StatusAsync();
        await repo.Repository.ReadDiffAsync(repo.Path, status.NotStaged[0], false);
        GitCommit commit = (await repo.Repository.ReadLogAsync(status, 0)).Value![0];
        await repo.Repository.ReadCommitDiffAsync(repo.Path, commit, new GitFile("a.txt", GitFileKind.Added));

        Assert.False(File.Exists(trap));
        Assert.Equal(index, File.GetLastWriteTimeUtc(Path.Combine(repo.Path, ".git", "index")));
    }

    [Fact]
    public async Task KeyFiles_AreFoundByNameAndByContent()
    {
        using var repo = new GitSandbox();
        repo.Write(".env", "A=1\n");
        repo.Write("notes.txt", "-----BEGIN RSA PRIVATE KEY-----\nabc\n-----END RSA PRIVATE KEY-----\n");
        repo.Write("plain.txt", "hello\n");

        IReadOnlyList<(GitFile File, string Reason)> found = await GitRepository.FindKeyFilesAsync(repo.Path, (await repo.StatusAsync()).NotStaged);

        Assert.Equal([".env", "notes.txt"], found.Select(f => f.File.Path).Order(StringComparer.Ordinal));
        Assert.All(found, f => Assert.NotEmpty(f.Reason));
    }

    [Fact]
    public async Task TheStagedChanges_ComeFromTheIndex_AndAreAlone()
    {
        using var repo = new GitSandbox();
        repo.Write("b.txt", "one\n");
        repo.Write("old.txt", "one\ntwo\nthree\nfour\nfive\n");
        repo.Commit("a.txt", "one\n", "first");
        repo.Write("a.txt", "staged\n");
        repo.Write(Odd, "new staged\n");
        repo.Write("key.pem", "secret\n");
        repo.Write("sneaky.txt", "-----BEGIN RSA PRIVATE KEY-----\nabc\n-----END RSA PRIVATE KEY-----\n");
        repo.Git("mv", "old.txt", "moved.txt");
        repo.Git("add", "-A");
        repo.Write("a.txt", "later\n");
        File.Delete(Path.Combine(repo.Path, Odd));
        repo.Write("b.txt", "not staged\n");

        FolderChanges changes = (await repo.Reader.ReadAsync(repo.Path, stagedOnly: true)).Value!;

        Assert.Equal([Odd, "a.txt", "moved.txt"], changes.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        string text = string.Join('\n', changes.Files.Select(f => f.Text));
        Assert.Contains("+staged", text, StringComparison.Ordinal);
        Assert.Contains("new staged", text, StringComparison.Ordinal);
        Assert.DoesNotContain("later", text, StringComparison.Ordinal);
        Assert.DoesNotContain("not staged", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.Ordinal);
        Assert.Equal(2, changes.NotRead.Count);

        repo.Git("reset", "-q");
        AiResult<FolderChanges> none = await repo.Reader.ReadAsync(repo.Path, stagedOnly: true);
        Assert.Equal("Nothing is staged in this folder.", none.Message);
        Assert.Contains((await repo.Reader.ReadAsync(repo.Path)).Value!.Files, f => f.Path == "b.txt"); // C9 as before
    }

    [Theory]
    [InlineData(true, "status", "--porcelain=v2")]
    [InlineData(true, "--no-pager", "-c", "core.fsmonitor=false", "diff", "--cached", "--", "--output=x")]
    [InlineData(true, "commit", "-F", "message.txt")]
    [InlineData(true, "restore", "--staged", "--pathspec-from-file=x", "--pathspec-file-nul")]
    [InlineData(false, "-c", "core.sshCommand=x", "status")]
    [InlineData(false, "diff", "--output=x")]
    [InlineData(false, "diff", "--ext-diff")]
    [InlineData(false, "commit", "-F", "message.txt", "--amend")]
    [InlineData(false, "commit", "-F", "message.txt", "--no-verify")]
    [InlineData(false, "commit", "-a", "-F", "x")]
    [InlineData(false, "restore", "--pathspec-from-file=x", "--pathspec-file-nul")]
    [InlineData(false, "restore", "--staged", "--worktree", "--pathspec-from-file=x", "--pathspec-file-nul")]
    [InlineData(false, "rm", "-r", "-f", "-q", "--pathspec-from-file=x", "--pathspec-file-nul")]
    [InlineData(false, "add", "-A")]
    [InlineData(false, "push")]
    [InlineData(false, "pull")]
    [InlineData(false, "fetch")]
    [InlineData(false, "checkout", "main")]
    [InlineData(false, "reset", "--hard")]
    [InlineData(false, "clean", "-fd")]
    [InlineData(false, "branch", "-D", "x")]
    [InlineData(false, "config", "user.name", "x")]
    [InlineData(true, "config", "--local", "--get", "remote.origin.url")]
    [InlineData(false, "config", "--get", "remote.origin.url")]
    [InlineData(false, "config", "--local", "--get", "user.email")]
    [InlineData(false, "config", "--local", "--get", "remote.origin.url", "x")]
    [InlineData(false, "config", "--local", "remote.origin.url", "x")]
    [InlineData(false, "config", "--list")]
    public void TheAllowlist_HasNothingThatPushesPullsOrThrowsAway(bool allowed, params string[] arguments)
    {
        CommandAllowlist list = GitPanelAllowlist.Create();
        Assert.Equal(allowed, list.Validate(new SandboxCommand("git", arguments, Path.GetTempPath()), out _) is null);
        Assert.NotNull(list.Validate(new SandboxCommand("dotnet", ["build"], Path.GetTempPath()), out _));
    }

    [Theory]
    [InlineData("src/a.cs", false, false)]
    [InlineData("src/bin/a.dll", false, null)]
    [InlineData("node_modules/x/a.js", false, null)]
    [InlineData(".git/index", false, false)]
    [InlineData(".git/index.lock", false, null)]
    [InlineData(".git/HEAD", false, true)]
    [InlineData(".git/refs/heads/main", false, true)]
    [InlineData(".git/objects/ab/cd", false, null)]
    [InlineData(".git", false, null)]
    [InlineData("refs/heads/main", true, true)]
    [InlineData("logs/HEAD", true, null)]
    public void TheWatcher_KnowsWhatAChangeMeans(string path, bool inGitFolder, bool? expected) =>
        Assert.Equal(expected, GitFolderWatcher.Meaning(path, inGitFolder));

    [Fact]
    public async Task TheWatcher_ReportsManyChangesOnce_AndNothingOfReading()
    {
        using var repo = new GitSandbox();
        repo.Commit("a.txt", "one\n", "first");
        GitStatus status = await repo.StatusAsync();
        await Task.Delay(200);
        var reports = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using var watcher = new GitFolderWatcher(status.Location, reports.Enqueue, TimeSpan.FromMilliseconds(300));

        await repo.StatusAsync();
        await Task.Delay(700);
        Assert.Empty(reports);

        for (int i = 0; i < 20; i++)
        {
            repo.Write($"file{i}.txt", "x");
        }

        await WaitFor(() => !reports.IsEmpty);
        await Task.Delay(700);
        Assert.Equal([false], reports);

        repo.Commit("a.txt", "two\n", "second");
        await WaitFor(() => reports.Contains(true));
    }

    internal static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    private sealed class NoGit : ISandboxedCommandRunner
    {
        public Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default) =>
            Task.FromResult(SandboxRunResult.Refused("git was not found"));
    }
}
