using System.Diagnostics;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Arena;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.CardGraph;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Mcp;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.AgenticCode;

/// <summary>A pad, a temporary project and a pretend agent in a pretend terminal. No real agent is ever started.</summary>
internal sealed class AgenticKit : IAsyncDisposable
{
    public const string ReadyScreen = "\u001b[?2004h\u001b[2J\u001b[H Claude Code v2.1\r\n────────────────────────────────────────────────────────────\r\n❯ Try \"edit <filepath> to…\"\r\n────────────────────────────────────────────────────────────\r\n";

    private AgenticKit()
    {
    }

    public TempRepo Repo { get; } = new();

    public ScriptedDialogs Dialogs { get; } = new(accept: true);

    public TestSettingsService Settings { get; } = new(AppSettings.Default);

    public ClaudeReviewLauncherTests.ScriptedPtyFactory Ptys { get; } = new();

    public PretendTests Tests { get; } = new();

    public Maswadda.Application.Automation.AgentRuns Agents { get; } = new();

    public PretendModels Models { get; } = new();

    public TerminalSessionService Terminals { get; private set; } = null!;

    public IsolatedWorkspaceFactoryOf Workspaces { get; private set; } = null!;

    public AgenticCodeRuns Runs { get; private set; } = null!;

    public PadWorkspaceHarness Pads { get; private set; } = null!;

    public Board Pad { get; private set; } = null!;

    public BoardViewModel Board => Pads.Board;

    /// <param name="real">Takes the place of the pretend models and tests.</param>
    public static async Task<AgenticKit> CreateAsync(bool withFolder = true, RealParts? real = null)
    {
        var kit = new AgenticKit();
        kit.Repo.Write("app.txt", "one\ntwo\nthree\n");
        kit.Repo.Write("old.txt", "old\n");
        kit.Repo.Write(".env", "PLANTED_KEY=planted-secret-value\n");
        kit.Terminals = new TerminalSessionService(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), kit.Ptys, _ => null);
        var launcher = new ClaudeCodeReviewLauncher(kit.Terminals, _ => new ClaudeCliLocation(@"C:\bin\claude.exe", OnPath: true), ClaudeReviewLauncherTests.Fast);
        kit.Workspaces = new IsolatedWorkspaceFactoryOf(kit.Repo.CreateWorkspaces());
        kit.Pads = await PadWorkspaceHarness.CreateAsync(dialogs: kit.Dialogs, tools: new ElementTools(dialogs: kit.Dialogs), appServices: pads =>
        {
            kit.Runs ??= new AgenticCodeRuns(kit.Workspaces, real?.Tests ?? kit.Tests, pads.Items, NullLogger<AgenticCodeRuns>.Instance, kit.Agents);
            return new DictionaryServiceProvider(pads.Services).Add(kit.Runs).Add(new TerminalAgentWorkers(launcher, kit.Terminals))
                .Add<ICodeModelWorkers>(real?.Workers ?? kit.Models).Add(new ChatModelListing(real?.Installed ?? kit.Models.Installed))
                .Add<ISettingsService>(kit.Settings).Add<IIsolatedWorkspaceFactory>(kit.Workspaces);
        });
        kit.Pad = await kit.Pads.CreatePadAsync("Pad");
        await kit.Pads.Main.InitializeAsync();
        await kit.Pads.Main.ShowPadAsync(kit.Pad.Id);
        if (withFolder)
        {
            await kit.Board.SetProjectFolderAsync(kit.Pad.Id, kit.Repo.RepoFolder);
        }

        return kit;
    }

    public async Task<AgenticCodeElementViewModel> AddAsync(string job, string title = "Agentic Code", string? metadata = null) =>
        (AgenticCodeElementViewModel)await AddAsync(CanvasItemType.AgenticCode, title, new AgenticCodeElementCore(new AgenticCodeElementData { Job = job }).Save(), 440, 360, metadata);

    public async Task<CanvasItemViewModel> AddAsync(CanvasItemType type, string title, string? text, double width = 320, double height = 180, string? metadata = null)
    {
        CanvasItem item = CanvasItem.Create(Pad.Id, type, title, CanvasRect.Create(0, 0, width, height), StorageMode.Inline, Pads.Clock.UtcNow, text, metadata: metadata);
        await Pads.Items.SaveAsync(item);
        Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return Board.Items.Single(i => i.Id == item.Id);
    }

    /// <summary>Clicks Run and lets the pretend agent start. The turn goes on until the user ends it.</summary>
    public async Task<(Task Work, ClaudeReviewLauncherTests.ScriptedPty Agent)> StartAsync(AgenticCodeElementViewModel card)
    {
        int before = Ptys.Started.Count;
        Task work = RunCommandAsync(card.RunCommand);
        await WaitAsync(() => Ptys.Started.Count > before || work.IsCompleted);
        Assert.False(work.IsCompleted, card.Notice);
        ClaudeReviewLauncherTests.ScriptedPty agent = Ptys.Started[^1];
        agent.Emit("PS C:\\stage> ");
        await agent.WaitForWrittenAsync("claude\r");
        agent.Emit(ReadyScreen);
        await WaitAsync(() => card.Status.Contains("press Enter", StringComparison.Ordinal));
        return (work, agent);
    }

    /// <summary>One whole turn: the agent changes the copy, and the user says that it is done.</summary>
    public async Task<ClaudeReviewLauncherTests.ScriptedPty> WorkAsync(AgenticCodeElementViewModel card, Action<string> change)
    {
        (Task work, ClaudeReviewLauncherTests.ScriptedPty agent) = await StartAsync(card);
        change(Runs.Find(card.Id)!.CopyFolder!);
        await FinishAsync(card, work);
        return agent;
    }

    public static async Task FinishAsync(AgenticCodeElementViewModel card, Task work)
    {
        await RunCommandAsync(card.FinishCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(60));
        await card.Following.WaitAsync(TimeSpan.FromSeconds(60));
    }

    public static Task RunCommandAsync(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    public static async Task WaitAsync(Func<bool> until)
    {
        for (var clock = Stopwatch.StartNew(); !until(); await Task.Delay(20))
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "it did not happen in time");
        }
    }

    /// <summary>Ends all jobs and waits until each card has saved its result. A test with a window calls it before its thread ends.</summary>
    public async Task EndJobsAsync()
    {
        foreach (CanvasItemViewModel card in Board.Items.ToList())
        {
            await Runs.ForgetAsync(card.Id);
            if (card is AgenticCodeElementViewModel job)
            {
                await job.Following.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await EndJobsAsync();
        Runs.Dispose();
        Terminals.Dispose();
        await Pads.DisposeAsync();
        Repo.Dispose();
    }
}

/// <summary>What a test with a real model puts into the pad.</summary>
internal sealed record RealParts(ICodeModelWorkers Workers, IModelRunner Installed, IValidationRunner Tests);

/// <summary>The real factory; it keeps what was made.</summary>
internal sealed class IsolatedWorkspaceFactoryOf(IIsolatedWorkspaceFactory inner) : IIsolatedWorkspaceFactory
{
    public List<string> Made { get; } = [];

    public async Task<IIsolatedWorkspace> CreateFromFolderAsync(string sourceFolder, IsolatedWorkspaceOptions? options = null, IProgress<string>? log = null, CancellationToken ct = default)
    {
        IIsolatedWorkspace made = await inner.CreateFromFolderAsync(sourceFolder, options, log, ct);
        Made.Add(made.RootPath);
        return made;
    }

    public async Task<IIsolatedWorkspace> CreateEmptyAsync(string purpose, CancellationToken ct = default)
    {
        IIsolatedWorkspace made = await inner.CreateEmptyAsync(purpose, ct);
        Made.Add(made.RootPath);
        return made;
    }

    public Task<int> CleanupLeftoversAsync(CancellationToken ct = default) => inner.CleanupLeftoversAsync(ct);
}

/// <summary>Stands in for the build and the tests of a project.</summary>
internal sealed class PretendTests : IValidationRunner
{
    public ValidationResult Result { get; set; } = new() { Status = ValidationStatus.Passed, Totals = new TestTotals(3, 3, 0, 0) };

    public bool Hangs { get; set; }

    public int Calls { get; private set; }

    public Task<ValidationResult> RunAsync(ValidationRequest request, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();

    public async Task<ValidationResult> RunInWorkspaceAsync(IIsolatedWorkspace workspace, ValidationRunOptions? options = null, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default)
    {
        Calls++;
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return new ValidationResult { Status = ValidationStatus.Cancelled };
        }

        return Result;
    }

    public ValidationPlan Preview(string folder, ValidationOverride? userOverride = null) => throw new NotSupportedException();
}
