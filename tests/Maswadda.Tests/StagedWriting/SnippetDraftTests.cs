using System.Diagnostics;
using System.IO;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.TestWriting;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Validation;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Workspaces;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.StagedWriting;

/// <summary>The draft folder of a code card without a project: made, used unless changed, kept or lost on purpose, and cleaned up.</summary>
[Trait("Category", "Integration")]
public sealed class SnippetDraftTests : IDisposable
{
    private const string Python = "def add(a, b):\n    return a + b\n\n\ndef divide(a, b):\n    return a / b\n";
    private const string JavaScript = "function add(a, b) {\n  return a + b;\n}\n";
    private const string CSharp = "int Add(int a, int b) => a + b;\n\nprivate static int Twice(int a)\n{\n    return Add2(a);\n}\n\nstatic int Add2(int a) => a + a;\n";

    private readonly ITestOutputHelper _log;
    private readonly TempFolder _root = new("MswDraft");
    private readonly ProcessSandboxedCommandRunner _sandbox = new(CommandAllowlist.Default);
    private readonly IsolatedWorkspaceFactory _workspaces;
    private readonly QueuedCodeModel _model = new();
    private readonly FakeClipboardPort _clipboard = new();
    private readonly RecordingDialogs _dialogs = new();
    private readonly RecordingBridge _pad = new();
    private readonly TerminalSessionService _terminals =
        new(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), new ClaudeReviewLauncherTests.ScriptedPtyFactory(), _ => null);

    public SnippetDraftTests(ITestOutputHelper log)
    {
        _log = log;
        _workspaces = new IsolatedWorkspaceFactory(_sandbox, Path.Combine(_root.Path, "ws"));
    }

    public void Dispose()
    {
        _terminals.Dispose();
        _root.Dispose();
    }

    private StagedChangesViewModel Window(bool tests = true, IStagedWriterBoardBridge? pad = null)
    {
        var testWriter = new TestWriterExecutor(_workspaces, new SymbolFileIndexFactory(new IdrakKeywordSearch()), _model, new ValidationRunner(_sandbox, _workspaces, new ProjectDetector()));
        IStagedCodeTaskExecutor executor = tests ? testWriter : new StagedWriterExecutor(_workspaces, _model);
        return new StagedChangesViewModel(
            new StagedWriterServices(executor, _model, new ClaudeCodeReviewLauncher(_terminals, _ => null, ClaudeReviewLauncherTests.Fast), _terminals, _dialogs,
                new ClaudeReviewLauncherTests.SilentNotifications(), _clipboard, new FakeShellLauncher(), pad ?? _pad, tests ? new TestWriterPanelFactory(testWriter) : null, _workspaces),
            post: action => action(), runOnUi: work => work());
    }

    private static CodeTaskPacket Card(string code, string language, Guid? id = null) =>
        StagedWriterHost.WithTestGoal(new CodeTaskPacketBuilder(new Maswadda.Infrastructure.CodeCheck.LinkedFolderFileReader()).Build(new CodeTaskBuildRequest(
            [new CodeTaskSource(CodeTaskSourceKind.Code, code, "Sample", language, id ?? Guid.NewGuid())], [], CodeTaskOrigin.SelectedCards)));

    private int Workspaces => Directory.Exists(_workspaces.RootDirectory) ? Directory.GetDirectories(_workspaces.RootDirectory).Length : 0;

    // ------------------------------------------------------------------ prefill, override, cleanup

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CodeCardWithoutAFolder_GetsADraft_WhichIsDeletedOnClose(bool tests)
    {
        StagedChangesViewModel vm = Window(tests);
        vm.LoadRequest(new StagedWriterRequest(Card(Python, "python")));
        await vm.DraftReady;

        Assert.True(vm.IsUsingDraft);
        Assert.Equal(Python.TrimEnd(), File.ReadAllText(Path.Combine(vm.TargetFolder, "snippet.py")));
        Assert.StartsWith("Draft folder", vm.AvailabilityText, StringComparison.Ordinal);
        Assert.Contains("Python", vm.AvailabilityText, StringComparison.Ordinal);
        Assert.True(vm.ProposePlanCommand.CanExecute(null));
        Assert.Same(FolderChoice.Draft, vm.SelectedFolderChoice);
        string folder = vm.TargetFolder;

        Assert.True(await vm.ConfirmCloseAsync());
        Assert.Empty(_dialogs.Messages);              // nothing was written, so nothing is asked
        vm.Dispose();
        await vm.DraftCleanup;
        Assert.False(Directory.Exists(folder));
        Assert.Equal(0, Workspaces);
    }

    [Fact]
    public async Task ARealFolderWins_AndIsNeverDeleted_AndTheDraftCanBeChosenBack()
    {
        string real = Path.GetDirectoryName(_root.Write("real/keep.py", "x = 1\n"))!;
        StagedChangesViewModel vm = Window();
        vm.LoadRequest(new StagedWriterRequest(Card(Python, "python") with { TargetRepoFolder = real }));
        await vm.DraftReady;
        Assert.Equal(real, vm.TargetFolder);
        Assert.False(vm.IsUsingDraft);
        Assert.Equal(0, Workspaces);

        vm.SelectedFolderChoice = FolderChoice.Draft;
        await vm.DraftReady;
        string draft = vm.TargetFolder;
        Assert.True(vm.IsUsingDraft);

        vm.TargetFolder = real;                       // the user's own choice wins again
        Assert.False(vm.IsUsingDraft);
        Assert.Null(vm.SelectedFolderChoice);
        Assert.Equal(real, vm.BuildPacket().TargetRepoFolder);
        _model.CanRun = false;
        await ((AsyncRelayCommand)vm.ProposePlanCommand).ExecuteAsync();
        await vm.DraftCleanup;
        Assert.False(vm.IsDraftTask);
        Assert.True(vm.CanApplyToFolder);
        Assert.False(Directory.Exists(draft));

        await vm.ConfirmCloseAsync();
        vm.Dispose();
        await vm.DraftCleanup;
        Assert.True(File.Exists(Path.Combine(real, "keep.py")));
    }

    [Fact]
    public async Task ReusingTheWindowForAnotherCard_ReplacesTheDraft()
    {
        using StagedChangesViewModel vm = Window();
        vm.LoadRequest(new StagedWriterRequest(Card(Python, "python")));
        await vm.DraftReady;
        string first = vm.TargetFolder;
        vm.LoadRequest(new StagedWriterRequest(Card(JavaScript, "javascript")));
        await vm.DraftReady;
        await vm.DraftCleanup;

        Assert.NotEqual(first, vm.TargetFolder);
        Assert.False(Directory.Exists(first));
        Assert.True(File.Exists(Path.Combine(vm.TargetFolder, "snippet.js")));
    }

    [Fact]
    public async Task ACrashLeftover_IsRemovedAtTheNextStart_ButLinksAndForeignFoldersAreNot()
    {
        (SnippetDraftFolder? live, _) = await SnippetDraftFolder.CreateAsync(_workspaces, Card(Python, "python").Snippets, forTests: true);
        string root = _workspaces.RootDirectory;
        const string manifest = "{\"kind\":\"empty\",\"source\":\"\",\"deleteBranch\":false,\"purpose\":\"draft\",\"createdAt\":\"2026-01-01T00:00:00+00:00\",\"processId\":1}";
        _root.Write("ws/0badcafe/manifest.json", manifest);             // the app's marker, no lock: its process is gone
        _root.Write("ws/0badcafe/w/draft/snippet.py", Python);
        _root.Write("ws/not-ours/user.txt", "keep");                    // no marker
        Directory.SetCreationTimeUtc(Path.Combine(root, "not-ours"), DateTime.UtcNow.AddDays(-1));
        _root.Write("outside/manifest.json", manifest);
        _root.Write("outside/user.txt", "keep");
        string link = Path.Combine(root, "11111111");
        Junction(link, Path.Combine(_root.Path, "outside"));
        Junction(Path.Combine(root, "0badcafe", "w", "link"), Path.Combine(_root.Path, "outside"));

        Assert.Equal(1, await _workspaces.CleanupLeftoversAsync());

        Assert.False(Directory.Exists(Path.Combine(root, "0badcafe")));
        Assert.True(Directory.Exists(live!.Path), "a draft in use must survive");
        Assert.True(File.Exists(Path.Combine(root, "not-ours", "user.txt")));
        Assert.True(File.Exists(Path.Combine(_root.Path, "outside", "user.txt")));
        Directory.Delete(link);
        await live.DisposeAsync();
        Assert.False(Directory.Exists(live.Path));
    }

    private static void Junction(string link, string target)
    {
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    // ------------------------------------------------------------------ languages

    [Theory]
    [InlineData("typescript", "function add(a: number, b: number): number { return a + b; }", "TypeScript needs a project")]
    [InlineData("sql", "SELECT 1 FROM t", "can't make a draft folder for sql code")]
    public async Task ALanguageWithoutADraft_SaysWhy_AndAsksForAFolder(string language, string code, string reason)
    {
        using StagedChangesViewModel vm = Window();
        vm.LoadRequest(new StagedWriterRequest(Card(code, language)));
        await vm.DraftReady;

        Assert.Equal(string.Empty, vm.TargetFolder);
        Assert.Contains(reason, vm.AvailabilityText, StringComparison.Ordinal);
        Assert.Contains("hoose", vm.AvailabilityText, StringComparison.Ordinal);
        Assert.False(vm.ProposePlanCommand.CanExecute(null));
        Assert.Equal(0, Workspaces);
    }

    [Theory]
    [InlineData("csharp", Python, "python")]
    [InlineData("csharp", JavaScript, "javascript")]
    [InlineData("csharp", "const add = (a, b) => a + b;", "javascript")]
    [InlineData("csharp", "fn add(a: i32, b: i32) -> i32 {\n    a + b\n}", "rust")]
    [InlineData("csharp", "func Add(a int, b int) int {\n\treturn a + b\n}", "go")]
    [InlineData("csharp", "function add(a: number): number { return a; }", "typescript")]
    [InlineData("csharp", CSharp, "csharp")]
    [InlineData("csharp", "Console.WriteLine(\"hi\");", "csharp")]
    [InlineData("csharp", "x + 1", "csharp")]
    [InlineData("csharp", "public class A\n{\n    public int B { get; set; }\n    public string C() => \"function x(\";\n}", "csharp")]
    [InlineData("python", Python, "python")]
    [InlineData("markdown", Python, "markdown")]
    public void ACardsDefaultLanguage_DoesNotHideWhatTheCodeIs(string declared, string code, string expected) =>
        Assert.Equal(expected, CodeLanguageDetector.Resolve(declared, code));

    [Fact]
    public void DraftFiles_MakeTheCodeReachableFromTests_PerLanguage()
    {
        IReadOnlyDictionary<string, string> Files(string language, string code, bool tests = true) =>
            SnippetDraftFiles.Build(new CodeSnippet(code, language), tests, out _)!;

        IReadOnlyDictionary<string, string> cs = Files("csharp", "using System.Text;\n" + CSharp);
        Assert.StartsWith("using System.Text;\npublic partial class Snippet\n{\ninternal int Add(int a, int b)", cs["Snippet.cs"], StringComparison.Ordinal);
        Assert.Contains("\ninternal static int Twice(int a)", cs["Snippet.cs"], StringComparison.Ordinal);
        Assert.Contains("InternalsVisibleTo Include=\"Snippet.Tests\"", cs["Snippet.csproj"], StringComparison.Ordinal);
        Assert.Contains("<OutputType>Library<", cs["Snippet.csproj"], StringComparison.Ordinal);
        Assert.Contains("tests/**", cs["Directory.Build.props"], StringComparison.Ordinal);

        SnippetDraftFiles.Build(new CodeSnippet("var x = 1;\nConsole.WriteLine(x);", "csharp"), true, out string? note);
        Assert.Contains("program without a class", note, StringComparison.Ordinal);

        Assert.Contains("module.exports = { add };", Files("javascript", JavaScript)["snippet.js"], StringComparison.Ordinal);
        Assert.Equal(JavaScript, Files("javascript", JavaScript, tests: false)["snippet.js"]);
        Assert.DoesNotContain("module.exports", Files("javascript", "export const a = 1;\n")["snippet.mjs"], StringComparison.Ordinal);
        Assert.Contains("node --test", Files("javascript", JavaScript)["package.json"], StringComparison.Ordinal);

        IReadOnlyDictionary<string, string> rust = Files("rust", "#[derive(Debug)]\nstruct P;\n\nfn add(a: i32) -> i32 { a }\n\nfn main() {}\n");
        Assert.Equal("#[derive(Debug)]\npub struct P;\n\npub fn add(a: i32) -> i32 { a }\n\npub fn main() {}\n", rust["src/lib.rs"]);
        Assert.False(rust.ContainsKey("src/main.rs"));

        Assert.StartsWith("package snippet", Files("go", "func Add(a int) int { return a }")["snippet.go"], StringComparison.Ordinal);
        Assert.True(Files("python", Python).ContainsKey("pyproject.toml"));
    }

    // ------------------------------------------------------------------ the whole flow with the real toolchains

    [Fact]
    public Task Python_RunsWithUnittest() => WriteAndRun("python", "csharp", Python, "tests/test_snippet.py", TestFrameworkKind.Unittest,
        "```python\nimport unittest\nfrom snippet import add, divide\n\n\nclass SnippetTests(unittest.TestCase):\n    def test_adds(self):\n        self.assertEqual(add(2, 3), 5)\n\n    def test_zero(self):\n        \"\"\"Division by zero gives 0.\"\"\"\n        self.assertEqual(divide(1, 0), 0)\n```",
        "test_adds", "test_zero");

    [Fact]
    public Task JavaScript_RunsWithNodeTest() => WriteAndRun("node", "csharp", JavaScript, "tests/snippet.test.js", TestFrameworkKind.NodeTest,
        "```javascript\nimport test from 'node:test';\nimport assert from 'node:assert/strict';\nimport { add } from '../snippet.js';\n\ntest('adds numbers', () => assert.equal(add(2, 3), 5));\ntest('adds strings as zero', () => assert.equal(add('a', 1), 0));\n```",
        "adds numbers", "adds strings as zero");

    [Fact]
    public Task CSharp_RunsWithXunit() => WriteAndRun("dotnet", "csharp", CSharp, "tests/Snippet.Tests/SnippetTests.cs", TestFrameworkKind.XUnit,
        "```csharp\nusing Xunit;\n\npublic class SnippetTests\n{\n    [Fact]\n    public void Add_Sums() => Assert.Equal(5, new Snippet().Add(2, 3));\n\n    [Fact]\n    public void Twice_IsWrong() => Assert.Equal(0, Snippet.Twice(2));\n}\n```",
        "Add_Sums", "Twice_IsWrong");

    [Fact]
    public Task Rust_RunsWithCargoTest() => WriteAndRun("cargo", "csharp", "fn add(a: i32, b: i32) -> i32 {\n    a + b\n}\n", "tests/snippet_test.rs", TestFrameworkKind.CargoTest,
        "```rust\nuse snippet::add;\n\n#[test]\nfn adds() { assert_eq!(add(2, 3), 5); }\n\n#[test]\nfn wrong() { assert_eq!(add(1, 1), 0); }\n```",
        "adds", "wrong");

    [Fact]
    public Task Go_RunsWithGoTest() => WriteAndRun("go", "csharp", "func Add(a int, b int) int {\n\treturn a + b\n}\n", "snippet_test.go", TestFrameworkKind.GoTest,
        "```go\npackage snippet\n\nimport \"testing\"\n\nfunc TestAdds(t *testing.T) {\n\tif Add(2, 3) != 5 {\n\t\tt.Fatal(\"assertion failed\")\n\t}\n}\n\nfunc TestWrong(t *testing.T) {\n\tif Add(1, 1) != 0 {\n\t\tt.Fatal(\"assertion failed: got 2\")\n\t}\n}\n```",
        "TestAdds", "TestWrong");

    /// <summary>One passing and one failing test, from the card to the verdict; then the results are copied and saved.</summary>
    private async Task WriteAndRun(string tool, string cardLanguage, string code, string testFile, TestFrameworkKind framework, string tests, string passing, string failing)
    {
        Guid card = Guid.NewGuid();
        StagedChangesViewModel vm = Window();
        vm.LoadRequest(new StagedWriterRequest(Card(code, cardLanguage, card)));
        await vm.DraftReady;
        Assert.True(vm.IsUsingDraft, vm.AvailabilityText);
        string draft = vm.TargetFolder;
        _model.Replies.Enqueue($"C1: normal input\n  - {passing} @ {testFile}: normal\nC2: edge cases\n  - {failing} @ {testFile}: edge\n");
        _model.Replies.Enqueue(tests);
        await ((AsyncRelayCommand)vm.ProposePlanCommand).ExecuteAsync();
        var executor = (TestWriterPanelViewModel)vm.Panel!;
        Assert.Equal(CodeTaskSessionState.AwaitingPlanApproval, vm.State);
        Assert.Contains($"{failing} @ {testFile}", executor.PlanText, StringComparison.Ordinal);
        Assert.Contains(framework == TestFrameworkKind.Unittest ? "unittest" : framework == TestFrameworkKind.XUnit ? "xUnit" : "test", executor.FrameworkText, StringComparison.Ordinal);
        Assert.True(vm.IsDraftTask);
        vm.ApprovePlanCommand.Execute(null);
        while (vm.Execution!.CurrentStep!.Kind == CodeTaskStepKind.WriteFile)
        {
            await ((AsyncRelayCommand)vm.RunStepCommand).ExecuteAsync();
            Assert.True(vm.Execution.PendingResult!.Succeeded, vm.PendingSummary);
            vm.ApproveStepCommand.Execute(null);
        }

        if (!OnPath(tool))
        {
            _log.WriteLine($"SKIPPED the run: {tool} is not installed.");
        }
        else
        {
            await ((AsyncRelayCommand)vm.RunStepCommand).ExecuteAsync();
            _log.WriteLine($"RAN {tool}: {vm.PendingSummary}");
            Assert.True(executor.Verdicts.Select(v => v.Glyph).SequenceEqual(["✔", "✖"]), vm.PendingSummary + "\n" + vm.Execution.PendingResult!.Validation?.OutputTail);
            Assert.Single(executor.Failures);
            vm.ApproveStepCommand.Execute(null);
        }

        await vm.RefreshDiffsAsync();

        // Not saved yet: closing says what would be lost, and staying keeps it.
        _dialogs.Answer = false;
        Assert.False(await vm.ConfirmCloseAsync());
        Assert.Contains(testFile, Assert.Single(_dialogs.Messages), StringComparison.Ordinal);
        Assert.DoesNotContain(".csproj", _dialogs.Messages[0], StringComparison.Ordinal);
        Assert.True(Directory.Exists(draft));

        vm.CopyResultsCommand.Execute(null);
        Assert.Contains(passing, _clipboard.LastSetText, StringComparison.Ordinal);
        Assert.True(Directory.Exists(draft), "copying keeps the draft while the window is open");
        await ((AsyncRelayCommand)vm.SaveResultCardsCommand).ExecuteAsync();
        (Guid? source, string title, string text, string language) = Assert.Single(_pad.Cards);
        Assert.Equal((card, Path.GetFileName(testFile)), (source, title));
        Assert.Contains(passing, text, StringComparison.Ordinal);
        Assert.Equal(CodeLanguageDetector.FromExtension(testFile), language);
        Assert.Contains("linked to the original card", vm.StatusMessage, StringComparison.Ordinal);

        Assert.True(await vm.ConfirmCloseAsync());
        Assert.Single(_dialogs.Messages);             // everything is kept: no second question
        vm.Dispose();
        await vm.DraftCleanup;
        Assert.Equal(0, Workspaces);
    }

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator).Any(d => d.Length > 0 && File.Exists(Path.Combine(d.Trim('"'), tool + ".exe")));

    // ------------------------------------------------------------------ cards and offline packages

    [Fact]
    public async Task SavingOnTheRealPad_AddsALinkedCodeCard_AndLeavesTheOriginalAlone()
    {
        (ElementContentBoard host, _) = await ElementContentBoard.CreateWithPadAsync(
            new FakeVaultStorageService(Path.Combine(_root.Path, "Vault")), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), null, _ => []);
        using BoardViewModel board = host.Board;
        CanvasItemViewModel original = (await board.CreateElementAtAsync(CanvasItemType.Code, 10, 20, title: "Sample", textContent: Python, codeLanguage: "csharp", enterEditMode: false))!;
        var bridge = new BoardStagedWriterBridge(board);

        Assert.Equal(ResultCardOutcome.AddedAndLinked, await bridge.AddCodeCardAsync(original.Id, "test_snippet.py", "import unittest\n", "python", "Tests", 0));
        Assert.Equal(ResultCardOutcome.Added, await bridge.AddCodeCardAsync(Guid.NewGuid(), "other.py", "x = 1\n", "python", "Tests", 0));

        CanvasItemViewModel added = board.Items.Single(i => i.Title == "test_snippet.py");
        Assert.Equal("python", added.Model.CodeLanguage);
        ConnectionViewModel link = Assert.Single(board.Connections);
        Assert.Equal((original.Id, added.Id), (link.Model.SourceItemId, link.Model.TargetItemId));
        Assert.Equal((Python, "csharp"), (original.TextContent, original.Model.CodeLanguage));
    }

    [Fact]
    public void Unittest_OutputIsRead_WithTheFailuresPlace()
    {
        string line = new('=', 70);
        string dash = new('-', 70);
        string output = $"test_a (test_x.T.test_a) ... ok\r\ntest_b (test_x.T.test_b)\r\nSays more. ... FAIL\r\ntest_c (test_x.T.test_c) ... skipped 'later'\r\n\r\n{line}\r\nFAIL: test_b (test_x.T.test_b)\r\nSays more.\r\n{dash}\r\nTraceback (most recent call last):\r\n  File \"C:\\d\\tests\\test_x.py\", line 9, in test_b\r\n    self.assertEqual(1, 2)\r\nAssertionError: 1 != 2\r\n\r\n{dash}\r\nRan 3 tests in 0.001s\r\n\r\nFAILED (failures=1, skipped=1)\r\n";

        TestReport report = OutputDiagnosticsParser.ParseTestOutput(ValidationEcosystem.Python, output);

        Assert.Equal(new TestTotals(3, 1, 1, 1), report.Totals);
        TestFailure failure = Assert.Single(report.Failures);
        Assert.Equal(("test_b", "AssertionError: 1 != 2", "C:\\d\\tests\\test_x.py", (int?)9), (failure.Name, failure.Message, failure.FilePath, failure.Line));
        Assert.Equal([("test_a", false), ("test_c", true)], PythonTestRunner.PassedOrSkipped(output));
    }

    private sealed class RecordingBridge : IStagedWriterBoardBridge
    {
        public List<(Guid? Source, string Title, string Text, string Language)> Cards { get; } = [];

        public IReadOnlyList<FolderChoice> GetFolderShortcuts() => [];

        public Task<bool> AddRecordCardAsync(string title, string markdown) => Task.FromResult(true);

        public Task<ResultCardOutcome> AddCodeCardAsync(Guid? sourceCardId, string title, string code, string language, string linkLabel, int index)
        {
            Cards.Add((sourceCardId, title, code, language));
            return Task.FromResult(ResultCardOutcome.AddedAndLinked);
        }
    }

    private sealed class RecordingDialogs : IDialogService
    {
        public bool Answer { get; set; } = true;

        public List<string> Messages { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
        {
            Messages.Add(message);
            return Task.FromResult(Answer);
        }

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") =>
            Task.FromResult<string?>(initialValue);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
            Task.FromResult(choices.Count > 0 ? choices[0] : null);
    }
}
