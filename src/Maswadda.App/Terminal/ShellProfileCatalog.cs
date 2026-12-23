using System.IO;

namespace Maswadda.App.Terminal;

/// <summary>
/// Detects the shells installed on this machine: Windows PowerShell, PowerShell 7 (pwsh) when installed,
/// Command Prompt, Git Bash (Git for Windows, found via registry, standard folders or PATH) and WSL
/// (when wsl.exe exists). Absent shells are simply not listed.
/// </summary>
public sealed class ShellProfileCatalog
{
    private const string GitForWindowsKey = @"SOFTWARE\GitForWindows";
    private const string PowerShellCoreVersionsKey = @"HKLM\SOFTWARE\Microsoft\PowerShellCore\InstalledVersions";

    private readonly IShellEnvironment _environment;
    private readonly object _gate = new();
    private IReadOnlyList<ShellProfile>? _profiles;

    public ShellProfileCatalog(IShellEnvironment environment)
    {
        _environment = environment;
    }

    /// <summary>The detected shells, in menu order (detected once, on first use).</summary>
    public IReadOnlyList<ShellProfile> Profiles
    {
        get
        {
            lock (_gate)
            {
                return _profiles ??= Detect();
            }
        }
    }

    /// <summary>The shell a new tab opens with when none is chosen.</summary>
    public ShellProfile? DefaultProfile => Profiles.Count > 0 ? Profiles[0] : null;

    public ShellProfile? Find(TerminalShellKind kind) => Profiles.FirstOrDefault(p => p.Kind == kind);

    public IReadOnlyList<ShellProfile> Detect()
    {
        var profiles = new List<ShellProfile>();
        string system = SystemDirectory();

        string? windowsPowerShell = FirstExisting(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
            ?? FindOnPath("powershell.exe");
        if (windowsPowerShell is not null)
        {
            profiles.Add(new ShellProfile(TerminalShellKind.WindowsPowerShell, "Windows PowerShell", "PowerShell", windowsPowerShell, "-NoLogo"));
        }

        string? pwsh = ResolvePwshPath();
        if (pwsh is not null)
        {
            profiles.Add(new ShellProfile(TerminalShellKind.PowerShellCore, "PowerShell 7 (pwsh)", "pwsh", pwsh, "-NoLogo"));
        }

        string? cmd = ResolveCmdPath(system);
        if (cmd is not null)
        {
            profiles.Add(new ShellProfile(TerminalShellKind.Cmd, "Command Prompt", "CMD", cmd, string.Empty));
        }

        string? gitBash = ResolveGitBashPath();
        if (gitBash is not null)
        {
            profiles.Add(new ShellProfile(TerminalShellKind.GitBash, "Git Bash", "Git Bash", gitBash, "--login -i"));
        }

        string? wsl = FirstExisting(Path.Combine(system, "wsl.exe"));
        if (wsl is not null)
        {
            profiles.Add(new ShellProfile(TerminalShellKind.Wsl, "WSL", "WSL", wsl, string.Empty));
        }

        return profiles;
    }

    /// <summary>PowerShell 7+: its install registry entries, the standard folders, PATH, dotnet tool and Store alias.</summary>
    public string? ResolvePwshPath()
    {
        foreach (string version in _environment.GetRegistrySubKeyNames(PowerShellCoreVersionsKey))
        {
            string? location = _environment.ReadRegistryString(PowerShellCoreVersionsKey + "\\" + version, "InstallLocation");
            if (!string.IsNullOrWhiteSpace(location) && FirstExisting(Path.Combine(location, "pwsh.exe")) is { } fromRegistry)
            {
                return fromRegistry;
            }
        }

        foreach (string programFiles in ProgramFilesFolders())
        {
            if (FirstExisting(
                    Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"),
                    Path.Combine(programFiles, "PowerShell", "7-preview", "pwsh.exe")) is { } installed)
            {
                return installed;
            }
        }

        if (FindOnPath("pwsh.exe") is { } onPath)
        {
            return onPath;
        }

        string profile = _environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = _environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return FirstExisting(
            string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, ".dotnet", "tools", "pwsh.exe"),
            string.IsNullOrEmpty(localAppData) ? null : Path.Combine(localAppData, "Microsoft", "WindowsApps", "pwsh.exe"));
    }

    /// <summary>
    /// Git Bash from Git for Windows: the GitForWindows registry InstallPath, the standard install folders, then
    /// PATH (git.exe in Git\cmd, Git\bin or Git\mingw64\bin, or a bash.exe that is not the System32 WSL launcher).
    /// Returns the <c>Git\bin\bash.exe</c> launcher, which sets up the MSYS environment.
    /// </summary>
    public string? ResolveGitBashPath()
    {
        var roots = new List<string>();
        foreach (string hive in new[] { "HKLM", "HKCU" })
        {
            if (_environment.ReadRegistryString(hive + "\\" + GitForWindowsKey, "InstallPath") is { } installPath)
            {
                roots.Add(installPath);
            }
        }

        foreach (string programFiles in ProgramFilesFolders())
        {
            roots.Add(Path.Combine(programFiles, "Git"));
        }

        string localAppData = _environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "Programs", "Git"));
        }

        foreach (string root in roots)
        {
            if (FirstExisting(Path.Combine(root, "bin", "bash.exe")) is { } bash)
            {
                return bash;
            }
        }

        foreach (string dir in PathDirectories())
        {
            if (_environment.FileExists(Path.Combine(dir, "git.exe")))
            {
                // ...\Git\cmd, ...\Git\bin or ...\Git\mingw64\bin
                string? parent = Path.GetDirectoryName(dir);
                string? grandParent = parent is null ? null : Path.GetDirectoryName(parent);
                if (FirstExisting(
                        parent is null ? null : Path.Combine(parent, "bin", "bash.exe"),
                        grandParent is null ? null : Path.Combine(grandParent, "bin", "bash.exe")) is { } fromGit)
                {
                    return fromGit;
                }
            }

            string candidate = Path.Combine(dir, "bash.exe");
            if (_environment.FileExists(candidate) && !IsWindowsLauncherFolder(dir))
            {
                return candidate;
            }
        }

        return null;
    }

    private string? ResolveCmdPath(string system)
    {
        string? comSpec = _environment.GetEnvironmentVariable("ComSpec");
        return FirstExisting(comSpec, Path.Combine(system, "cmd.exe")) ?? FindOnPath("cmd.exe");
    }

    private string SystemDirectory()
    {
        string system = _environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!string.IsNullOrWhiteSpace(system))
        {
            return system;
        }

        string root = _environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        return Path.Combine(root, "System32");
    }

    private IEnumerable<string> ProgramFilesFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? folder in new[]
                 {
                     _environment.GetEnvironmentVariable("ProgramW6432"),
                     _environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     _environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                 })
        {
            if (!string.IsNullOrWhiteSpace(folder) && seen.Add(folder))
            {
                yield return folder;
            }
        }
    }

    private IEnumerable<string> PathDirectories()
    {
        string path = _environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string raw in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = raw.Trim('"');
            if (dir.Length > 0 && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            {
                yield return dir;
            }
        }
    }

    private string? FindOnPath(string fileName)
    {
        foreach (string dir in PathDirectories())
        {
            string candidate = Path.Combine(dir, fileName);
            if (_environment.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private string? FirstExisting(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && _environment.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>System32\bash.exe is the WSL launcher and WindowsApps holds Store aliases: neither is Git Bash.</summary>
    private static bool IsWindowsLauncherFolder(string dir) =>
        dir.TrimEnd('\\').EndsWith(@"\System32", StringComparison.OrdinalIgnoreCase) ||
        dir.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase);
}
