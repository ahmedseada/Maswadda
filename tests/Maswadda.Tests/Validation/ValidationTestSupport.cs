using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Maswadda.Tests.Validation;

/// <summary>A temp folder deleted after the test (read-only flags cleared first, as git object files have them).</summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder(string prefix = "MswValidation")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}_{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Write(string relative, string content)
    {
        string full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(Path))
                {
                    return;
                }

                foreach (string file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }
}

/// <summary>Runs git directly for test setup (the code under test uses the sandbox runner).</summary>
public static class TestGit
{
    private static readonly Lazy<bool> Available = new(() =>
    {
        try
        {
            return Run(System.IO.Path.GetTempPath(), "--version").ExitCode == 0;
        }
        catch
        {
            return false;
        }
    });

    public static bool IsAvailable => Available.Value;

    public static (int ExitCode, string Output) Run(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(60_000);
        return (process.ExitCode, output);
    }

    public static void InitRepository(string directory)
    {
        Run(directory, "init", "-q");
        Run(directory, "config", "user.email", "tests@example.invalid");
        Run(directory, "config", "user.name", "Tests");
        Run(directory, "config", "core.autocrlf", "false");
    }

    public static void CommitAll(string directory, string message = "commit")
    {
        Run(directory, "add", "-A");
        (int code, string output) = Run(directory, "commit", "-q", "-m", message);
        if (code != 0)
        {
            throw new InvalidOperationException("git commit failed: " + output);
        }
    }
}
