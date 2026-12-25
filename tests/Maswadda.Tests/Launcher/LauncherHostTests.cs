using System.Globalization;
using Maswadda.Application.Launcher;
using Maswadda.LauncherHost;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>The host program with real, harmless processes: cmd, ping and a tiny program of these tests. Nothing shows.</summary>
public sealed class LauncherHostTests : IAsyncLifetime
{
    private const string LongPing = "ping -n 60 127.0.0.1";
    private static readonly Dictionary<string, string> NoVariables = [];

    private readonly LauncherTestFolder _folder = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _folder.DisposeAsync();

    [Fact]
    public async Task Stop_EndsAChildOfAChild()
    {
        // cmd starts cmd, which starts ping.
        Guid run = await StartAsync(LauncherTestFolder.Cmd($"cmd /d /c {LongPing} & echo end"));
        await _folder.OutputAsync(run, "127.0.0.1");
        HostState state = _folder.State(run);
        List<(int Id, long Started, string Name)> family = Descendants(state.AppId);
        Assert.Contains(family, p => p.Name == "cmd");
        Assert.Contains(family, p => p.Name.Equals("ping", StringComparison.OrdinalIgnoreCase));

        await _folder.Processes.StopAsync(run);
        Assert.False(LauncherTestFolder.IsAlive(state.AppId, state.AppStarted));
        Assert.False(LauncherTestFolder.IsAlive(state.HostId, state.HostStarted));
        Assert.All(family, p => Assert.False(LauncherTestFolder.IsAlive(p.Id, p.Started), p.Name));
        LauncherRunState after = _folder.Processes.Read(run);
        Assert.Equal((LauncherOutcome.Stopped, (int?)null), (after.Outcome, after.ExitCode));
        Assert.NotNull(after.EndedAt);
    }

    [Fact]
    public async Task AFailedCommand_IsACrash_WithItsExitCode_AndAGoodOneIsNot()
    {
        Guid failed = await StartAsync(LauncherTestFolder.Cmd("echo broken & exit 7"));
        LauncherRunState end = await _folder.WaitAsync(failed, s => s.Outcome != LauncherOutcome.None);
        Assert.Equal((LauncherState.Crashed, LauncherOutcome.Crashed, (int?)7), (end.State, end.Outcome, end.ExitCode));
        Assert.Contains("broken", await _folder.OutputAsync(failed, "broken"), StringComparison.Ordinal);

        Guid good = await StartAsync(LauncherTestFolder.Cmd("exit 0"));
        end = await _folder.WaitAsync(good, s => s.Outcome != LauncherOutcome.None);
        Assert.Equal((LauncherState.Stopped, LauncherOutcome.Ended, (int?)0), (end.State, end.Outcome, end.ExitCode));

        LauncherStartResult missing = await _folder.Processes.StartAsync(Start(Guid.NewGuid(), Guid.NewGuid(), $"\"{Path.Combine(_folder.Work, "nothing.exe")}\""));
        Assert.False(missing.Ok);
        Assert.NotEmpty(missing.Problem!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheApp_OutlivesTheProgramThatStartedIt(bool starterIsInAJob)
    {
        Guid run = Guid.NewGuid();
        string command = $"{LauncherTestFolder.TestProgram} start \"{_folder.Options.DataDirectory}\" {run} {Guid.NewGuid()} \"cmd /d /c {LongPing}\" \"{_folder.Work}\"";

        // The second case is a Maswadda whose own job ends everything in it and lets nothing leave.
        using ProcessJob? job = starterIsInAJob ? ProcessJob.TryCreate(new ProcessJobOptions { AllowBreakaway = false }) : null;
        using (NativeProcess starter = NativeProcess.Start(new NativeStart(command, _folder.Work) { Job = job }))
        {
            Assert.True(starter.WaitForExit(60_000));
        }

        job?.Dispose();
        await Task.Delay(500);
        Assert.Contains("127.0.0.1", await _folder.OutputAsync(run, "127.0.0.1"), StringComparison.Ordinal);
        HostState state = _folder.State(run);
        Assert.True(LauncherTestFolder.IsAlive(state.AppId, state.AppStarted));
        Assert.Equal(LauncherOutcome.None, _folder.Processes.Read(run).Outcome);

        await _folder.Processes.StopAsync(run);
        Assert.False(LauncherTestFolder.IsAlive(state.AppId, state.AppStarted));
        Assert.Equal(LauncherOutcome.Stopped, _folder.Processes.Read(run).Outcome);
    }

    [Fact]
    public async Task AProcess_WithAnIdFromAnOldRun_IsNeverStopped()
    {
        using ProcessJob job = ProcessJob.TryCreate()!;
        using NativeProcess stranger = NativeProcess.Start(new NativeStart(LauncherTestFolder.Cmd(LongPing), _folder.Work) { Job = job });

        // A run whose host and app ended, and whose ids Windows gave to another program meanwhile.
        Guid run = Guid.NewGuid();
        Directory.CreateDirectory(_folder.Processes.RunFolder(run));
        HostFiles.WriteState(_folder.Processes.RunFolder(run), new HostState
        {
            HostId = stranger.Id, HostStarted = stranger.Started - 1, AppId = stranger.Id, AppStarted = stranger.Started - 1,
            Status = HostStatus.Ready, StartedAt = DateTimeOffset.UtcNow.AddHours(-1)
        });

        Assert.Equal(LauncherOutcome.Unknown, _folder.Processes.Read(run).Outcome);
        await _folder.Processes.StopAsync(run);
        Assert.True(LauncherTestFolder.IsAlive(stranger.Id, stranger.Started));
        job.Terminate();
        Assert.True(stranger.WaitForExit(5_000));
    }

    [Fact]
    public async Task ASecondStart_MakesNoSecondCopy_AndAfterAStopItStartsAgain()
    {
        Guid app = Guid.NewGuid();
        Guid first = await StartAsync(LauncherTestFolder.Cmd(LongPing), app);
        LauncherStartResult second = await _folder.Processes.StartAsync(Start(Guid.NewGuid(), app, LauncherTestFolder.Cmd(LongPing)));
        Assert.False(second.Ok);
        Assert.True(second.AlreadyRuns);
        Assert.Equal(LauncherOutcome.None, _folder.Processes.Read(first).Outcome);

        await _folder.Processes.StopAsync(first);
        await StartAsync(LauncherTestFolder.Cmd("exit 0"), app);
    }

    [Fact]
    public async Task WhenItsHostIsKilled_TheAppEndsToo()
    {
        Guid run = await StartAsync(LauncherTestFolder.Cmd(LongPing));
        HostState state = _folder.State(run);
        using NativeProcess app = NativeProcess.Find(state.AppId, state.AppStarted)!;
        using (NativeProcess host = NativeProcess.Find(state.HostId, state.HostStarted)!)
        {
            host.Kill();
            Assert.True(host.WaitForExit(5_000));
        }

        Assert.True(app.WaitForExit(5_000));
        Assert.Equal(LauncherOutcome.Unknown, _folder.Processes.Read(run).Outcome);
    }

    [Fact]
    public async Task ItIsUp_WhenALineSaysSo_OrItsPortAnswers()
    {
        Guid spoken = await StartAsync(LauncherTestFolder.Cmd($"echo Now listening on: http://localhost & {LongPing}"));
        await _folder.WaitAsync(spoken, s => s.State == LauncherState.Ready);

        string file = Path.Combine(_folder.Work, "port.txt");
        Guid listening = await StartAsync($"{LauncherTestFolder.TestProgram} port \"{file}\"");
        int port = await LauncherTestFolder.ReadNumberAsync(file);

        // An app on a port that another program already has: that answer says nothing about the app.
        Guid blocked = Guid.NewGuid();
        Assert.True((await _folder.Processes.StartAsync(Start(blocked, Guid.NewGuid(), LauncherTestFolder.Cmd(LongPing)) with { Port = port, ReadyTimeout = TimeSpan.FromSeconds(1) })).Ok);
        LauncherRunState state = await _folder.WaitAsync(blocked, s => s.State != LauncherState.Starting);
        Assert.Equal((LauncherState.Running, true), (state.State, state.PortWasTaken));
        Assert.Equal(LauncherOutcome.None, _folder.Processes.Read(listening).Outcome);

        // The app opens the port only after its start: then its answer counts. The first one frees the port for that.
        await _folder.Processes.StopAsync(listening);
        string script = _folder.AddFile("listen.ps1", $"$l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, {port.ToString(CultureInfo.InvariantCulture)}); $l.Start(); Start-Sleep 60");
        Guid late = Guid.NewGuid();
        Assert.True((await _folder.Processes.StartAsync(Start(late, Guid.NewGuid(), LauncherCommand.Create(new LauncherApp { Path = script }, null).CommandLine) with { Port = port })).Ok);
        await _folder.WaitAsync(late, s => s.State == LauncherState.Ready);
    }

    [Fact]
    public async Task LongOutput_KeepsItsNewestPart_InALimitedLog()
    {
        const int Count = 120_000;
        Guid run = await StartAsync($"{LauncherTestFolder.TestProgram} lines {Count}");
        await _folder.WaitAsync(run, s => s.Outcome == LauncherOutcome.Ended, 60);
        long size = Directory.EnumerateFiles(_folder.Processes.RunFolder(run), "*.log").Sum(f => new FileInfo(f).Length);
        Assert.InRange(size, 4L * 1024 * 1024, 9L * 1024 * 1024);

        string output = await _folder.OutputAsync(run, $"line {Count} ");
        string[] lines = output.Split('\n');
        Assert.StartsWith($"line {Count} ", lines[^1], StringComparison.Ordinal);

        // Nothing is lost where one part of the log goes on in the next. The first line can be cut.
        int[] numbers = [.. lines.Skip(1).Select(l => int.Parse(l.Split(' ')[1], CultureInfo.InvariantCulture))];
        Assert.Equal(Enumerable.Range(numbers[0], numbers.Length), numbers);
    }

    [Fact]
    public async Task ASecret_ReachesTheApp_ButNoFileOfTheRun()
    {
        const string Secret = "hunter2-correct-horse";
        Guid run = Guid.NewGuid();
        Assert.True((await _folder.Processes.StartAsync(Start(run, Guid.NewGuid(), $"{LauncherTestFolder.TestProgram} variable API_KEY") with { Variables = new Dictionary<string, string> { ["API_KEY"] = Secret } })).Ok);
        Assert.Contains($"API_KEY has {Secret.Length} characters", await _folder.OutputAsync(run, "API_KEY"), StringComparison.Ordinal);
        await _folder.WaitAsync(run, s => s.Outcome == LauncherOutcome.Ended);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(_folder.Options.DataDirectory, "Launcher"), "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(Secret, await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        }
    }

    private LauncherStart Start(Guid run, Guid app, string commandLine) => new(run, app, commandLine, _folder.Work, NoVariables, null, TimeSpan.FromSeconds(20));

    private async Task<Guid> StartAsync(string commandLine, Guid? app = null)
    {
        Guid run = Guid.NewGuid();
        LauncherStartResult result = await _folder.Processes.StartAsync(Start(run, app ?? Guid.NewGuid(), commandLine));
        Assert.True(result.Ok, result.Problem);
        return run;
    }

    /// <summary>The processes that this one started, and those that they started, asked from Windows with PowerShell.</summary>
    private static List<(int Id, long Started, string Name)> Descendants(int id)
    {
        using var query = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
            "-NoProfile -NonInteractive -Command \"Get-CimInstance Win32_Process | ForEach-Object { '{0} {1}' -f $_.ProcessId, $_.ParentProcessId }\"")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        ILookup<int, int> children = query.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().Split(' ')).Where(p => p.Length == 2)
            .ToLookup(p => int.Parse(p[1], CultureInfo.InvariantCulture), p => int.Parse(p[0], CultureInfo.InvariantCulture));
        List<(int, long, string)> found = [];
        var open = new Queue<int>([id]);
        while (open.TryDequeue(out int parent))
        {
            foreach (int child in children[parent])
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById(child);
                    found.Add((child, process.StartTime.ToFileTimeUtc(), process.ProcessName));
                    open.Enqueue(child);
                }
                catch (ArgumentException)
                {
                    // It has already ended.
                }
            }
        }

        return found;
    }
}
