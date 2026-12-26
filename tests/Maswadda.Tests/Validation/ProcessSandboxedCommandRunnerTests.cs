using System.Diagnostics;
using System.Runtime.InteropServices;
using Maswadda.App.Validation;
using Maswadda.Application.Validation;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Validation;

/// <summary>Runs real processes through the sandbox runner (PowerShell is allowlisted for these tests only).</summary>
[Trait("Category", "Integration")]
public sealed class ProcessSandboxedCommandRunnerTests
{
    private static readonly CommandAllowlist TestAllowlist = new([
        .. CommandAllowlist.DefaultRules(),
        new CommandAllowlist.Rule("powershell", _ => null),
        new CommandAllowlist.Rule("cmd", _ => null)
    ]);

    /// <summary>cmd.exe (child of the runner) running ping.exe (grandchild) for about two minutes.</summary>
    private static SandboxCommand CmdPing(string folder) => new("cmd", ["/c", "ping -n 120 127.0.0.1"], folder);

    /// <summary>
    /// ping.exe processes that are this test process's grandchildren (ping's parent is the cmd.exe the runner started), so
    /// pings that other test runs on the machine start at the same time are never counted.
    /// </summary>
    private static HashSet<int> PingProcessIds() =>
        Process.GetProcessesByName("PING")
            .Select(p => { using (p) { return p.Id; } })
            .Where(id => ParentOf(id) is int parent && ParentOf(parent) == Environment.ProcessId)
            .ToHashSet();

    private static int? ParentOf(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            var info = new ProcessBasicInformation();
            int status = NtQueryInformationProcess(process.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
            return status == 0 ? (int)info.InheritedFromUniqueProcessId : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info, int size, out int returned);

    /// <summary>Collects our grandchild ping.exe processes that appear while the command runs.</summary>
    private static Task<HashSet<int>> WatchNewPingsAsync(HashSet<int> before, CancellationToken stop, CancellationTokenSource? stopWhenFound = null) =>
        Task.Run(async () =>
        {
            var found = new HashSet<int>();
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (!stop.IsCancellationRequested && DateTime.UtcNow < deadline)
            {
                found.UnionWith(PingProcessIds().Where(id => !before.Contains(id)));
                if (found.Count > 0 && stopWhenFound is not null)
                {
                    await stopWhenFound.CancelAsync();
                    return found;
                }

                await Task.Delay(100);
            }

            return found;
        });

    private static SandboxCommand PowerShell(string script, string folder, TimeSpan? timeout = null) =>
        new("powershell", ["-NoProfile", "-NonInteractive", "-Command", script], folder) { Timeout = timeout ?? TimeSpan.FromSeconds(60) };

    [Fact]
    public async Task Timeout_KillsTheWholeProcessTree()
    {
        using var folder = new TempFolder();
        var time = new TimeByHand();
        var runner = new ProcessSandboxedCommandRunner(TestAllowlist) { Time = time };
        HashSet<int> before = PingProcessIds();
        using var found = new CancellationTokenSource();
        using CancellationTokenRegistration late = found.Token.Register(() => time.Pass(TimeSpan.FromSeconds(12))); // when the grandchild runs
        Task<HashSet<int>> watcher = WatchNewPingsAsync(before, CancellationToken.None, stopWhenFound: found);

        // cmd.exe (child) starts ping.exe (grandchild) that would run for two minutes.
        SandboxRunResult result = await runner.RunAsync(CmdPing(folder.Path) with { Timeout = TimeSpan.FromSeconds(12) });
        HashSet<int> grandchildren = await watcher;

        Assert.True(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.NotEmpty(grandchildren);
        Assert.All(grandchildren, pid => Assert.True(IsGone(pid), $"grandchild {pid} survived the timeout"));
    }

    [Fact]
    public async Task Cancel_KillsTheWholeProcessTree()
    {
        using var folder = new TempFolder();
        var runner = new ProcessSandboxedCommandRunner(TestAllowlist);
        HashSet<int> before = PingProcessIds();
        using var cts = new CancellationTokenSource();
        Task<HashSet<int>> watcher = WatchNewPingsAsync(before, CancellationToken.None, stopWhenFound: cts);

        SandboxRunResult result = await runner.RunAsync(CmdPing(folder.Path) with { Timeout = TimeSpan.FromSeconds(100) }, null, cts.Token);
        HashSet<int> grandchildren = await watcher;

        Assert.True(result.Cancelled);
        Assert.NotEmpty(grandchildren);
        Assert.All(grandchildren, pid => Assert.True(IsGone(pid), $"grandchild {pid} survived the cancel"));
        Assert.True(result.Duration < TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task ExitCodeOutputAndScrubbedEnvironment()
    {
        using var folder = new TempFolder();
        string temp = Directory.CreateDirectory(Path.Combine(folder.Path, "tmp")).FullName;
        Environment.SetEnvironmentVariable("MASWADDA_TEST_SECRET_TOKEN", "s3cr3t");
        try
        {
            var runner = new ProcessSandboxedCommandRunner(TestAllowlist);
            SandboxRunResult result = await runner.RunAsync(
                PowerShell("Write-Output ('V=' + $env:MASWADDA_TEST_SECRET_TOKEN + '|T=' + $env:TEMP + '|CI=' + $env:CI); exit 3", folder.Path) with { TempDirectory = temp });

            Assert.Equal(3, result.ExitCode);
            Assert.Contains($"V=|T={temp}|CI=true", result.Output);
            Assert.DoesNotContain("s3cr3t", result.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MASWADDA_TEST_SECRET_TOKEN", null);
        }
    }

    [Fact]
    public async Task OutputIsCappedKeepingTheNewestLines()
    {
        using var folder = new TempFolder();
        var runner = new ProcessSandboxedCommandRunner(TestAllowlist);

        SandboxRunResult result = await runner.RunAsync(new SandboxCommand("cmd", ["/c", "for /l %i in (1,1,3000) do @echo line %i"], folder.Path) { MaxOutputChars = 2000 });

        Assert.Equal(0, result.ExitCode);
        Assert.True(result.OutputTruncated);
        Assert.Contains("line 3000", result.Output);
        Assert.DoesNotContain("line 10\n", result.Output);
        Assert.True(result.Output.Length < 2200);
    }

    [Fact]
    public async Task NotAllowlistedCommandNeverStarts()
    {
        using var folder = new TempFolder();
        var runner = new ProcessSandboxedCommandRunner(CommandAllowlist.Default);

        SandboxRunResult result = await runner.RunAsync(new SandboxCommand("cmd", ["/c", "echo hi > pwned.txt"], folder.Path));

        Assert.True(result.WasRefused);
        Assert.Contains("allowlist", result.Refusal);
        Assert.False(File.Exists(Path.Combine(folder.Path, "pwned.txt")));
    }

    private static bool IsGone(int pid)
    {
        for (int i = 0; i < 40; i++)
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }
}
