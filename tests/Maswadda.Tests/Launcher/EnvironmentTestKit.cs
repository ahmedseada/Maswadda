using System.Collections.Concurrent;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Launcher;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.Tests.Launcher;

/// <summary>Starts nothing: a test says how each run goes on.</summary>
internal sealed class FakeLauncherProcesses : ILauncherProcessPort
{
    private readonly ConcurrentDictionary<Guid, LauncherRunState> _runs = new();

    public List<LauncherStart> Started { get; } = [];

    public List<string> Output { get; } = [];

    public LauncherState StartsAs { get; set; } = LauncherState.Ready;

    public Task<LauncherStartResult> StartAsync(LauncherStart start, CancellationToken ct = default)
    {
        Started.Add(start);
        _runs[start.RunId] = new LauncherRunState(StartsAs, LauncherOutcome.None);
        return Task.FromResult(new LauncherStartResult(true));
    }

    public LauncherRunState Read(Guid runId) => _runs.GetValueOrDefault(runId, new LauncherRunState(LauncherState.Stopped, LauncherOutcome.Unknown));

    public void BecomeReady(Guid runId) => _runs[runId] = new LauncherRunState(LauncherState.Ready, LauncherOutcome.None);

    public void Crash(Guid runId, int exitCode) => _runs[runId] = new LauncherRunState(LauncherState.Crashed, LauncherOutcome.Crashed, ExitCode: exitCode);

    public Task StopAsync(Guid runId, CancellationToken ct = default)
    {
        _runs[runId] = new LauncherRunState(LauncherState.Stopped, LauncherOutcome.Stopped);
        return Task.CompletedTask;
    }

    public ILauncherOutput OpenOutput(Guid runId) => new Lines(Output);

    public void DeleteFiles(Guid runId)
    {
    }

    public void OpenProgram(string program, string argument, string folder) => Opened.Add((program, argument));

    public List<(string Program, string Argument)> Opened { get; } = [];

    private sealed class Lines(List<string> output) : ILauncherOutput
    {
        private int _read;

        public IReadOnlyList<string> ReadNew()
        {
            lock (output)
            {
                string[] next = [.. output.Skip(_read)];
                _read += next.Length;
                return next;
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>An Environment card on a real pad and database in a temporary folder. The programs are only pretended.</summary>
internal sealed class EnvironmentTestKit : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaEnvironment_").FullName;

    public FakeDateTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    public FakeLauncherProcesses Processes { get; } = new();

    public FakeClipboardPort Clipboard { get; } = new();

    public ScriptedDialogs Dialogs { get; } = new(accept: true);

    public ElementBoardHarness Harness { get; private set; } = null!;

    public LauncherCatalog Catalog { get; private set; } = null!;

    public LauncherRunner Runner { get; private set; } = null!;

    public EnvironmentElementViewModel Card { get; private set; } = null!;

    public static async Task<EnvironmentTestKit> CreateAsync(EnvironmentElementCore? core = null, double width = 480, PublishRuns? publishes = null)
    {
        var kit = new EnvironmentTestKit();
        kit.Harness = await ElementBoardHarness.CreateAsync((_, provider) =>
        {
            kit.Catalog = provider.GetRequiredService<LauncherCatalog>();
            kit.Runner = new LauncherRunner(kit.Catalog, provider.GetRequiredService<ILauncherRepository>(), kit.Processes, new FakeShellLauncher(), kit.Clock);
            var services = new DictionaryServiceProvider();
            if (publishes is not null)
            {
                services.Add(publishes);
            }

            return services.Add<IDateTimeProvider>(kit.Clock).Add(kit.Catalog).Add(kit.Runner).Add<ILauncherProcessPort>(kit.Processes)
                .Add<IShortcutReader>(new WindowsShortcutReader()).Add<IClipboardPort>(kit.Clipboard)
                .Add(provider.GetRequiredService<PadVariables>());
        }, new ElementTools(dialogs: kit.Dialogs, clipboard: kit.Clipboard));
        await kit.OpenAsync(core ?? new EnvironmentElementCore(), width);
        return kit;
    }

    public async Task OpenAsync(EnvironmentElementCore core, double width = 480)
    {
        await Harness.OpenPadAsync(id => CanvasItem.Create(id, CanvasItemType.Environment, "Environment", CanvasRect.Create(0, 0, width, 340), StorageMode.Inline, Clock.UtcNow, textContent: core.Save()));
        Card = (EnvironmentElementViewModel)Harness.Board.Items.Single();
        await Card.Loading; // its last step fills the rows on another thread here, so half of them can be there earlier
        await WaitAsync(() => Card.EnvironmentName.Length > 0 && (Card.IsEmpty || Card.Rows.Count > 0));
    }

    public string AddFile(string name, string content = "")
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public string AddFolder(string name) => Directory.CreateDirectory(Path.Combine(_folder, name)).FullName;

    public EnvironmentServiceRow Row(string name) => Card.Rows.Single(r => r.Name == name);

    public static Task RunAsync(System.Windows.Input.ICommand command, object? parameter = null) => command switch
    {
        AsyncRelayCommand plain => plain.ExecuteAsync(parameter),
        _ => Task.Run(() => command.Execute(parameter))
    };

    public static async Task WaitAsync(Func<bool> isSo)
    {
        for (int i = 0; i < 400 && !isSo(); i++)
        {
            await Task.Delay(25);
        }

        Xunit.Assert.True(isSo());
    }

    public async ValueTask DisposeAsync()
    {
        Runner.Dispose();
        await Harness.DisposeAsync();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
