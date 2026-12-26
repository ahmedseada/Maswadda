using System.Diagnostics;
using System.IO;
using Maswadda.App.Validation;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Git;
using Maswadda.Application.Validation;
using Maswadda.Tests.Validation;

namespace Maswadda.Tests.Git;

/// <summary>A throwaway repository with its own identity. The git settings of the computer's user are never read.</summary>
internal sealed class GitSandbox : IDisposable
{
    private static readonly Dictionary<string, string> OwnSettings = new()
    {
        ["GIT_CONFIG_GLOBAL"] = "NUL", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CEILING_DIRECTORIES"] = System.IO.Path.GetTempPath()
    };

    private readonly TempFolder _folder = new("git");
    private int _minute;

    public GitSandbox(bool init = true)
    {
        if (init)
        {
            Git("init", "-q", "-b", "main");
            Git("config", "user.email", "tests@example.invalid");
            Git("config", "user.name", "Tests");
            Git("config", "core.autocrlf", "false");
        }
    }

    public string Path => _folder.Path;

    public GitRepository Repository { get; } = new(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create()) { RunsAtLowPriority = false }, OwnSettings);

    public FolderChangesReader Reader { get; } = new(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false });

    public void Write(string path, string text)
    {
        string file = System.IO.Path.Combine(Path, path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    /// <summary>Runs git in the repository and fails when git does.</summary>
    public string Git(params string[] arguments)
    {
        (int code, string output) = TryGit(arguments);
        return code == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {output}");
    }

    public (int Code, string Output) TryGit(params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = Path, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        foreach ((string name, string value) in OwnSettings)
        {
            start.Environment[name] = value;
        }

        // Each commit is a minute after the one before, so that the order in the history is known.
        start.Environment["GIT_AUTHOR_DATE"] = start.Environment["GIT_COMMITTER_DATE"] = $"2026-01-02T10:{++_minute % 60:00}:00+00:00";
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd() + errors.Result;
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    public void Commit(string path, string text, string message)
    {
        Write(path, text);
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public async Task<GitStatus> StatusAsync()
    {
        GitResult<GitStatus> status = await Repository.ReadStatusAsync(Path);
        return status.Value ?? throw new InvalidOperationException(status.Error);
    }

    public void Dispose() => _folder.Dispose();
}
