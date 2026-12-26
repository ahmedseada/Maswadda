using System.Text.Json;
using Maswadda.App.Validation;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Infrastructure.Workspaces;
using Xunit;

namespace Maswadda.Tests.Validation;

/// <summary>Temporary git worktrees and copies on throwaway repositories (skipped silently when git is missing).</summary>
[Trait("Category", "Integration")]
public sealed class IsolatedWorkspaceTests : IDisposable
{
    private readonly TempFolder _root = new("MswWs");
    private readonly TempFolder _repo = new("MswRepo");
    private readonly IsolatedWorkspaceFactory _factory;

    public IsolatedWorkspaceTests()
    {
        _factory = new IsolatedWorkspaceFactory(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false }, Path.Combine(_root.Path, "ws"));
    }

    public void Dispose()
    {
        _repo.Dispose();
        _root.Dispose();
    }

    private void CreateRepository()
    {
        TestGit.InitRepository(_repo.Path);
        _repo.Write(".gitignore", "bin/\n");
        _repo.Write("a.txt", "one\n");
        _repo.Write("src/b.cs", "class B {}\n");
        TestGit.CommitAll(_repo.Path);
        _repo.Write("a.txt", "two\n");              // uncommitted edit
        _repo.Write("c.txt", "untracked\n");        // untracked, not ignored
        _repo.Write("bin/out.dll", "binary");       // ignored
    }

    private Dictionary<string, string> SnapshotUserFolder() =>
        Directory.EnumerateFiles(_repo.Path, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))
            .ToDictionary(f => Path.GetRelativePath(_repo.Path, f), File.ReadAllText, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public async Task GitWorktree_MatchesWorkingCopy_NeverTouchesUserFolder_AndIsRemoved()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        CreateRepository();
        Dictionary<string, string> before = SnapshotUserFolder();

        string root;
        await using (IIsolatedWorkspace workspace = await _factory.CreateFromFolderAsync(_repo.Path))
        {
            root = workspace.RootPath;
            Assert.Equal(IsolatedWorkspaceKind.GitWorktree, workspace.Kind);
            Assert.NotNull(workspace.BaseCommit);
            Assert.Equal("two\n", File.ReadAllText(Path.Combine(root, "a.txt")));
            Assert.Equal("untracked\n", File.ReadAllText(Path.Combine(root, "c.txt")));
            Assert.False(File.Exists(Path.Combine(root, "bin", "out.dll")));
            Assert.Contains(Path.GetFileName(Path.GetDirectoryName(root)!), TestGit.Run(_repo.Path, "worktree", "list").Output);

            // Edits in the workspace show up as changes and a diff against the user's folder.
            await workspace.WriteFileAsync("src/new.cs", "class N {}\n");
            File.WriteAllText(Path.Combine(root, "src", "b.cs"), "class B { int x; }\n");
            Directory.CreateDirectory(Path.Combine(root, "obj"));
            File.WriteAllText(Path.Combine(root, "obj", "build.cache"), "ignored build output");

            IReadOnlyList<WorkspaceFileChange> changes = await workspace.GetChangesAsync();
            Assert.Equal(2, changes.Count);
            Assert.Contains(new WorkspaceFileChange(Path.Combine("src", "new.cs"), WorkspaceChangeKind.Added), changes);
            Assert.Contains(new WorkspaceFileChange(Path.Combine("src", "b.cs"), WorkspaceChangeKind.Modified), changes);

            string diff = await workspace.GetUnifiedDiffAsync();
            Assert.Contains("+++ b/src/b.cs", diff);
            Assert.Contains("+class B { int x; }", diff);
            Assert.Contains("+++ b/src/new.cs", diff);
            Assert.Equal(Path.Combine(_repo.Path, "src", "b.cs"), workspace.MapToSource(Path.Combine(root, "src", "b.cs")));
            await Assert.ThrowsAsync<ArgumentException>(() => workspace.WriteFileAsync(@"..\..\escape.txt", "x"));
        }

        Assert.False(Directory.Exists(root));
        Assert.DoesNotContain(Path.GetFileName(Path.GetDirectoryName(root)!), TestGit.Run(_repo.Path, "worktree", "list").Output);
        Assert.Equal(before, SnapshotUserFolder());
    }

    [Fact]
    public async Task GitWorktree_OnOwnBranch_DeletesTheBranchAfterwards()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        CreateRepository();
        await using (IIsolatedWorkspace workspace = await _factory.CreateFromFolderAsync(_repo.Path, new IsolatedWorkspaceOptions { BranchName = "maswadda/stage-test" }))
        {
            Assert.Equal("maswadda/stage-test", workspace.BranchName);
            Assert.Contains("maswadda/stage-test", TestGit.Run(_repo.Path, "branch", "--list").Output);
        }

        Assert.DoesNotContain("maswadda/stage-test", TestGit.Run(_repo.Path, "branch", "--list").Output);
        await Assert.ThrowsAsync<ArgumentException>(() => _factory.CreateFromFolderAsync(_repo.Path, new IsolatedWorkspaceOptions { BranchName = "main" }));
    }

    [Fact]
    public async Task PlainFolder_IsCopiedWithoutBuildOutputs()
    {
        _repo.Write("app.py", "print(1)\n");
        _repo.Write("__pycache__/app.cpython.pyc", "x");
        _repo.Write("node_modules/dep/index.js", "x");
        Dictionary<string, string> before = SnapshotUserFolder();

        await using IIsolatedWorkspace workspace = await _factory.CreateFromFolderAsync(_repo.Path, new IsolatedWorkspaceOptions { ForceCopy = true, SeedFolders = ["node_modules"] });

        Assert.Equal(IsolatedWorkspaceKind.Copy, workspace.Kind);
        Assert.True(File.Exists(Path.Combine(workspace.RootPath, "app.py")));
        Assert.False(Directory.Exists(Path.Combine(workspace.RootPath, "__pycache__")));
        Assert.True(File.Exists(Path.Combine(workspace.RootPath, "node_modules", "dep", "index.js")), "seed folder copied");
        Assert.Empty(await workspace.GetChangesAsync());
        Assert.Equal(before, SnapshotUserFolder());
    }

    [Fact]
    public async Task AChange_IsSeen_WhileTheFileIsStillOpen()
    {
        _repo.Write("a.txt", "one\ntwo\nthree\n");
        await using IIsolatedWorkspace workspace = await _factory.CreateFromFolderAsync(_repo.Path);

        // The list of a folder keeps the old size and time until the last program has closed the file.
        await using FileStream open = new(Path.Combine(workspace.RootPath, "a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        open.SetLength(0);
        await open.WriteAsync("one\n2\nthree\n"u8.ToArray());
        await open.FlushAsync();

        Assert.Equal([new WorkspaceFileChange("a.txt", WorkspaceChangeKind.Modified)], await workspace.GetChangesAsync());
    }

    [Fact]
    public async Task StartupCleanup_RemovesCrashLeftovers_KeepsLiveWorkspaces()
    {
        if (!TestGit.IsAvailable)
        {
            return;
        }

        CreateRepository();
        await using IIsolatedWorkspace live = await _factory.CreateFromFolderAsync(_repo.Path);

        // A workspace whose process died: worktree registered, manifest written, no lock, older than the grace period.
        string dead = Path.Combine(_factory.RootDirectory, "deadbeef");
        string deadWork = Path.Combine(dead, "w");
        Directory.CreateDirectory(dead);
        Assert.Equal(0, TestGit.Run(_repo.Path, "worktree", "add", "--detach", deadWork, "HEAD").ExitCode);
        File.WriteAllText(Path.Combine(dead, "manifest.json"), JsonSerializer.Serialize(new
        {
            kind = "git",
            source = _repo.Path,
            repository = _repo.Path,
            worktree = deadWork,
            branch = (string?)null,
            deleteBranch = false,
            purpose = "test",
            createdAt = DateTimeOffset.Now.AddHours(-1),
            processId = 1
        }));
        Directory.SetCreationTimeUtc(dead, DateTime.UtcNow.AddHours(-1));

        int removed = await _factory.CleanupLeftoversAsync();

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(dead));
        Assert.DoesNotContain("deadbeef", TestGit.Run(_repo.Path, "worktree", "list").Output);
        Assert.True(Directory.Exists(live.RootPath), "a workspace in use must survive cleanup");
    }

    [Fact]
    public async Task EmptyWorkspace_ReportsWrittenFilesAsAdded()
    {
        await using IIsolatedWorkspace workspace = await _factory.CreateEmptyAsync("snippet");
        await workspace.WriteFileAsync("Snippet.cs", "class S {}");

        Assert.Equal(IsolatedWorkspaceKind.Empty, workspace.Kind);
        Assert.Equal(new[] { new WorkspaceFileChange("Snippet.cs", WorkspaceChangeKind.Added) }, await workspace.GetChangesAsync());
        Assert.True(Directory.Exists(workspace.TempDirectory));
        Assert.False(workspace.TempDirectory.StartsWith(workspace.RootPath, StringComparison.OrdinalIgnoreCase));
    }
}
