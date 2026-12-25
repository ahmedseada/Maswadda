using Maswadda.Application.Launcher;
using Maswadda.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>Starting, stopping and finding services again, with real processes, a real database and a real host program.</summary>
public sealed class LauncherRunnerTests : IAsyncLifetime
{
    private const string LongPing = "ping -n 60 127.0.0.1";

    private readonly LauncherTestFolder _folder = new();
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        _provider = new ServiceCollection().AddLogging().AddMaswaddaInfrastructure(_folder.Options).BuildServiceProvider();
        await _provider.InitializeMaswaddaStorageAsync();
        await Catalog.LoadAsync();
    }

    public async Task DisposeAsync()
    {
        await _folder.DisposeAsync();
        await _provider.DisposeAsync();
    }

    private LauncherCatalog Catalog => _provider.GetRequiredService<LauncherCatalog>();

    private LauncherRunner Runner => _provider.GetRequiredService<LauncherRunner>();

    [Fact]
    public async Task ALaunch_WaitsUntilTheOneBeforeIsUp_AndSkipsWhatRunsAlready()
    {
        // The second one writes whether the first had come up before it.
        string mark = Path.Combine(_folder.Work, "up.txt");
        LauncherApp first = await AddAsync("First", $"{LongPing.Replace("60", "3", StringComparison.Ordinal)} >nul & echo x>\"{mark}\" & echo Now listening on: x & {LongPing}");
        LauncherApp second = await AddAsync("Second", $"if exist \"{mark}\" (echo in order) else (echo too early)");
        LauncherLaunchResult result = await Runner.LaunchAsync([new(first.Id), new(second.Id)], Guid.Empty);
        Assert.Equal((2, false), (result.Started, result.WasCancelled));
        Assert.Empty(result.Problems);
        Assert.Equal(LauncherState.Ready, Runner.StatusOf(first.Id).State);
        await UntilAsync(() => !Runner.StatusOf(second.Id).IsAlive);
        Assert.Contains("in order", await _folder.OutputAsync(Runner.StatusOf(second.Id).Run!.Id, "o"), StringComparison.Ordinal);

        Guid run = Runner.StatusOf(first.Id).Run!.Id;
        Assert.Equal(1, (await Runner.LaunchAsync([new(first.Id), new(second.Id)], Guid.Empty)).Started);
        Assert.Null(await Runner.StartAsync(first.Id, Guid.Empty));
        Assert.Equal(run, Runner.StatusOf(first.Id).Run!.Id);

        // An edit waits for the next start.
        Assert.False(Runner.StatusOf(first.Id).NeedsRestart);
        await Catalog.SaveAppAsync(first with { StartCommand = LongPing });
        Assert.True(Runner.StatusOf(first.Id).NeedsRestart);
        Assert.Empty(await Runner.StopAllAsync([first.Id, second.Id]));
        Assert.Equal((LauncherState.Stopped, LauncherOutcome.Stopped), (Runner.StatusOf(first.Id).State, Runner.StatusOf(first.Id).Run!.Outcome));
    }

    [Fact]
    public async Task ALaterMaswadda_FindsWhatRuns_AndHowTheRestEnded()
    {
        LauncherApp server = await AddAsync("Server", LongPing);
        LauncherApp failing = await AddAsync("Failing", "ping -n 3 127.0.0.1 >nul & exit 7");
        Assert.Null(await Runner.StartAsync(server.Id, Guid.Empty));
        Assert.Null(await Runner.StartAsync(failing.Id, Guid.Empty));
        Guid run = Runner.StatusOf(server.Id).Run!.Id;
        Guid failed = Runner.StatusOf(failing.Id).Run!.Id;
        await _provider.DisposeAsync(); // this Maswadda is gone
        await _folder.WaitAsync(failed, s => s.Outcome != LauncherOutcome.None);

        await InitializeAsync();
        await Runner.LoadAsync();
        Assert.Equal((true, run), (Runner.StatusOf(server.Id).IsAlive, Runner.StatusOf(server.Id).Run!.Id));
        LauncherAppStatus crash = Runner.StatusOf(failing.Id);
        Assert.Equal((LauncherState.Crashed, (int?)7), (crash.State, crash.Run!.ExitCode));

        // The history has it too.
        IReadOnlyList<LauncherRun> history = await _provider.GetRequiredService<ILauncherRepository>().GetRunsAsync();
        Assert.Equal([LauncherOutcome.Crashed, LauncherOutcome.None], history.OrderBy(r => r.AppName).Select(r => r.Outcome));
    }

    [Fact]
    public async Task TheServiceOfAProcess_IsKnown_AlsoForAChildOfAChild()
    {
        LauncherApp app = await AddAsync("Server", $"cmd /d /c {LongPing} & echo end");
        Assert.Null(await Runner.StartAsync(app.Id, Guid.Empty));
        Guid run = Runner.StatusOf(app.Id).Run!.Id;
        await UntilAsync(() => _folder.State(run).ProcessIds.Any(id => IsPing(id) && Runner.AppOf(id) is not null));
        Assert.Equal("Server", Runner.AppOf(_folder.State(run).AppId)!.Name);
        Assert.Null(Runner.AppOf(Environment.ProcessId));

        int ping = _folder.State(run).ProcessIds.First(IsPing);
        Assert.Null(await Runner.StopAsync(app.Id));
        Assert.Null(Runner.AppOf(ping));
    }

    [Fact]
    public async Task ASecretVariable_IsFilledAtTheStart_AndAProblemIsSaidPlainly()
    {
        const string Secret = "hunter2-correct-horse";
        LauncherApp app = await Catalog.SaveAppAsync(new LauncherApp { Name = "Key", Path = _folder.Work, StartCommand = $"{LauncherTestFolder.TestProgram} variable API_KEY" }, [new("API_KEY", Secret, IsSecret: true)]);
        Assert.Null(await Runner.StartAsync(app.Id, Guid.Empty));
        Assert.Contains($"API_KEY has {Secret.Length} characters", await _folder.OutputAsync(Runner.StatusOf(app.Id).Run!.Id, "API_KEY"), StringComparison.Ordinal);

        LauncherApp gone = await Catalog.SaveAppAsync(new LauncherApp { Name = "Gone", Path = Path.Combine(_folder.Work, "gone"), StartCommand = "x" });
        Assert.Contains("gone", await Runner.StartAsync(gone.Id, Guid.Empty), StringComparison.Ordinal);
        Assert.False(Runner.StatusOf(gone.Id).IsAlive);
    }

    private static bool IsPing(int id)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return process.ProcessName.Equals("ping", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task UntilAsync(Func<bool> isSo)
    {
        for (int i = 0; i < 400 && !isSo(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(isSo());
    }

    private Task<LauncherApp> AddAsync(string name, string command) => Catalog.SaveAppAsync(new LauncherApp { Name = name, Path = _folder.Work, StartCommand = command });
}
