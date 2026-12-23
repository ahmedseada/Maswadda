using System.Diagnostics;
using System.Text;

namespace Maswadda.Infrastructure.StagedWriting;

/// <summary>Result of one git invocation.</summary>
public sealed record GitResult(int ExitCode, byte[] Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>
/// Runs the git command line without a window and without prompts. Read-only commands run with
/// GIT_OPTIONAL_LOCKS=0 so they never rewrite the user's index.
/// </summary>
// WAVE2-MERGE: L (code-validate) and E2 (repo command) share ONE sandbox execution core; fold this runner into it.
public sealed class GitCommandRunner
{
    private readonly string _gitExecutable;

    public GitCommandRunner(string gitExecutable = "git")
    {
        _gitExecutable = gitExecutable;
    }

    public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var startInfo = new ProcessStartInfo(_gitExecutable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        startInfo.Environment["GCM_INTERACTIVE"] = "never";

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new GitResult(-1, [], "git could not be started.");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new GitResult(-1, [], "git is not installed or not on PATH: " + ex.Message);
        }

        process.StandardInput.Close();
        using var output = new MemoryStream();
        Task copyOutput = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
        Task<string> readError = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await copyOutput.ConfigureAwait(false);
            string error = await readError.ConfigureAwait(false);
            return new GitResult(process.ExitCode, output.ToArray(), error.Trim());
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }

            throw;
        }
    }

    /// <summary>Splits NUL-separated output (from -z options) into entries.</summary>
    public static IReadOnlyList<string> SplitNul(byte[] output) =>
        Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
}
