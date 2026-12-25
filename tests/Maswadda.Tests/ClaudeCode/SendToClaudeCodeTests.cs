using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.ClaudeCode;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.StagedWriting;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Security;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>"Send to Agent…" on cards: what goes into the prompt, and that it is typed safely and never sent.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class SendToClaudeCodeTests
{
    private const string Hostile = "one\r\ntwo\rthree\n\u001b[201~\rrm -rf .\r\u001b]0;title\u0007\u009b201~\u0003\u0004\t\u0085\u001b[?2004l\u2028end\u0000";
    private const string Rule = "────────────────────────────────────────────────────────────\r\n";
    private const string ReadyScreen = "\u001b[2J\u001b[H Claude Code v2.1\r\n" + Rule + "❯ Try \"edit <filepath> to…\"\r\n" + Rule;
    private const string PasteModeOn = "\u001b[?2004h";
    private const string PasteModeOff = "\u001b[?2004l";

    // ------------------------------------------------------------------ which cards offer it

    [Theory]
    [InlineData(CanvasItemType.Text, "hello", true)]
    [InlineData(CanvasItemType.Code, "var x = 1;", true)]
    [InlineData(CanvasItemType.BulletList, "one\ntwo", true)]
    [InlineData(CanvasItemType.TaskList, "[ ] one\n[x] two", true)]
    [InlineData(CanvasItemType.TreeView, "root\n  child", true)]
    [InlineData(CanvasItemType.Link, "https://example.com", true)]
    [InlineData(CanvasItemType.Text, "", false)]
    [InlineData(CanvasItemType.Image, null, false)]
    [InlineData(CanvasItemType.Ink, null, false)]
    [InlineData(CanvasItemType.Secret, null, false)]
    public async Task Action_IsOfferedOnlyForCardsWithText_InTheContextMenuAndThePalette(CanvasItemType type, string? text, bool offered)
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => Item(pad, type, "Card", text));
        harness.Board.CardActionProviders.Add(new SendToClaudeCodeActions(_ => { }));

        ActionDescriptor? action = ActionOf(harness.Board, harness.Board.Items.Single());

        Assert.Equal(offered, action is not null);
        if (action is not null)
        {
            Assert.Equal(ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, action.Placement);
        }
    }

    [Fact]
    public async Task Action_OnASelectedCard_TakesTheWholeSelection_AndOnAnotherCardOnlyThatCard()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.Text, "A", "a"),
            pad => Item(pad, CanvasItemType.Image, "B", null, 400),
            pad => Item(pad, CanvasItemType.Text, "C", "c", 800));
        BoardViewModel board = harness.Board;
        IReadOnlyList<CanvasItemViewModel>? opened = null;
        board.CardActionProviders.Add(new SendToClaudeCodeActions(cards => opened = cards));
        board.SelectItem(Card(board, "A"), additive: false);
        board.SelectItem(Card(board, "B"), additive: true);

        // The image has no text of its own, but it is part of a selection that has.
        ActionOf(board, Card(board, "B"))!.TryExecute();
        Assert.Equal(["A", "B"], opened!.Select(c => c.Title));

        ActionOf(board, Card(board, "C"))!.TryExecute();
        Assert.Equal(["C"], opened!.Select(c => c.Title));
    }

    // ------------------------------------------------------------------ the prompt

    [Fact]
    public async Task Prompt_ForOneCodeCard_HasTheTitleAndFencedCode()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => Item(pad, CanvasItemType.Code, "Parser", "int x = 1;", language: "csharp"));

        CardPrompt prompt = CardPrompt.Build(harness.Board.Items);

        Assert.Equal("From my Maswadda pad (1 card):\n\n## Parser\n\n```csharp\nint x = 1;\n```", prompt.Text);
        Assert.Null(prompt.LeftOutText);
    }

    [Fact]
    public async Task Prompt_ForSeveralCards_IsInReadingOrder_AndCountsWhatIsLeftOut()
    {
        string secret = SecretText("hunter2");
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.Text, "Second", "!later", 400),
            pad => Item(pad, CanvasItemType.Text, "First", "now", 0),
            pad => Item(pad, CanvasItemType.Image, "Photo", null, 800),
            pad => Item(pad, CanvasItemType.Secret, "Database password", secret, 1200));

        CardPrompt prompt = CardPrompt.Build(harness.Board.Items);

        Assert.Equal("From my Maswadda pad (2 cards):\n\n## First\n\nnow\n\n## Second\n\n!later", prompt.Text);
        Assert.Equal((2, 1, 1), (prompt.Cards, prompt.WithoutText, prompt.Secrets));
        Assert.Equal("1 secret card was left out. 1 card without text was left out.", prompt.LeftOutText);
    }

    [Fact]
    public async Task Prompt_LeavesASecretOut_EvenWhileItIsRevealed_AndInsideAFrame()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => CanvasItem.Create(pad, CanvasItemType.Frame, "Group", CanvasRect.Create(0, 0, 1000, 800), StorageMode.VaultManaged, DateTimeOffset.UtcNow, new FrameElementCore().Save()),
            pad => Item(pad, CanvasItemType.Text, "Note", "inside", 40, 60),
            pad => Item(pad, CanvasItemType.Secret, "Key", SecretText("hunter2"), 400, 60));
        var secret = (SecretElementViewModel)Card(harness.Board, "Key");
        secret.AddRevealer();
        Assert.Equal("hunter2", secret.RevealedText);

        CardPrompt prompt = CardPrompt.Build([Card(harness.Board, "Group")]);

        Assert.Equal("From my Maswadda pad (1 card):\n\n## Note\n\ninside", prompt.Text);
        Assert.Equal((1, 0, 1), (prompt.Cards, prompt.WithoutText, prompt.Secrets));
    }

    [Fact]
    public async Task Prompt_HoldsNoControlCharacters_AndNeverStartsWithCardText()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => Item(pad, CanvasItemType.Text, "!x", Hostile));

        string text = CardPrompt.Build(harness.Board.Items).Text;

        Assert.StartsWith("From my Maswadda pad", text, StringComparison.Ordinal);
        Assert.DoesNotContain(text, c => char.IsControl(c) && c != '\n');
        Assert.DoesNotContain("201~", text);
    }

    [Theory]
    [InlineData("a\u001b[201~b", "ab")]
    [InlineData("a\u001b\u001b[201~[201~b", "a [201~b")]   // removing one marker must not build another
    [InlineData("a\u009b201~b", "ab")]
    [InlineData("a\r\nb\rc\u2028d", "a\nb\nc\nd")]
    [InlineData("a\tb\u0003c", "a    b c")]
    [InlineData("مرحبا 😀", "مرحبا 😀")]
    public void ToPasteText_KeepsLineBreaks_AndRemovesWhatATerminalActsOn(string text, string expected) =>
        Assert.Equal(expected, ClaudeReviewPrompt.ToPasteText(text));

    // ------------------------------------------------------------------ typing

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_TypesHostileTextOnce_AfterClaudeCodeIsReady_AndNeverEnter(bool pasteMode)
    {
        using var dialog = new Dialog();
        dialog.ViewModel.PromptText = "Prompt " + Hostile;
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync();
        pty.Emit(Rule + " Trust this folder?\r\n ❯ No, exit\r\n   Yes, I trust this folder\r\n");
        await Task.Delay(200);
        Assert.Equal("claude\r", pty.WrittenText); // nothing into the shell or the trust question
        Assert.False(dialog.Closed);

        pty.Emit((pasteMode ? PasteModeOn : string.Empty) + ReadyScreen);
        await send;

        string typed = pty.WrittenText["claude\r".Length..];
        Assert.DoesNotContain('\r', typed);
        if (pasteMode)
        {
            Assert.StartsWith("\u001b[200~Prompt one\ntwo\nthree\n", typed, StringComparison.Ordinal);
            Assert.EndsWith("end\u001b[201~", typed, StringComparison.Ordinal);
            typed = typed["\u001b[200~".Length..^"\u001b[201~".Length];
            Assert.DoesNotContain(typed, c => char.IsControl(c) && c != '\n');
        }
        else
        {
            Assert.StartsWith("Prompt one two three ", typed, StringComparison.Ordinal);
            Assert.DoesNotContain(typed, char.IsControl);
        }

        Assert.DoesNotContain("201~", typed);
        Assert.True(dialog.Closed);
        Assert.Contains("not sent", dialog.ViewModel.StatusText);
        Assert.Equal(["Send to Agent"], dialog.Notifications.Published);
        Assert.Same(dialog.Terminals.ActiveSession, Assert.Single(dialog.Revealed));
        Assert.Equal(Path.GetFullPath(dialog.Folder), pty.Spec.WorkingDirectory);
        Assert.Equal(dialog.Folder, dialog.Settings.Current.ClaudeCodeFolder);
        Assert.Empty(Directory.GetFileSystemEntries(dialog.Folder));
    }

    [Fact]
    public async Task Send_TypesNothing_WhenClaudeCodeEndedAndItsLastScreenIsStillShown()
    {
        using var dialog = new Dialog(readyTimeout: TimeSpan.FromMilliseconds(700));
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync();
        pty.Emit(PasteModeOn + ReadyScreen + PasteModeOff + "PS C:\\project> ");
        await send;

        Assert.Equal("claude\r", pty.WrittenText);
        Assert.Contains("did not appear in time", dialog.ViewModel.StatusText);
    }

    [Fact]
    public async Task Cancel_WhileClaudeCodeStarts_TypesNothing()
    {
        using var dialog = new Dialog();
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync();
        dialog.ViewModel.CancelCommand.Execute(null);
        Assert.True(dialog.Closed);
        pty.Emit(PasteModeOn + ReadyScreen);
        await send;
        await Task.Delay(100);

        Assert.Equal("claude\r", pty.WrittenText);
        Assert.Empty(dialog.Notifications.Published);
        Assert.Empty(dialog.Notifications.Crashes);
    }

    [Fact]
    public void Cancel_BeforeSending_OpensNoTerminalAndRemembersNothing()
    {
        using var dialog = new Dialog();
        dialog.ViewModel.CancelCommand.Execute(null);

        Assert.True(dialog.Closed);
        Assert.Empty(dialog.Terminals.Sessions);
        Assert.Null(dialog.Settings.Current.ClaudeCodeFolder);
    }

    // ------------------------------------------------------------------ outcomes

    [Fact]
    public async Task NotInstalled_ShowsTheMessage_AndCopyStillWorks()
    {
        using var dialog = new Dialog(installed: false);
        await dialog.SendAsync();

        Assert.Contains("not installed", dialog.ViewModel.StatusText);
        Assert.Contains("\"Copy prompt\"", dialog.ViewModel.StatusText);
        Assert.False(dialog.Closed);
        Assert.Empty(dialog.Terminals.Sessions);
        dialog.ViewModel.CopyCommand.Execute(null);
        Assert.Equal("Fix it", dialog.Clipboard.LastSetText);
    }

    [Fact]
    public async Task NoShell_ShowsTheMessage()
    {
        using var dialog = new Dialog(shell: new NoShellEnvironment());
        await dialog.SendAsync();

        Assert.Contains("No PowerShell or Command Prompt", dialog.ViewModel.StatusText);
        Assert.False(dialog.Closed);
    }

    [Fact]
    public async Task CommandNotFound_ShowsTheMessage_AndCanBeSentAgain()
    {
        using var dialog = new Dialog();
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync();
        pty.Emit("\r\nclaude : The term 'claude' is not recognized as the name of a cmdlet\r\n");
        await send;

        Assert.Contains("could not start", dialog.ViewModel.StatusText);
        Assert.Equal("claude\r", pty.WrittenText);
        Assert.False(dialog.Closed);
        Assert.True(dialog.ViewModel.CanSend);
    }

    [Fact]
    public async Task TabClosed_ShowsTheMessage()
    {
        using var dialog = new Dialog();
        Task send = dialog.SendAsync();
        await dialog.StartClaudeAsync();
        dialog.Terminals.Close(dialog.Terminals.Sessions.Single());
        await send;

        Assert.Contains("tab was closed", dialog.ViewModel.StatusText);
        Assert.False(dialog.Closed);
    }

    [Fact]
    public async Task TimedOut_ShowsTheMessage_AndTypesNothing()
    {
        using var dialog = new Dialog(readyTimeout: TimeSpan.FromMilliseconds(300));
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync();
        await send;

        Assert.Contains("did not appear in time", dialog.ViewModel.StatusText);
        Assert.Contains("\"Copy prompt\"", dialog.ViewModel.StatusText);
        Assert.Equal("claude\r", pty.WrittenText);
    }

    // ------------------------------------------------------------------ the agent

    [Fact]
    public void Agent_IsClaudeCodeAtFirst()
    {
        using var dialog = new Dialog();
        Assert.Equal("claude", dialog.ViewModel.AgentText);
        Assert.StartsWith("Claude Code will work on the real files", dialog.ViewModel.FolderWarning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDefaultAgent_IsFilledIn_AndATypedOneChangesNoSetting()
    {
        using var dialog = new Dialog(agent: "agy");
        await dialog.Settings.SaveAsync(dialog.Settings.Current with { DefaultAgentCommand = "agy" });
        Assert.Equal("agy", dialog.ViewModel.AgentText);
        Assert.StartsWith("agy will work on the real files", dialog.ViewModel.FolderWarning, StringComparison.Ordinal);

        dialog.ViewModel.AgentText = "codex";
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync("codex");
        pty.Emit(PasteModeOn + "codex 1.0\r\n> ");
        await send;
        Assert.True(dialog.Closed);
        Assert.Equal("agy", dialog.Settings.Current.DefaultAgentCommand);
        Assert.Equal("agy", dialog.Reopen("agy").AgentText);
    }

    [Fact]
    public async Task ATypedAgent_IsStarted_AndTheNextDialogStartsWithClaudeAgain()
    {
        using var dialog = new Dialog();
        dialog.ViewModel.AgentText = " My-Agent.exe ";
        Assert.StartsWith("my-agent will work on the real files", dialog.ViewModel.FolderWarning, StringComparison.Ordinal);
        Task send = dialog.SendAsync();
        ClaudeReviewLauncherTests.ScriptedPty pty = await dialog.StartClaudeAsync("my-agent");
        pty.Emit(PasteModeOn + "my-agent 1.0\r\n> ");
        await send;

        Assert.Equal("my-agent\r\u001b[200~Fix it\u001b[201~", pty.WrittenText);
        Assert.True(dialog.Closed);
        Assert.Contains("typed into my-agent (not sent)", dialog.ViewModel.StatusText);
        Assert.Equal("claude", dialog.Reopen().AgentText);
    }

    [Fact]
    public async Task AnAgentThatIsNotInstalled_IsNamed()
    {
        using var dialog = new Dialog(missing: "nope");
        dialog.ViewModel.AgentText = "nope";
        await dialog.SendAsync();

        Assert.Contains("\"nope\" is not installed", dialog.ViewModel.StatusText);
        Assert.Empty(dialog.Terminals.Sessions);
    }

    [Theory]
    [InlineData("")]
    [InlineData("agy --yolo")]
    [InlineData("agy & dir")]
    [InlineData("C:\\tools\\agy.exe")]
    public void AnythingButACommandName_CannotBeSent(string typed)
    {
        using var dialog = new Dialog();
        dialog.ViewModel.AgentText = typed;
        Assert.False(dialog.ViewModel.SendCommand.CanExecute(null));
        Assert.Contains("agent", dialog.ViewModel.ProblemText);

        dialog.ViewModel.AgentText = "agy";
        Assert.True(dialog.ViewModel.CanSend);
    }

    // ------------------------------------------------------------------ the dialog

    [Fact]
    public void ALongPrompt_IsNotCut_ItCanOnlyBeCopied_AndTheReasonIsShown()
    {
        using var dialog = new Dialog();
        SendToClaudeCodeViewModel vm = dialog.ViewModel;
        vm.PromptText = new string('a', SendToClaudeCodeViewModel.MaxPromptBytes);
        Assert.True(vm.CanSend);

        vm.PromptText += "b";
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Contains("2.1 KB", vm.ProblemText);
        Assert.Contains("Copy prompt", vm.ProblemText);
        vm.CopyCommand.Execute(null);
        Assert.Equal(vm.PromptText, dialog.Clipboard.LastSetText);
    }

    [Theory]
    [InlineData("!dir")]
    [InlineData("  /clear")]
    [InlineData("# note")]
    [InlineData(" ")]
    public void APromptClaudeCodeReadsAsACommand_OrAnEmptyOne_CannotBeSent(string text)
    {
        using var dialog = new Dialog();
        dialog.ViewModel.PromptText = text;

        Assert.False(dialog.ViewModel.CanSend);
        Assert.NotNull(dialog.ViewModel.ProblemText);
    }

    [Fact]
    public async Task AFolderThatIsGone_StartsNothing()
    {
        using var dialog = new Dialog();
        dialog.ViewModel.AddFolder(Path.Combine(dialog.Folder, "gone"));
        await dialog.SendAsync();

        Assert.Contains("no longer exists", dialog.ViewModel.StatusText);
        Assert.Empty(dialog.Terminals.Sessions);
    }

    [Fact]
    public void PromptDirection_FollowsTheCardsText_NotTheEnglishFirstLine()
    {
        using var dialog = new Dialog();
        dialog.ViewModel.PromptText = "From my Maswadda pad (1 card):\n\n## مهمة\n\nأصلح الخطأ";
        Assert.Equal(FlowDirection.RightToLeft, dialog.ViewModel.PromptDirection);
        dialog.ViewModel.PromptText = "Fix it";
        Assert.Equal(FlowDirection.LeftToRight, dialog.ViewModel.PromptDirection);
    }

    // ------------------------------------------------------------------ helpers

    private static CanvasItemViewModel Card(BoardViewModel board, string title) => board.Items.Single(i => i.Title == title);

    private static ActionDescriptor? ActionOf(BoardViewModel board, CanvasItemViewModel card) =>
        card.GetActions(board.CreateActionContext()).SingleOrDefault(a => a.Id == SendToClaudeCodeActions.ActionId);

    private static string SecretText(string value)
    {
        var core = new SecretElementCore();
        core.SetValue(value, new DpapiSecretProtector());
        return core.Save();
    }

    private static CanvasItem Item(Guid pad, CanvasItemType type, string title, string? text, double x = 0, double y = 0, string? language = null) =>
        CanvasItem.Create(pad, type, title, CanvasRect.Create(x, y, 300, 200), StorageMode.VaultManaged, DateTimeOffset.UtcNow, text, codeLanguage: language);

    private sealed class NoShellEnvironment : IShellEnvironment
    {
        public bool FileExists(string path) => false;

        public string? GetEnvironmentVariable(string name) => null;

        public string GetFolderPath(Environment.SpecialFolder folder) => string.Empty;

        public string? ReadRegistryString(string keyPath, string valueName) => null;

        public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath) => [];
    }

    /// <summary>The dialog's view model over a scripted terminal and an empty project folder.</summary>
    private sealed class Dialog : IDisposable
    {
        private readonly ClaudeReviewLauncherTests.ScriptedPtyFactory _factory = new();
        private readonly ClaudeCodeReviewLauncher _launcher;

        public Dialog(bool installed = true, IShellEnvironment? shell = null, TimeSpan? readyTimeout = null, string agent = CliAgent.Default, params string[] missing)
        {
            Folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaSend_{Guid.NewGuid():N}")).FullName;
            Terminals = new TerminalSessionService(new ShellProfileCatalog(shell ?? new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), _factory, _ => null);
            _launcher = new ClaudeCodeReviewLauncher(
                Terminals,
                agent => installed && !missing.Contains(agent) ? new ClaudeCliLocation($@"C:\bin\{agent}.exe", OnPath: true) : null,
                ClaudeReviewLauncherTests.Fast with { ReadyTimeout = readyTimeout ?? TimeSpan.FromSeconds(10) });
            ViewModel = Reopen(agent);
            ViewModel.CloseRequested += (_, _) =>
            {
                Closed = true;
                ViewModel.Stop(); // as the window does
            };
        }

        public string Folder { get; }
        public TerminalSessionService Terminals { get; }
        public FakeClipboardPort Clipboard { get; } = new();
        public RecordingNotificationCenter Notifications { get; } = new();
        public InMemorySettingsService Settings { get; } = new();
        public List<TerminalSession> Revealed { get; } = [];
        public SendToClaudeCodeViewModel ViewModel { get; }
        public bool Closed { get; private set; }

        /// <summary>A new dialog over the same settings.</summary>
        public SendToClaudeCodeViewModel Reopen(string agent = CliAgent.Default) =>
            new(new CardPrompt("Fix it", 1, 0, 0), [Folder], _launcher, Terminals, Clipboard, Notifications, Settings, Revealed.Add, agent: agent);

        public Task SendAsync()
        {
            Assert.True(ViewModel.SendCommand.CanExecute(null));
            return ((AsyncRelayCommand)ViewModel.SendCommand).ExecuteAsync();
        }

        public async Task<ClaudeReviewLauncherTests.ScriptedPty> StartClaudeAsync(string command = "claude")
        {
            ClaudeReviewLauncherTests.ScriptedPty pty = await _factory.WaitForStartAsync();
            pty.Emit("PS C:\\project> ");
            await pty.WaitForWrittenAsync(command + "\r");
            return pty;
        }

        public void Dispose()
        {
            Terminals.Dispose();
            Directory.Delete(Folder, recursive: true);
        }
    }
}
