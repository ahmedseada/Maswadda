using System.Text;
using Maswadda.App.Terminal;
using Xunit;

namespace Maswadda.Tests.Terminal;

[Trait("Category", "Terminal")]
public sealed class GitBranchAndPathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaTerminalTests_{Guid.NewGuid():N}");

    public GitBranchAndPathTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void TryGetBranch_FromNestedFolderOfRepository_ReturnsBranchName()
    {
        string repo = CreateRepository("repo", "ref: refs/heads/feature/terminal\n");
        string nested = Directory.CreateDirectory(Path.Combine(repo, "src", "deep")).FullName;

        Assert.Equal("feature/terminal", GitBranchResolver.TryGetBranch(nested));
        Assert.Equal(Path.Combine(repo, ".git"), GitBranchResolver.FindGitDirectory(nested));
    }

    [Fact]
    public void TryGetBranch_DetachedHead_ReturnsShortCommit()
    {
        string repo = CreateRepository("detached", "4397bf3a1c2d3e4f5a6b7c8d9e0f112233445566\n");

        Assert.Equal("4397bf3", GitBranchResolver.TryGetBranch(repo));
    }

    [Fact]
    public void TryGetBranch_LinkedWorktreeGitFile_FollowsGitDir()
    {
        string mainGit = Path.Combine(_root, "main", ".git", "worktrees", "wt1");
        Directory.CreateDirectory(mainGit);
        File.WriteAllText(Path.Combine(mainGit, "HEAD"), "ref: refs/heads/worktree-branch\n");
        string worktree = Directory.CreateDirectory(Path.Combine(_root, "wt1")).FullName;
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: ../main/.git/worktrees/wt1\n");

        Assert.Equal("worktree-branch", GitBranchResolver.TryGetBranch(worktree));
    }

    [Fact]
    public void TryGetBranch_OutsideRepository_ReturnsNull()
    {
        string plain = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;

        // Nothing under the test root is a repository (an enclosing one, e.g. a dotfiles repo in the
        // user profile, may legitimately be found above it).
        string? gitDir = GitBranchResolver.FindGitDirectory(plain);
        Assert.True(gitDir is null || !gitDir.StartsWith(_root, StringComparison.OrdinalIgnoreCase));
        Assert.Null(GitBranchResolver.TryGetBranch(null));
        Assert.Null(GitBranchResolver.TryGetBranch("   "));
    }

    [Theory]
    [InlineData("ref: refs/heads/main", "main")]
    [InlineData("ref: refs/remotes/origin/main", "refs/remotes/origin/main")]
    [InlineData("0123456789abcdef0123456789abcdef01234567", "0123456")]
    [InlineData("garbage", null)]
    [InlineData("", null)]
    public void ParseHead_HandlesRefsAndCommits(string head, string? expected) =>
        Assert.Equal(expected, GitBranchResolver.ParseHead(head));

    [Theory]
    [InlineData("\"C:\\Work\\Repo\"", @"C:\Work\Repo")]
    [InlineData("C:\\Work", @"C:\Work")]
    [InlineData("/c/Users/me", @"C:\Users\me")]
    [InlineData("/d", @"D:\")]
    [InlineData("/mnt/c/Projects/x", @"C:\Projects\x")]
    [InlineData("file://host/C:/Temp/My%20Dir", @"C:\Temp\My Dir")]
    [InlineData("file:///mnt/d/data", @"D:\data")]
    [InlineData("/home/me", null)]
    [InlineData("", null)]
    public void NormalizeReportedDirectory_MapsShellFormsToWindowsPaths(string raw, string? expected) =>
        Assert.Equal(expected, TerminalPaths.NormalizeReportedDirectory(raw));

    [Theory]
    [InlineData(@"C:\Work\Repo", "Repo")]
    [InlineData(@"C:\Work\Repo\", "Repo")]
    [InlineData(@"C:\", @"C:\")]
    public void LeafName_ReturnsLastFolder(string directory, string expected) =>
        Assert.Equal(expected, TerminalPaths.LeafName(directory));

    [Fact]
    public void ShellLaunchBuilder_PowerShell_WrapsPromptViaEncodedCommand()
    {
        var profile = new ShellProfile(TerminalShellKind.WindowsPowerShell, "Windows PowerShell", "PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "-NoLogo");

        TerminalLaunchSpec spec = ShellLaunchBuilder.Build(profile, @"C:\Work", _ => null);

        Assert.StartsWith(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoExit -EncodedCommand ", spec.CommandLine);
        string encoded = spec.CommandLine[(spec.CommandLine.LastIndexOf(' ') + 1)..];
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
        Assert.Contains("]9;9;", script);
        Assert.Contains("$global:__maswaddaPrompt", script);
        Assert.Equal(@"C:\Work", spec.WorkingDirectory);
        Assert.Null(spec.Environment);
    }

    [Fact]
    public void ShellLaunchBuilder_Cmd_ExtendsExistingPrompt()
    {
        var profile = new ShellProfile(TerminalShellKind.Cmd, "Command Prompt", "CMD", @"C:\Windows\System32\cmd.exe", string.Empty);

        TerminalLaunchSpec defaultPrompt = ShellLaunchBuilder.Build(profile, @"C:\", _ => null);
        TerminalLaunchSpec customPrompt = ShellLaunchBuilder.Build(profile, @"C:\", name => name == "PROMPT" ? "$T$G" : null);

        Assert.Equal(@"C:\Windows\System32\cmd.exe /K prompt $e]9;9;$P$e\$P$G", defaultPrompt.CommandLine);
        Assert.EndsWith(@"$e]9;9;$P$e\$T$G", customPrompt.CommandLine);
    }

    [Fact]
    public void ShellLaunchBuilder_GitBash_SetsPromptCommandEnvironment()
    {
        var profile = new ShellProfile(TerminalShellKind.GitBash, "Git Bash", "Git Bash", @"C:\Program Files\Git\bin\bash.exe", "--login -i");

        TerminalLaunchSpec spec = ShellLaunchBuilder.Build(profile, @"C:\", name => name == "PROMPT_COMMAND" ? "history -a" : null);

        Assert.Equal("\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i", spec.CommandLine);
        Assert.NotNull(spec.Environment);
        Assert.Equal(ShellLaunchBuilder.BashPromptCommand + "; history -a", spec.Environment!["PROMPT_COMMAND"]);
    }

    [Fact]
    public void ShellLaunchBuilder_WithoutIntegration_UsesBaseCommandLine()
    {
        var profile = new ShellProfile(TerminalShellKind.Wsl, "WSL", "WSL", @"C:\Windows\System32\wsl.exe", string.Empty);

        Assert.Equal(@"C:\Windows\System32\wsl.exe", ShellLaunchBuilder.Build(profile, @"C:\", _ => null).CommandLine);
    }

    [Fact]
    public void ResolveWorkingDirectory_FileUsesParentAndMissingFallsBackToHome()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        string file = Path.Combine(folder, "notes.txt");
        File.WriteAllText(file, "x");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Equal(folder, TerminalSessionService.ResolveWorkingDirectory(folder));
        Assert.Equal(folder, TerminalSessionService.ResolveWorkingDirectory(file));
        Assert.Equal(home, TerminalSessionService.ResolveWorkingDirectory(Path.Combine(_root, "nope")));
        Assert.Equal(home, TerminalSessionService.ResolveWorkingDirectory(null));
    }

    private string CreateRepository(string name, string head)
    {
        string repo = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        string gitDir = Directory.CreateDirectory(Path.Combine(repo, ".git")).FullName;
        File.WriteAllText(Path.Combine(gitDir, "HEAD"), head);
        return repo;
    }
}
