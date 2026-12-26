using System.Text;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.StagedWriting;

[Trait("Category", "StagedWriting")]
public sealed class ClaudeReviewLauncherTests
{
    internal static readonly ClaudeLaunchOptions Fast = new(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(20)) { SettleTime = TimeSpan.FromMilliseconds(100) };

    private const string TrustScreen = "PS C:\\stage> claude\r\n────────────────────────────────────────────────────────────\r\n Trust this folder?\r\n ❯ No, exit\r\n   Yes, I trust this folder\r\n";
    private const string ReadyScreen = "\u001b[2J\u001b[H Claude Code v2.1\r\n────────────────────────────────────────────────────────────\r\n❯ Try \"edit <filepath> to…\"\r\n────────────────────────────────────────────────────────────\r\n";

    [Fact]
    public async Task Launch_StartsClaudeInANewTab_WaitsForTrust_ThenTypesThePromptWithoutEnter()
    {
        var factory = new ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new PowerShellOnlyEnvironment()), factory, _ => null);
        var launcher = new ClaudeCodeReviewLauncher(terminals, _ => new ClaudeCliLocation(@"C:\bin\claude.exe", OnPath: true), Fast);
        string folder = Path.GetTempPath();

        Task<ClaudeLaunchResult> launch = launcher.LaunchAsync(folder, "Audit .maswadda/review.md\nand fix", null);
        ScriptedPty pty = await factory.WaitForStartAsync();
        pty.Emit("PS C:\\stage> ");
        await pty.WaitForWrittenAsync("claude\r");
        pty.Emit(TrustScreen);
        await Task.Delay(200);
        Assert.Equal("claude\r", pty.WrittenText);   // nothing typed while Claude Code asks about trust

        pty.Emit(ReadyScreen);
        ClaudeLaunchResult result = await launch;

        Assert.Equal(ClaudeLaunchOutcome.PromptTyped, result.Outcome);
        Assert.Same(terminals.ActiveSession, result.Session);
        Assert.Equal(Path.GetFullPath(folder), pty.Spec.WorkingDirectory);
        string typed = pty.WrittenText["claude\r".Length..];
        Assert.Equal("Audit .maswadda/review.md and fix", typed);
        Assert.DoesNotContain('\r', typed);
        Assert.DoesNotContain('\n', typed);
    }

    [Fact]
    public async Task Launch_WhenClaudeIsNotInstalled_OpensNothing()
    {
        var factory = new ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new PowerShellOnlyEnvironment()), factory, _ => null);
        var launcher = new ClaudeCodeReviewLauncher(terminals, _ => null, Fast);

        ClaudeLaunchResult result = await launcher.LaunchAsync(Path.GetTempPath(), "prompt");

        Assert.Equal(ClaudeLaunchOutcome.NotInstalled, result.Outcome);
        Assert.Contains("Copy review prompt", result.Message);
        Assert.Empty(terminals.Sessions);
        Assert.Empty(factory.Started);
    }

    [Fact]
    public async Task Launch_ReportsWhenTheShellCannotFindClaude()
    {
        var factory = new ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new PowerShellOnlyEnvironment()), factory, _ => null);
        var launcher = new ClaudeCodeReviewLauncher(terminals, _ => new ClaudeCliLocation(@"C:\x\claude.exe", OnPath: false), Fast);

        Task<ClaudeLaunchResult> launch = launcher.LaunchAsync(Path.GetTempPath(), "prompt");
        ScriptedPty pty = await factory.WaitForStartAsync();
        pty.Emit("PS C:\\stage> ");
        await pty.WaitForWrittenAsync("& 'C:\\x\\claude.exe'\r");
        pty.Emit("\r\n& : The term 'claude' is not recognized as the name of a cmdlet\r\n");

        ClaudeLaunchResult result = await launch;
        Assert.Equal(ClaudeLaunchOutcome.CommandNotFound, result.Outcome);
    }

    [Fact]
    public void TypePrompt_NeverSendsALineBreak()
    {
        var factory = new ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new PowerShellOnlyEnvironment()), factory, _ => null);
        TerminalSession session = terminals.CreateSession()!;

        ClaudeCodeReviewLauncher.TypePrompt(session, "line one\r\nline two\n");

        Assert.Equal("line one line two", factory.Started[0].WrittenText);
    }

    [Fact]
    public async Task ViewModel_DrivesTheSession_AndTheReviewStepWithoutClaude_OffersCopyPrompt_ThenApplies()
    {
        using var repo = new TempRepo();
        repo.Write("a.txt", "a\n");
        repo.Commit();
        var factory = new ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new PowerShellOnlyEnvironment()), factory, _ => null);
        var model = new QueuedCodeModel { CanRun = false };   // no model: no file steps, Claude Code writes
        var executor = new StagedWriterExecutor(repo.CreateWorkspaces(), model);
        var clipboard = new FakeClipboardPort();
        var services = new StagedWriterServices(
            executor,
            model,
            new ClaudeCodeReviewLauncher(terminals, _ => null, Fast),
            terminals,
            new AlwaysYesDialogs(),
            new SilentNotifications(),
            clipboard,
            new FakeShellLauncher(),
            new NullStagedWriterBoardBridge());
        using var vm = new StagedChangesViewModel(services, post: action => action(), runOnUi: work => work());
        vm.LoadRequest(new StagedWriterRequest(new CodeTaskPacket { Goal = "Fix a.txt", TargetRepoFolder = repo.RepoFolder }));
        Assert.Contains("Can't run", vm.ReadinessText);

        await ((AsyncRelayCommand)vm.ProposePlanCommand).ExecuteAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingPlanApproval, vm.State);
        Assert.Equal("Review", Assert.Single(vm.Steps).Kind);
        vm.ApprovePlanCommand.Execute(null);
        Assert.Equal(CodeTaskSessionState.ReadyForStep, vm.State);

        Task review = ((AsyncRelayCommand)vm.RunStepCommand).ExecuteAsync();
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!vm.IsAwaitingReview)
        {
            Assert.True(DateTime.UtcNow < deadline, $"the review step never started: {review.Status} {review.Exception?.GetBaseException().Message}, {vm.State}, {vm.StatusMessage}, {vm.ClaudeStatus}");
            await Task.Delay(20);
        }

        Assert.True(vm.ClaudeMissing);
        Assert.Contains("not installed", vm.ClaudeStatus);
        Assert.Empty(terminals.Sessions);
        vm.CopyPromptCommand.Execute(null);
        Assert.Contains(".maswadda/review.md", clipboard.LastSetText);

        // The user ran claude themselves in the staging copy; then collects the result.
        File.WriteAllText(Path.Combine(vm.Staging!.Workspace!.RootPath, "a.txt"), "fixed\n");
        vm.CollectReviewCommand.Execute(null);
        await review;
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, vm.State);
        Assert.Contains("a.txt", vm.PendingSummary);
        Assert.Equal("a\n", repo.Read("a.txt"));

        vm.ApproveStepCommand.Execute(null);
        Assert.Equal(CodeTaskSessionState.ReadyToApply, vm.State);
        await ((AsyncRelayCommand)vm.ApplyCommand).ExecuteAsync();
        Assert.True(vm.State == CodeTaskSessionState.Completed, $"{vm.State}: {vm.Execution!.LastError} / {vm.ApplySummary} / {vm.StatusMessage}");
        Assert.Equal("fixed\n", repo.Read("a.txt"));

        await executor.DiscardAsync(vm.Execution!.Request);
    }

    internal sealed class PowerShellOnlyEnvironment : IShellEnvironment
    {
        public bool FileExists(string path) => path is @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" or @"C:\Windows\System32\cmd.exe";

        public string? GetEnvironmentVariable(string name) => null;

        public string GetFolderPath(Environment.SpecialFolder folder) => folder == Environment.SpecialFolder.System ? @"C:\Windows\System32" : string.Empty;

        public string? ReadRegistryString(string keyPath, string valueName) => null;

        public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath) => [];
    }

    internal sealed class ScriptedPtyFactory : IPseudoTerminalFactory
    {
        private readonly TaskCompletionSource<ScriptedPty> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<ScriptedPty> Started { get; } = [];

        public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows)
        {
            var pty = new ScriptedPty(spec);
            Started.Add(pty);
            pty.Reading = () => _started.TrySetResult(pty);
            return pty;
        }

        /// <summary>A shell whose output is read: what it wrote before that would be lost.</summary>
        public async Task<ScriptedPty> WaitForStartAsync() => await _started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    internal sealed class ScriptedPty(TerminalLaunchSpec spec) : IPseudoTerminal
    {
        private readonly List<byte> _written = [];

        public TerminalLaunchSpec Spec { get; } = spec;

        public string WrittenText
        {
            get
            {
                lock (_written)
                {
                    return Encoding.UTF8.GetString(_written.ToArray());
                }
            }
        }

        public int ProcessId => 1;

        public event Action<byte[], int>? OutputReceived;

        public event Action<int>? Exited;

        public Action? Reading { get; set; }

        public void StartReading() => Reading?.Invoke();

        public void Write(byte[] data)
        {
            lock (_written)
            {
                _written.AddRange(data);
            }
        }

        public void Resize(short columns, short rows)
        {
        }

        public void Emit(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            OutputReceived?.Invoke(bytes, bytes.Length);
        }

        public async Task WaitForWrittenAsync(string expected)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!WrittenText.Contains(expected, StringComparison.Ordinal))
            {
                Assert.True(DateTime.UtcNow < deadline, $"Never wrote {expected}; wrote \"{WrittenText}\"");
                await Task.Delay(10);
            }
        }

        public void Dispose() => Exited?.Invoke(0);
    }

    internal sealed class AlwaysYesDialogs : IDialogService
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning) =>
            Task.FromResult(true);

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") =>
            Task.FromResult<string?>(initialValue);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
            Task.FromResult(choices.Count > 0 ? choices[0] : null);
    }

    internal sealed class SilentNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception) => throw new InvalidOperationException(context, exception);
    }
}
