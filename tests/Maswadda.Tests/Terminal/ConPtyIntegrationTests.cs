using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.App.Terminal;
using Maswadda.App.Terminal.Native;
using Xunit;

namespace Maswadda.Tests.Terminal;

/// <summary>Runs real shells on a Windows pseudo console (no window is shown).</summary>
[Trait("Category", "Integration")]
public sealed class ConPtyIntegrationTests
{
    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string CmdExe = Path.Combine(System32, "cmd.exe");
    private static readonly string PowerShellExe = Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe");

    [Fact]
    public void PseudoConsole_RunsCommandAndReportsExit()
    {
        var output = new StringBuilder();
        using var exited = new ManualResetEventSlim();
        int exitCode = -1;

        using PseudoConsoleProcess pty = PseudoConsoleProcess.Start($"\"{CmdExe}\" /c echo hello-conpty& exit 7", Path.GetTempPath(), 80, 25);
        pty.OutputReceived += (bytes, count) =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(bytes, 0, count));
            }
        };
        pty.Exited += code =>
        {
            exitCode = code;
            exited.Set();
        };
        pty.StartReading();

        Assert.True(exited.Wait(TimeSpan.FromSeconds(20)), "cmd did not exit");
        Assert.Equal(7, exitCode);
        Assert.True(SpinWait.SpinUntil(() => { lock (output) { return output.ToString().Contains("hello-conpty"); } }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Session_CmdPromptReportsWorkingDirectoryThroughConPty()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaConPty_{Guid.NewGuid():N}")).FullName;
        try
        {
            var profile = new ShellProfile(TerminalShellKind.Cmd, "Command Prompt", "CMD", CmdExe, string.Empty);
            using var session = new TerminalSession(profile, Path.GetTempPath(), new ConPtyTerminalFactory(), _ => null, 100, 30);
            session.Start();
            Assert.True(session.IsRunning);

            session.Write($"cd /d \"{folder}\"\r");

            Assert.True(
                SpinWait.SpinUntil(() => string.Equals(session.WorkingDirectory, folder, StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(20)),
                $"Working directory stayed '{session.WorkingDirectory}'. Screen:\n{session.Buffer.GetScreenText()}");
        }
        finally
        {
            TryDelete(folder);
        }
    }

    [Theory]
    [InlineData(TerminalShellKind.WindowsPowerShell)]
    [InlineData(TerminalShellKind.GitBash)]
    public void Session_ShellIntegrationTracksCd(TerminalShellKind kind)
    {
        ShellProfile? profile = new ShellProfileCatalog(new SystemShellEnvironment()).Find(kind);
        if (profile is null)
        {
            return; // shell not installed on this machine
        }

        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaCd_{Guid.NewGuid():N}")).FullName;
        try
        {
            using var session = new TerminalSession(profile, Path.GetTempPath(), new ConPtyTerminalFactory(), Environment.GetEnvironmentVariable, 120, 30);
            session.Start();
            string target = kind == TerminalShellKind.GitBash ? folder.Replace('\\', '/') : folder;
            session.Write($"cd \"{target}\"\r");

            Assert.True(
                SpinWait.SpinUntil(() => string.Equals(session.WorkingDirectory, folder, StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(30)),
                $"Working directory stayed '{session.WorkingDirectory}'. Screen:\n{session.Buffer.GetScreenText()}");
        }
        finally
        {
            TryDelete(folder);
        }
    }

    [Fact]
    public void Dispose_KillsShellAndProcessesItStarted()
    {
        var output = new StringBuilder();
        string command = $"\"{PowerShellExe}\" -NoLogo -NoProfile -NonInteractive -Command " +
                         "\"$p = Start-Process -FilePath ping.exe -ArgumentList '-n','120','127.0.0.1' -WindowStyle Hidden -PassThru; " +
                         "Write-Output ('CHILD=' + $p.Id + ';'); Start-Sleep -Seconds 120\"";

        PseudoConsoleProcess pty = PseudoConsoleProcess.Start(command, Path.GetTempPath(), 120, 30);
        int shellPid = pty.ProcessId;
        pty.OutputReceived += (bytes, count) =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(bytes, 0, count));
            }
        };
        pty.StartReading();

        int childPid = 0;
        bool started = SpinWait.SpinUntil(() =>
        {
            lock (output)
            {
                Match match = Regex.Match(output.ToString(), @"CHILD=(\d+);");
                if (match.Success)
                {
                    childPid = int.Parse(match.Groups[1].Value);
                }

                return match.Success;
            }
        }, TimeSpan.FromSeconds(30));

        try
        {
            Assert.True(started, "child process id was not printed: " + output);
            Assert.NotNull(pty.Job);
            Assert.True(pty.Job!.ActiveProcessCount >= 2, "shell and its child should both be in the job");
        }
        finally
        {
            pty.Dispose();
        }

        Assert.True(WaitForExit(shellPid, TimeSpan.FromSeconds(10)), "shell survived dispose");
        Assert.True(WaitForExit(childPid, TimeSpan.FromSeconds(10)), "child process survived dispose");
    }

    private static bool WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            return true; // already gone
        }
    }

    private static void TryDelete(string folder)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(200); // the shell may still hold the folder as its current directory
            }
        }
    }
}
