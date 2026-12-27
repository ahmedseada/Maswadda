using System.IO;
using System.Text;
using Maswadda.Application.Elements;

namespace Maswadda.App.Terminal;

/// <summary>
/// Windows' own ssh program and the names in the user's SSH settings. It installs nothing, and of the user's <c>.ssh</c> folder it
/// opens only the file <c>config</c>, when the user asks for the list.
/// </summary>
public sealed class SshClient
{
    public const string HowToAdd = "The SSH program of Windows is not on this PC. Add “OpenSSH Client” in Windows Settings › System › Optional features, then connect again.";

    private const int MaxSettings = 1_000_000;

    private readonly IShellEnvironment _environment;
    private readonly string? _program;
    private readonly string? _settings;

    public SshClient(IShellEnvironment environment)
        : this(environment, null, null)
    {
    }

    /// <summary>For tests: a pretend program and a made-up settings file.</summary>
    public SshClient(IShellEnvironment environment, string? program, string? settings) =>
        (_environment, _program, _settings) = (environment, program, settings);

    /// <summary>The program, or null when there is none. It asks the disk: call it in the background.</summary>
    public string? Find()
    {
        if (_program is not null)
        {
            return _environment.FileExists(_program) ? _program : null;
        }

        string windows = Path.Combine(_environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "OpenSSH", "ssh.exe");
        return _environment.FileExists(windows) ? windows
            : (_environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(f => f.Trim('"'))
                .Where(TerminalElementCore.IsFolder) // a full path on a drive: never the current folder or another computer
                .Select(f => Path.Combine(f, "ssh.exe"))
                .FirstOrDefault(_environment.FileExists);
    }

    /// <summary>The names of the user's saved servers; empty without a settings file.</summary>
    public Task<IReadOnlyList<string>> SavedServersAsync() => Task.Run<IReadOnlyList<string>>(() =>
    {
        string path = _settings ?? Path.Combine(_environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
        var file = new FileInfo(path);
        return file.Exists && file.Length <= MaxSettings ? SshSavedServers.Names(File.ReadLines(path)) : [];
    });

    /// <summary>How the terminal starts ssh. Windows gives a program one line, so the arguments are written in it exactly as programs read them; no shell sees it.</summary>
    public TerminalLaunchSpec Launch(string program, SshElementData filled) => new(
        CommandLine(program, SshElementCore.Arguments(filled)),
        _environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        new Dictionary<string, string> { ["SSH_ASKPASS_REQUIRE"] = "never" }); // ssh asks in the terminal, not through another program

    public static string CommandLine(string program, IEnumerable<string> arguments)
    {
        var line = new StringBuilder($"\"{program}\"");
        foreach (string argument in arguments)
        {
            line.Append(' ');
            if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
            {
                line.Append(argument);
                continue;
            }

            line.Append('"');
            int slashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }

                // Backslashes count only before a quote: there each is doubled, and the quote gets one of its own.
                line.Append('\\', c == '"' ? (slashes * 2) + 1 : slashes).Append(c);
                slashes = 0;
            }

            line.Append('\\', slashes * 2).Append('"');
        }

        return line.ToString();
    }
}
