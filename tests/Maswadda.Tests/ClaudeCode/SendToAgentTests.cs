using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.StagedWriting;
using Maswadda.Tests.StagedWriting;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>An agent other than Claude Code: its name, where it is found, and that text is typed only when it takes text.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class SendToAgentTests
{
    private const string PasteModeOn = "\u001b[?2004h";
    private const string PasteModeOff = "\u001b[?2004l";
    private static readonly string ShellPrompt = $"\u001b]9;9;\"{Path.GetTempPath()}\"\u001b\\PS C:\\project> ";

    // ------------------------------------------------------------------ the name

    [Theory]
    [InlineData("claude", "claude")]
    [InlineData("  AGY ", "agy")]
    [InlineData("codex.cmd", "codex")]
    [InlineData("Claude.exe", "claude")]
    [InlineData("cursor-agent", "cursor-agent")]
    [InlineData("my_agent2.1", "my_agent2.1")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData(".exe", null)]
    [InlineData("..", null)]
    [InlineData("-x", null)]
    [InlineData("agy --yolo", null)]
    [InlineData("agy;dir", null)]
    [InlineData("agy&dir", null)]
    [InlineData("agy|dir", null)]
    [InlineData("agy\rdir", null)]
    [InlineData("$(dir)", null)]
    [InlineData("%PATH%", null)]
    [InlineData("C:\\tools\\agy.exe", null)]
    [InlineData("bin/agy", null)]
    [InlineData("عميل", null)]
    public void OnlyABareCommandName_IsAccepted(string? typed, string? expected) => Assert.Equal(expected, CliAgent.Parse(typed));

    [Fact]
    public void KnownNames_AreAllUsable_AndClaudeIsFirst()
    {
        Assert.Equal("claude", CliAgent.Default);
        Assert.Equal(CliAgent.Default, CliAgent.Known[0]);
        Assert.All(CliAgent.Known, a => Assert.Equal(a, CliAgent.Parse(a)));
    }

    [Fact]
    public void RememberedNames_LastUsedFirst_OnceEach_WithoutClaude()
    {
        string? saved = CliAgent.Remember(null, "agy");
        saved = CliAgent.Remember(saved, "codex");
        saved = CliAgent.Remember(saved, "agy");
        Assert.Equal(saved, CliAgent.Remember(saved, "claude"));

        Assert.Equal(["agy", "codex"], CliAgent.Remembered(saved));
        Assert.Equal(["agy"], CliAgent.Remembered("agy, rm -rf x,claude,,agy"));
        Assert.Empty(CliAgent.Remembered(null));
    }

    [Fact]
    public void Locator_FindsAnyAgent_OnPathThenInItsOwnFolder()
    {
        var env = new Dictionary<string, string?> { ["PATH"] = @"C:\Tools;C:\Bin", ["USERPROFILE"] = @"C:\Users\me", ["APPDATA"] = @"C:\Roaming" };
        ClaudeCliLocation? Find(string agent, string existing) => ClaudeCliLocator.Find(n => env.GetValueOrDefault(n), p => p == existing, agent);

        Assert.Equal(new ClaudeCliLocation(@"C:\Bin\agy.exe", OnPath: true), Find("agy", @"C:\Bin\agy.exe"));
        Assert.Equal(new ClaudeCliLocation(@"C:\Users\me\.opencode\bin\opencode.exe", OnPath: false), Find("opencode", @"C:\Users\me\.opencode\bin\opencode.exe"));
        Assert.Equal(new ClaudeCliLocation(@"C:\Roaming\npm\codex.cmd", OnPath: false), Find("codex", @"C:\Roaming\npm\codex.cmd"));
        Assert.Null(Find("agy", @"C:\Bin\claude.exe"));
    }

    // ------------------------------------------------------------------ the screen

    [Theory]
    [InlineData("Do you trust the contents of this project?", true)]
    [InlineData("Do you trust the files in\r\nthis folder?", true)]
    [InlineData("Is this a workspace you created or one you trust?", true)]
    [InlineData("Select login method:", true)]
    [InlineData("Sign in with Google", true)]
    [InlineData("How would you like to authenticate for this project?", true)]
    [InlineData("Type your message or @path/to/file", false)]
    [InlineData("? for shortcuts   /login   signed in", false)]
    [InlineData("Welcome. Folder: C:\\work", false)]
    public void Screen_TellsAQuestionToAnswerFirst(string screen, bool expected) => Assert.Equal(expected, CliAgentScreen.AsksFirst(screen));

    // ------------------------------------------------------------------ the launch

    [Fact]
    public async Task Launch_WaitsForTheQuestion_ThenForPasteModeAndAQuietScreen_AndNeverPressesEnter()
    {
        using var run = new Run();
        await run.StartAsync();
        run.Pty.Emit(PasteModeOn + "Do you trust the files in this folder?\r\n> Yes\r\n");
        await Task.Delay(300);
        Assert.Equal("agy\r", run.Pty.WrittenText);

        run.Pty.Emit("\u001b[2J\u001b[HWelcome to agy\r\n>");
        ClaudeLaunchResult result = await run.Launch;

        Assert.Equal(ClaudeLaunchOutcome.PromptTyped, result.Outcome);
        Assert.Contains("typed into agy (not sent)", result.Message);
        Assert.Equal("agy\r\u001b[200~Fix it\nplease\u001b[201~", run.Pty.WrittenText);
        Assert.Contains(run.Reports, r => r.Contains("agy asks about trust or signing in"));
    }

    [Fact]
    public async Task Launch_TypesNothing_WhileTheScreenKeepsChanging()
    {
        using var run = new Run(readyTimeout: TimeSpan.FromMilliseconds(600));
        await run.StartAsync();
        run.Pty.Emit(PasteModeOn);
        for (int i = 0; !run.Launch.IsCompleted; i++)
        {
            run.Pty.Emit($"\rLoading {i}");
            await Task.Delay(15);
        }

        Assert.Equal(ClaudeLaunchOutcome.TimedOut, (await run.Launch).Outcome);
        Assert.Equal("agy\r", run.Pty.WrittenText);
    }

    [Theory]
    [InlineData("", "Some program without paste mode\r\n> ")]
    [InlineData(PasteModeOn, "The shell had paste mode before\r\n> ")]
    [InlineData("", PasteModeOn + "agy" + PasteModeOff + " is done\r\n")]
    public async Task Launch_TypesNothing_WithoutPasteModeOfTheAgent(string before, string after)
    {
        using var run = new Run(readyTimeout: TimeSpan.FromMilliseconds(500));
        await run.StartAsync(before);
        run.Pty.Emit(after);
        ClaudeLaunchResult result = await run.Launch;

        Assert.Equal(ClaudeLaunchOutcome.TimedOut, result.Outcome);
        Assert.Contains("\"Copy prompt\"", result.Message);
        Assert.Equal("agy\r", run.Pty.WrittenText);
    }

    [Fact]
    public async Task Launch_TypesNothingIntoTheShell_WhenTheAgentEnded()
    {
        using var run = new Run();
        await run.StartAsync();
        run.Pty.Emit(PasteModeOn + "bye\r\n" + ShellPrompt); // a shell that has paste mode itself
        ClaudeLaunchResult result = await run.Launch;

        Assert.Equal(ClaudeLaunchOutcome.Ended, result.Outcome);
        Assert.Contains("agy ended", result.Message);
        Assert.Equal("agy\r", run.Pty.WrittenText);
    }

    [Fact]
    public async Task Launch_ReportsACommandTheShellDoesNotKnow_AndAnAgentThatIsNotInstalled()
    {
        using var run = new Run();
        await run.StartAsync();
        run.Pty.Emit("agy : The term 'agy' is not recognized as the name of a cmdlet\r\n" + ShellPrompt);
        ClaudeLaunchResult result = await run.Launch;
        Assert.Equal(ClaudeLaunchOutcome.CommandNotFound, result.Outcome);
        Assert.Contains("could not start \"agy\"", result.Message);

        using var missing = new Run(installed: false);
        Assert.Equal(ClaudeLaunchOutcome.NotInstalled, (await missing.Launch).Outcome);
        Assert.Contains("\"agy\" is not installed", (await missing.Launch).Message);
        Assert.Empty(missing.Terminals.Sessions);
    }

    /// <summary>
    /// Opt-in: MASWADDA_REAL_AGENT=agy starts that agent in an empty folder and types a harmless prompt. Enter is never pressed,
    /// no question is answered, and only this session is ended. The outcome and the screen go to the file in MASWADDA_REAL_AGENT_LOG.
    /// </summary>
    [Fact]
    public async Task RealAgent_GetsThePromptWithoutEnter()
    {
        if (CliAgent.Parse(Environment.GetEnvironmentVariable("MASWADDA_REAL_AGENT")) is not { } agent ||
            Environment.GetEnvironmentVariable("MASWADDA_REAL_AGENT_LOG") is not { Length: > 0 } log)
        {
            return;
        }

        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaAgent_{Guid.NewGuid():N}")).FullName;
        var terminals = new TerminalSessionService(new ShellProfileCatalog(new SystemShellEnvironment()), new ConPtyTerminalFactory());
        try
        {
            var launcher = new ClaudeCodeReviewLauncher(terminals, options: ClaudeLaunchOptions.Default with { ReadyTimeout = TimeSpan.FromSeconds(45) });
            ClaudeLaunchResult result = await launcher.LaunchAsync(folder, "Say hello.\nSecond line of a test.", use: ClaudeLaunchUse.Cards(agent));
            await Task.Delay(1500);
            await File.WriteAllTextAsync(log, $"{result.Outcome}: {result.Message}\nPaste mode: {result.Session?.Buffer.BracketedPasteMode}\n{result.Session?.Buffer.GetScreenText()}");
        }
        finally
        {
            terminals.Dispose();
        }
    }

    /// <summary>A launch of agy over a scripted terminal.</summary>
    private sealed class Run : IDisposable
    {
        private readonly ClaudeReviewLauncherTests.ScriptedPtyFactory _factory = new();
        private readonly List<string> _reports = [];

        public Run(TimeSpan? readyTimeout = null, bool installed = true)
        {
            Terminals = new TerminalSessionService(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), _factory, _ => null);
            var launcher = new ClaudeCodeReviewLauncher(
                Terminals,
                agent => installed ? new ClaudeCliLocation($@"C:\bin\{agent}.exe", OnPath: true) : null,
                ClaudeReviewLauncherTests.Fast with { ReadyTimeout = readyTimeout ?? TimeSpan.FromSeconds(10) });
            Launch = launcher.LaunchAsync(Path.GetTempPath(), "Fix it\r\nplease", new Reporter(_reports), use: ClaudeLaunchUse.Cards("agy"));
        }

        public TerminalSessionService Terminals { get; }
        public Task<ClaudeLaunchResult> Launch { get; }
        public ClaudeReviewLauncherTests.ScriptedPty Pty { get; private set; } = null!;
        public IReadOnlyList<string> Reports => _reports;

        public async Task StartAsync(string before = "")
        {
            Pty = await _factory.WaitForStartAsync();
            Pty.Emit(before + ShellPrompt);
            await Pty.WaitForWrittenAsync("agy\r");
        }

        public void Dispose() => Terminals.Dispose();

        private sealed class Reporter(List<string> reports) : IProgress<string>
        {
            public void Report(string value) => reports.Add(value);
        }
    }
}
