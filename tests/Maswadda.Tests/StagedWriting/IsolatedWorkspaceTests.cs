using Maswadda.Application.StagedWriting;
using Maswadda.Infrastructure.StagedWriting;
using Xunit;

namespace Maswadda.Tests.StagedWriting;

/// <summary>Runs the real git command line on throwaway repositories.</summary>
[Trait("Category", "Integration")]
public sealed class IsolatedWorkspaceTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task GitRepo_GetsAWorktreeOnANewBranch_WithUncommittedChanges_AndTheSourceIsUntouched()
    {
        _repo.Write("src/App.cs", "class App {}\n");
        _repo.Write("README.md", "readme\n");
        _repo.Commit("initial");
        _repo.Write("src/App.cs", "class App { /* dirty */ }\n");   // uncommitted change
        _repo.Write("notes/todo.txt", "untracked\n");                  // untracked file
        _repo.Write(".env", "SECRET=1\n");                             // credential-looking untracked file
        string statusBefore = _repo.Git("status", "--porcelain");
        GitOrCopyIsolatedWorkspace workspaces = _repo.CreateWorkspaces();

        IsolatedWorkspaceInfo info = await workspaces.CreateAsync(_repo.RepoFolder, new IsolatedWorkspaceRequest("test", "My Task!"));

        Assert.Equal(IsolatedWorkspaceKind.GitWorktree, info.Kind);
        Assert.StartsWith(GitOrCopyIsolatedWorkspace.BranchPrefix + info.Id + "-my-task", info.BranchName);
        Assert.Contains(info.BranchName!, _repo.Git("branch", "--list"));
        Assert.Equal("class App { /* dirty */ }\n", File.ReadAllText(Path.Combine(info.WorkFolder, "src", "App.cs")));
        Assert.True(File.Exists(Path.Combine(info.WorkFolder, "notes", "todo.txt")));
        Assert.False(File.Exists(Path.Combine(info.WorkFolder, ".env")), ".env must not be copied into the staging copy");
        Assert.Equal(statusBefore, _repo.Git("status", "--porcelain"));
        Assert.Equal("main", _repo.Git("rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Empty(await workspaces.ListChangedFilesAsync(info));
    }

    [Fact]
    public async Task ChangedFilesAndBaseContent_AreRelativeToTheMomentOfStaging()
    {
        _repo.Write("a.txt", "committed a\n");
        _repo.Write("b.txt", "committed b\n");
        _repo.Commit();
        _repo.Write("a.txt", "dirty a\n");
        GitOrCopyIsolatedWorkspace workspaces = _repo.CreateWorkspaces();
        IsolatedWorkspaceInfo info = await workspaces.CreateAsync(_repo.RepoFolder, new IsolatedWorkspaceRequest("test"));

        File.WriteAllText(Path.Combine(info.WorkFolder, "a.txt"), "staged a\n");
        File.WriteAllText(Path.Combine(info.WorkFolder, "new.txt"), "new\n");
        File.Delete(Path.Combine(info.WorkFolder, "b.txt"));
        Directory.CreateDirectory(Path.Combine(info.WorkFolder, ".maswadda"));
        File.WriteAllText(Path.Combine(info.WorkFolder, ".maswadda", "review.md"), "bundle");

        IReadOnlyList<string> changed = await workspaces.ListChangedFilesAsync(info);

        Assert.Equal(new[] { "a.txt", "b.txt", "new.txt" }, changed.OrderBy(p => p, StringComparer.Ordinal));
        Assert.Equal("dirty a\n", System.Text.Encoding.UTF8.GetString((await workspaces.ReadBaseFileAsync(info, "a.txt"))!));
        Assert.Equal("committed b\n", System.Text.Encoding.UTF8.GetString((await workspaces.ReadBaseFileAsync(info, "b.txt"))!));
        Assert.Null(await workspaces.ReadBaseFileAsync(info, "new.txt"));
        Assert.Equal("dirty a\n", _repo.Read("a.txt"));
    }

    [Fact]
    public async Task Remove_DeletesTheWorktreeFolderAndBranch_AndKeepsTheSource()
    {
        _repo.Write("a.txt", "a\n");
        _repo.Commit();
        GitOrCopyIsolatedWorkspace workspaces = _repo.CreateWorkspaces();
        IsolatedWorkspaceInfo info = await workspaces.CreateAsync(_repo.RepoFolder, new IsolatedWorkspaceRequest("test"));
        Assert.Single(workspaces.ListExisting());

        await workspaces.RemoveAsync(info);

        Assert.False(Directory.Exists(info.RootFolder));
        Assert.DoesNotContain(info.BranchName!, _repo.Git("branch", "--list"));
        Assert.DoesNotContain(info.WorkFolder.Replace('\\', '/'), _repo.Git("worktree", "list").Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(workspaces.ListExisting());
        Assert.Equal("a\n", _repo.Read("a.txt"));
    }

    [Fact]
    public async Task PlainFolder_IsCopied_AndBuildOutputIsSkipped()
    {
        using var plain = new TempRepo(initGit: false);
        plain.Write("main.py", "print(1)\n");
        plain.Write("bin/out.dll", "binary");
        GitOrCopyIsolatedWorkspace workspaces = plain.CreateWorkspaces();

        IsolatedWorkspaceInfo info = await workspaces.CreateAsync(plain.RepoFolder, new IsolatedWorkspaceRequest("test"));
        File.WriteAllText(Path.Combine(info.WorkFolder, "main.py"), "print(2)\n");

        Assert.Equal(IsolatedWorkspaceKind.FolderCopy, info.Kind);
        Assert.False(File.Exists(Path.Combine(info.WorkFolder, "bin", "out.dll")));
        Assert.Equal(new[] { "main.py" }, await workspaces.ListChangedFilesAsync(info));
        Assert.Equal("print(1)\n", System.Text.Encoding.UTF8.GetString((await workspaces.ReadBaseFileAsync(info, "main.py"))!));

        await workspaces.RemoveAsync(info);
        Assert.False(Directory.Exists(info.RootFolder));
        Assert.Equal("print(1)\n", plain.Read("main.py"));
    }

    [Fact]
    public async Task StagingAStagingCopy_IsRefused()
    {
        _repo.Write("a.txt", "a\n");
        _repo.Commit();
        GitOrCopyIsolatedWorkspace workspaces = _repo.CreateWorkspaces();
        IsolatedWorkspaceInfo info = await workspaces.CreateAsync(_repo.RepoFolder, new IsolatedWorkspaceRequest("test"));

        await Assert.ThrowsAsync<IsolatedWorkspaceException>(() => workspaces.CreateAsync(info.WorkFolder, new IsolatedWorkspaceRequest("again")));
    }
}
