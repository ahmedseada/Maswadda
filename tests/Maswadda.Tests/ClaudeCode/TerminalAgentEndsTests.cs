using System.Diagnostics;
using Maswadda.App.ClaudeCode;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.Application.Automation;
using Maswadda.Application.StagedWriting;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>What Maswadda knows about the end of an agent in a terminal. The terminal and the agent are pretended.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class TerminalAgentEndsTests : IDisposable
{
    private readonly ClaudeReviewLauncherTests.ScriptedPtyFactory _ptys = new();
    private readonly TerminalSessionService _terminals;
    private readonly AgentRuns _runs = new();
    private readonly List<AgentRunEnd> _ends = [];

    public TerminalAgentEndsTests()
    {
        _terminals = new TerminalSessionService(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), _ptys, _ => null);
        _runs.Ended += end =>
        {
            lock (_ends)
            {
                _ends.Add(end);
            }
        };
    }

    public void Dispose() => _terminals.Dispose();

    [Theory]
    [InlineData("0", AgentResult.Good)]
    [InlineData("1", AgentResult.Failed)]
    [InlineData("-1073741510", AgentResult.Failed)]
    [InlineData("", AgentResult.Unknown)] // the shell knows no code
    [InlineData(null, AgentResult.Unknown)] // Command Prompt says nothing
    public void TheShellsPrompt_EndsTheRun_WithTheCodeOfTheProgram(string? code, AgentResult expected)
    {
        (TerminalSession session, ClaudeReviewLauncherTests.ScriptedPty pty) = Start();
        session.Write("\r");
        pty.Emit("working… Done! All tasks finished. $ > PS C:\\>\r\n"); // words on the screen mean nothing
        Assert.Empty(_ends);
        pty.Emit(Prompt(code));
        Assert.Equal(expected, Assert.Single(_ends).Result);
        pty.Emit(Prompt("0"));
        Assert.Single(_ends);
        Assert.Empty(_runs.Open);
    }

    [Fact]
    public void ACodeThatComesInAnEarlierPiece_CountsForThisPromptOnly()
    {
        (TerminalSession session, ClaudeReviewLauncherTests.ScriptedPty pty) = Start();
        session.Write("\r");
        pty.Emit("\u001b]133;D;3\u001b\\");
        pty.Emit(Prompt(null));
        Assert.Equal((AgentResult.Failed, "It ended with code 3."), (Assert.Single(_ends).Result, _ends[0].Why));
        (session, pty) = Start();
        session.Write("\r");
        pty.Emit(Prompt(null));
        Assert.Equal(AgentResult.Unknown, _ends[1].Result);
    }

    [Theory]
    [InlineData(AgentResult.Stopped)] // closed without Enter: nothing was done
    [InlineData(AgentResult.Stopped, "abc", "\u001b[200~more\r\ntext\u001b[201~", "\u001b\r", "\\", "\r")] // new lines in the box are no Enter
    [InlineData(AgentResult.Good, "please", "\r", "\u007f", "next", "\r")] // after the first prompt the talk is the user's own
    [InlineData(AgentResult.Good, "\u001b[A", "\u001b[D", "\r")]
    [InlineData(AgentResult.Unknown, "\u007f", "\r")]
    [InlineData(AgentResult.Unknown, "\u0015", "something else", "\r")]
    [InlineData(AgentResult.Unknown, "\u001b", "\r")]
    [InlineData(AgentResult.Unknown, "\r", "\u0003", "\u0003")]
    public void OnlyThePromptThatWasSentAsItWas_CanEndWell(AgentResult expected, params string[] keys)
    {
        (TerminalSession session, ClaudeReviewLauncherTests.ScriptedPty pty) = Start();
        foreach (string key in keys)
        {
            session.Write(key);
        }

        pty.Emit(Prompt("0"));
        Assert.Equal(expected, Assert.Single(_ends).Result);
    }

    [Fact]
    public void AClosedTab_IsAStop_AndTwoRunsAreKeptApart()
    {
        (TerminalSession one, _) = Start("one");
        (TerminalSession two, ClaudeReviewLauncherTests.ScriptedPty second) = Start("two");
        one.Write("\r");
        two.Write("\r");
        _terminals.Close(one);
        Assert.Equal(("one", AgentResult.Stopped), (Assert.Single(_ends).Run.Agent, _ends[0].Result));
        second.Emit(Prompt("0"));
        Assert.Equal(("two", AgentResult.Good), (_ends[1].Run.Agent, _ends[1].Result));
    }

    [Fact]
    public async Task TheDialog_TellsWhatItSent_OnlyOnceThePromptIsTyped()
    {
        var launcher = new ClaudeCodeReviewLauncher(_terminals, _ => new ClaudeCliLocation(@"C:\bin\claude.exe", OnPath: true), ClaudeReviewLauncherTests.Fast);
        List<(TerminalSession Session, string Agent, string Prompt)> started = [];
        var vm = new SendToClaudeCodeViewModel(
            new CardPrompt("[ ] One\n[ ] Two", 1, 0, 0), [Path.GetTempPath()], launcher, _terminals, new FakeClipboardPort(), new RecordingNotificationCenter(),
            new InMemorySettingsService(), _ => { }, started: (session, agent, prompt) => started.Add((session, agent, prompt)));
        vm.Start();
        vm.SendCommand.Execute(null);
        ClaudeReviewLauncherTests.ScriptedPty pty = await _ptys.WaitForStartAsync();
        pty.Emit(Prompt(null));
        await pty.WaitForWrittenAsync("claude\r");
        Assert.Empty(started);
        pty.Emit(AgenticCode.AgenticKit.ReadyScreen);
        await TestDoubles.Eventually.TrueAsync(() => started.Count == 1);
        Assert.Equal((_terminals.Sessions[0], "Claude Code"), (started[0].Session, started[0].Agent));
        Assert.Contains("[ ] Two", started[0].Prompt, StringComparison.Ordinal);
        vm.Stop();
    }

    /// <summary>The real Windows PowerShell with the real prompt; the "agent" is <c>cmd /c exit</c>.</summary>
    [Fact]
    public async Task PowerShellsPrompt_SaysTheCodeOfTheLastProgram_AndLeavesItAsItWas()
    {
        string script = ShellLaunchBuilder.PowerShellIntegrationScript + "prompt; cmd /c exit 7; prompt; $LASTEXITCODE; cmd /c exit 0; prompt";
        using Process shell = Process.Start(new ProcessStartInfo("powershell.exe",
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))])
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        string said = await shell.StandardOutput.ReadToEndAsync();
        string[] lines = said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.StartsWith("\u001b]133;D;\u001b\\\u001b]9;9;", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("\u001b]133;D;7\u001b\\\u001b]9;9;", lines[1], StringComparison.Ordinal);
        Assert.Equal("7", lines[2]);
        Assert.StartsWith("\u001b]133;D;0\u001b\\", lines[3], StringComparison.Ordinal);
    }

    private static string Prompt(string? code) => $"{(code is null ? string.Empty : $"\u001b]133;D;{code}\u001b\\")}\u001b]9;9;\"C:\\\"\u001b\\PS C:\\> ";

    private (TerminalSession Session, ClaudeReviewLauncherTests.ScriptedPty Pty) Start(string agent = "Claude Code")
    {
        TerminalSession session = _terminals.CreateSession()!;
        new TerminalAgentEnds(_runs, _terminals).Follow(session, Guid.NewGuid(), agent, []);
        return (session, _ptys.Started[^1]);
    }
}
