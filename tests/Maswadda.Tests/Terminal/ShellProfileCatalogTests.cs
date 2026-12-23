using Maswadda.App.Terminal;
using Xunit;

namespace Maswadda.Tests.Terminal;

[Trait("Category", "Terminal")]
public sealed class ShellProfileCatalogTests
{
    private const string System32 = @"C:\Windows\System32";
    private const string WindowsPowerShell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
    private const string Cmd = @"C:\Windows\System32\cmd.exe";

    [Fact]
    public void Detect_MinimalWindows_ListsPowerShellAndCmdOnly()
    {
        var env = new FakeShellEnvironment().WithFiles(WindowsPowerShell, Cmd);

        IReadOnlyList<ShellProfile> profiles = new ShellProfileCatalog(env).Detect();

        Assert.Equal(new[] { TerminalShellKind.WindowsPowerShell, TerminalShellKind.Cmd }, profiles.Select(p => p.Kind));
        Assert.Equal(WindowsPowerShell, profiles[0].ExecutablePath);
    }

    [Fact]
    public void Detect_EverythingInstalled_ListsShellsInMenuOrder()
    {
        var env = new FakeShellEnvironment().WithFiles(
            WindowsPowerShell,
            Cmd,
            @"C:\Program Files\PowerShell\7\pwsh.exe",
            @"C:\Program Files\Git\bin\bash.exe",
            @"C:\Windows\System32\wsl.exe");

        IReadOnlyList<ShellProfile> profiles = new ShellProfileCatalog(env).Detect();

        Assert.Equal(
            new[] { TerminalShellKind.WindowsPowerShell, TerminalShellKind.PowerShellCore, TerminalShellKind.Cmd, TerminalShellKind.GitBash, TerminalShellKind.Wsl },
            profiles.Select(p => p.Kind));
        Assert.Equal("--login -i", profiles.Single(p => p.Kind == TerminalShellKind.GitBash).Arguments);
    }

    [Fact]
    public void Detect_ComSpecIsPreferredForCmd()
    {
        var env = new FakeShellEnvironment().WithFiles(WindowsPowerShell, Cmd, @"D:\Tools\cmd.exe");
        env.Variables["ComSpec"] = @"D:\Tools\cmd.exe";

        ShellProfile cmd = new ShellProfileCatalog(env).Detect().Single(p => p.Kind == TerminalShellKind.Cmd);

        Assert.Equal(@"D:\Tools\cmd.exe", cmd.ExecutablePath);
    }

    [Fact]
    public void ResolveGitBashPath_UsesGitForWindowsRegistryInstallPath()
    {
        var env = new FakeShellEnvironment().WithFiles(@"E:\Apps\Git\bin\bash.exe");
        env.Registry[(@"HKLM\SOFTWARE\GitForWindows", "InstallPath")] = @"E:\Apps\Git";

        Assert.Equal(@"E:\Apps\Git\bin\bash.exe", new ShellProfileCatalog(env).ResolveGitBashPath());
    }

    [Theory]
    [InlineData(@"E:\PortableGit\cmd")]
    [InlineData(@"E:\PortableGit\mingw64\bin")]
    public void ResolveGitBashPath_DerivesInstallFromGitOnPath(string gitFolder)
    {
        var env = new FakeShellEnvironment().WithFiles(Path.Combine(gitFolder, "git.exe"), @"E:\PortableGit\bin\bash.exe");
        env.Variables["PATH"] = @"C:\Windows;" + gitFolder;

        Assert.Equal(@"E:\PortableGit\bin\bash.exe", new ShellProfileCatalog(env).ResolveGitBashPath());
    }

    [Fact]
    public void ResolveGitBashPath_IgnoresWslBashLauncherInSystem32()
    {
        var env = new FakeShellEnvironment().WithFiles(@"C:\Windows\System32\bash.exe");
        env.Variables["PATH"] = System32;

        Assert.Null(new ShellProfileCatalog(env).ResolveGitBashPath());
    }

    [Fact]
    public void Detect_NoGitAndNoWsl_HidesThoseProfiles()
    {
        var env = new FakeShellEnvironment().WithFiles(WindowsPowerShell, Cmd);
        env.Variables["PATH"] = System32;

        IReadOnlyList<ShellProfile> profiles = new ShellProfileCatalog(env).Detect();

        Assert.DoesNotContain(profiles, p => p.Kind is TerminalShellKind.GitBash or TerminalShellKind.Wsl);
    }

    [Fact]
    public void ResolvePwshPath_UsesInstalledVersionsRegistry()
    {
        var env = new FakeShellEnvironment().WithFiles(@"F:\PS7\pwsh.exe");
        const string key = @"HKLM\SOFTWARE\Microsoft\PowerShellCore\InstalledVersions";
        env.SubKeys[key] = ["{guid-1}"];
        env.Registry[(key + @"\{guid-1}", "InstallLocation")] = @"F:\PS7";

        Assert.Equal(@"F:\PS7\pwsh.exe", new ShellProfileCatalog(env).ResolvePwshPath());
    }

    [Fact]
    public void Profiles_DefaultProfileIsFirstDetected()
    {
        var env = new FakeShellEnvironment().WithFiles(WindowsPowerShell, Cmd);
        var catalog = new ShellProfileCatalog(env);

        Assert.Equal(TerminalShellKind.WindowsPowerShell, catalog.DefaultProfile?.Kind);
        Assert.NotNull(catalog.Find(TerminalShellKind.Cmd));
        Assert.Null(catalog.Find(TerminalShellKind.Wsl));
    }

    [Fact]
    public void BaseCommandLine_QuotesPathsWithSpaces()
    {
        var profile = new ShellProfile(TerminalShellKind.GitBash, "Git Bash", "Git Bash", @"C:\Program Files\Git\bin\bash.exe", "--login -i");

        Assert.Equal("\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i", profile.BaseCommandLine);
    }

    private sealed class FakeShellEnvironment : IShellEnvironment
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<(string Key, string Value), string> Registry { get; } = [];

        public Dictionary<string, string[]> SubKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public FakeShellEnvironment WithFiles(params string[] files)
        {
            foreach (string file in files)
            {
                _files.Add(file);
            }

            return this;
        }

        public bool FileExists(string path) => _files.Contains(path);

        public string? GetEnvironmentVariable(string name) => Variables.GetValueOrDefault(name);

        public string GetFolderPath(Environment.SpecialFolder folder) => folder switch
        {
            Environment.SpecialFolder.System => System32,
            Environment.SpecialFolder.ProgramFiles => @"C:\Program Files",
            Environment.SpecialFolder.ProgramFilesX86 => @"C:\Program Files (x86)",
            Environment.SpecialFolder.LocalApplicationData => @"C:\Users\me\AppData\Local",
            Environment.SpecialFolder.UserProfile => @"C:\Users\me",
            _ => string.Empty
        };

        public string? ReadRegistryString(string keyPath, string valueName) =>
            Registry.GetValueOrDefault((keyPath, valueName));

        public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath) =>
            SubKeys.GetValueOrDefault(keyPath) ?? [];
    }
}
