using System.Text;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.TestWriting;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.TestWriting;

/// <summary>The sandbox runner as a script: each run writes a TRX report into the workspace and returns a result.</summary>
internal sealed class ScriptedValidationRunner : IValidationRunner
{
    public Queue<(string Name, string Outcome, string? Message, string? Stack)[]> Runs { get; } = new();

    /// <summary>How many report files were already in the reports folder when each run started (0 = cleared).</summary>
    public List<int> ReportsAtStart { get; } = [];

    public List<string> StagedTestTextAtRun { get; } = [];

    public string? WatchFile { get; set; }

    public Task<ValidationResult> RunAsync(ValidationRequest request, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public ValidationPlan Preview(string folder, ValidationOverride? userOverride = null) => throw new NotSupportedException();

    public Task<ValidationResult> RunInWorkspaceAsync(IIsolatedWorkspace workspace, ValidationRunOptions? options = null, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default)
    {
        string reports = Path.Combine(workspace.ArtifactsDirectory, "reports");
        ReportsAtStart.Add(Directory.Exists(reports) ? Directory.GetFiles(reports).Length : 0);
        if (WatchFile is not null)
        {
            string path = Path.Combine(workspace.RootPath, WatchFile.Replace('/', Path.DirectorySeparatorChar));
            StagedTestTextAtRun.Add(File.Exists(path) ? File.ReadAllText(path) : string.Empty);
        }

        progress?.Report(new ValidationProgress("Test", "dotnet test"));
        (string Name, string Outcome, string? Message, string? Stack)[] run = Runs.Dequeue();
        Directory.CreateDirectory(reports);
        var trx = new StringBuilder("<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><Results>");
        foreach ((string name, string outcome, string? message, string? stack) in run)
        {
            trx.Append($"<UnitTestResult testName=\"{name}\" outcome=\"{outcome}\">");
            if (message is not null)
            {
                string stackText = (stack ?? string.Empty).Replace("{root}", workspace.RootPath, StringComparison.Ordinal);
                trx.Append($"<Output><ErrorInfo><Message>{System.Security.SecurityElement.Escape(message)}</Message><StackTrace>{System.Security.SecurityElement.Escape(stackText)}</StackTrace></ErrorInfo></Output>");
            }

            trx.Append("</UnitTestResult>");
        }

        trx.Append("</Results></TestRun>");
        File.WriteAllText(Path.Combine(reports, $"run-{Guid.NewGuid():N}.trx"), trx.ToString());
        int failed = run.Count(r => r.Outcome == "Failed");
        return Task.FromResult(new ValidationResult
        {
            Status = failed > 0 ? ValidationStatus.Failed : ValidationStatus.Passed,
            Ecosystem = ValidationEcosystem.DotNet,
            Target = "staging copy",
            Command = "dotnet build → dotnet test",
            Totals = new TestTotals(run.Length, run.Length - failed, failed, 0)
        });
    }
}

/// <summary>Agent Q's test writer on J's session with a fake model, on a throwaway repo (staging copy via L's real workspace).</summary>
[Trait("Category", "Integration")]
public sealed class TestWriterExecutorTests : IDisposable
{
    private const string TestFile = "tests/Calc.Tests/CalculatorTests.cs";
    private const string ProductFile = "src/Calc/Calculator.cs";
    private const string ProductCode = "namespace Calc;\n\npublic class Calculator\n{\n    public int Add(int a, int b) => a + b;\n\n    public int Divide(int a, int b) => a / b;\n}\n";
    private const string PlanReply = """
        C1: Add(2, 3) returns 5
          - Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs: adds 2 and 3
        C2: Divide by zero throws DivideByZeroException
          - Divide_ByZero_Throws @ tests/Calc.Tests/CalculatorTests.cs: divides by zero
          - Divide_Sneaky @ src/Calc/Calculator.cs: (a product path the model should not have planned)
        """;
    private const string TestsV1 = "```csharp\nusing Calc;\nusing Xunit;\n\npublic class CalculatorTests\n{\n    [Fact]\n    public void Add_ReturnsSum() => Assert.Equal(5, new Calculator().Add(2, 3));\n\n    [Fact]\n    public void Divide_ByZero_Throws() { Calculator c = null!; Assert.Throws<DivideByZeroException>(() => c.Divide(1, 0)); }\n}\n```";
    private const string TestsV2 = "```csharp\nusing Calc;\nusing Xunit;\n\npublic class CalculatorTests\n{\n    [Fact]\n    public void Add_ReturnsSum() => Assert.Equal(5, new Calculator().Add(2, 3));\n\n    [Fact]\n    public void Divide_ByZero_Throws() => Assert.Throws<DivideByZeroException>(() => new Calculator().Divide(1, 0));\n}\n```";

    private readonly TempRepo _repo = new();
    private readonly QueuedCodeModel _model = new();
    private readonly ScriptedValidationRunner _runner = new() { WatchFile = TestFile };

    public TestWriterExecutorTests()
    {
        _repo.Write("src/Calc/Calc.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
        _repo.Write(ProductFile, ProductCode);
        _repo.Write("tests/Calc.Tests/Calc.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.12.0\" /><PackageReference Include=\"xunit\" Version=\"2.9.2\" /></ItemGroup><ItemGroup><ProjectReference Include=\"..\\..\\src\\Calc\\Calc.csproj\" /></ItemGroup></Project>\n");
        _repo.Commit("initial");
    }

    public void Dispose() => _repo.Dispose();

    private CodeTaskPacket Packet() => new()
    {
        Goal = "Calculator adds and divides safely.",
        AcceptanceCriteria = ["Add(2, 3) returns 5", "Divide by zero throws DivideByZeroException"],
        TargetRepoFolder = _repo.RepoFolder,
        LinkedFolders = [_repo.RepoFolder]
    };

    private static CodeTaskExecutionRequest Request(CodeTaskPacket packet, AiModelTier tier = AiModelTier.Large) =>
        new(packet, null, ClaudeCodePromptRenderer.Render(packet), tier);

    private TestWriterExecutor Executor(IValidationRunner? runner = null) => new(_repo.CreateWorkspaces(), new SymbolFileIndexFactory(new IdrakKeywordSearch()), _model, runner ?? _runner);

    private static (string, string, string?, string?)[] Passed(params string[] names) =>
        names.Select(n => ("Calc.Tests.CalculatorTests." + n, "Passed", (string?)null, (string?)null)).ToArray();

    private static readonly (string, string, string?, string?) DivideCrashesInTest =
        ("Calc.Tests.CalculatorTests.Divide_ByZero_Throws", "Failed", "System.NullReferenceException : Object reference not set to an instance of an object.",
         "   at CalculatorTests.Divide_ByZero_Throws() in {root}\\tests\\Calc.Tests\\CalculatorTests.cs:line 11");

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void RegistersBesideTheCodeWriter_AndNeedsAFolderAndCriteria()
    {
        TestWriterExecutor executor = Executor();
        var registry = new CodeTaskExecutorRegistry([new StagedWriterExecutor(_repo.CreateWorkspaces()), executor]);

        Assert.Equal(2, registry.AvailableFor(Packet()).Count);
        Assert.Same(executor, registry.Find(TestWriterExecutor.ExecutorId));
        Assert.Equal(CodeTaskExecutorKind.TestWriter, executor.Kind);
        Assert.Equal(AiModelTier.Large, executor.DefaultTier);
        Assert.Equal("Write & run tests for this task…", executor.DisplayName);
        Assert.False(executor.GetAvailability(Packet() with { TargetRepoFolder = null }).IsAvailable);
        Assert.False(executor.GetAvailability(Packet() with { Goal = "", AcceptanceCriteria = [] }).IsAvailable);
    }

    [Fact]
    public async Task FullFlow_PlanWriteRunFixRunApply_WritesOnlyTheApprovedTestFile()
    {
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request);
        string statusBefore = _repo.Git("status", "--porcelain");
        _model.Replies.Enqueue(PlanReply);
        _model.Replies.Enqueue(TestsV1);
        _model.Replies.Enqueue(TestsV2);

        // 1-2. Read the code and plan: read-only, mapped per criterion, product path refused.
        await session.PlanAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingPlanApproval, session.State);
        Assert.Equal(statusBefore, _repo.Git("status", "--porcelain"));
        Assert.False(Directory.Exists(_repo.StagingRoot));
        Assert.Equal(CodeModelPurpose.WriteCode, _model.Requests[0].Purpose);
        Assert.Equal(AiModelTier.Large, _model.Requests[0].Tier);
        Assert.Contains("public int Divide", _model.Requests[0].UserPrompt, StringComparison.Ordinal);   // the code under test is in the prompt
        Assert.Equal([CodeTaskStepKind.WriteFile, CodeTaskStepKind.Validate, CodeTaskStepKind.Review, CodeTaskStepKind.Validate], session.Plan!.Steps.Select(s => s.Kind));
        Assert.Equal([TestFile], session.Plan.Steps[0].TargetFiles);
        Assert.Contains(session.Plan.Risks, r => r.StartsWith("Refused: src/Calc/Calculator.cs", StringComparison.Ordinal));
        TestWriterSnapshot planned = executor.StateFor(request)!;
        Assert.Equal(TestFrameworkKind.XUnit, planned.Analysis!.Framework.Framework);
        Assert.Contains(ProductFile, planned.Analysis.Summary, StringComparison.Ordinal);
        Assert.Equal(["Add_ReturnsSum"], planned.Plan.CasesFor(1).Select(c => c.Name));
        Assert.Equal(["Divide_ByZero_Throws"], planned.Plan.CasesFor(2).Select(c => c.Name));

        // 3. Write the test file into the staging copy (a diff, not the repo).
        session.ApprovePlan();
        await session.RunNextStepAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, session.State);
        CodeFileChange written = Assert.Single(session.PendingResult!.Changes);
        Assert.Equal(CodeFileChangeKind.Add, written.Kind);
        Assert.Contains("+public class CalculatorTests", written.UnifiedDiff, StringComparison.Ordinal);
        Assert.False(File.Exists(_repo.PathOf(TestFile)));
        session.ApproveStep();

        // 4. Run (only on the user's click): C1 passes, C2's test fails.
        _runner.Runs.Enqueue([.. Passed("Add_ReturnsSum"), DivideCrashesInTest]);
        await session.RunNextStepAsync();
        Assert.NotNull(session.PendingResult!.Validation);
        TestVerdict first = executor.StateFor(request)!.Verdict!;
        Assert.Equal(CriterionVerdictKind.CoveredPassing, first.Criteria[0].Kind);
        Assert.Equal(CriterionVerdictKind.Failing, first.Criteria[1].Kind);
        Assert.Single(first.Failures);

        // 5. Fix the TESTS on request: a diff, not run yet, not approvable until run.
        await session.RedoStepAsync(TestWriterExecutor.FixTestsCommand);
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, session.State);
        Assert.False(session.PendingResult!.Succeeded);
        CodeFileChange fix = Assert.Single(session.PendingResult.Changes);
        Assert.Equal(TestFile, fix.RelativePath);
        Assert.Contains("+    public void Divide_ByZero_Throws() => Assert.Throws", fix.UnifiedDiff, StringComparison.Ordinal);
        Assert.True(executor.StateFor(request)!.HasPendingFix);
        Assert.Single(_runner.ReportsAtStart);                                        // fixing ran nothing

        // Run again approves the fix and runs; old reports are cleared first.
        _runner.Runs.Enqueue(Passed("Add_ReturnsSum", "Divide_ByZero_Throws"));
        await session.RedoStepAsync(TestWriterExecutor.RunAgainCommand);
        Assert.True(session.PendingResult!.Succeeded);
        Assert.Equal([0, 0], _runner.ReportsAtStart);
        Assert.Contains("new Calculator().Divide(1, 0)", _runner.StagedTestTextAtRun[1], StringComparison.Ordinal);   // the fix survived the redo
        TestWriterSnapshot ran = executor.StateFor(request)!;
        Assert.All(ran.Verdict!.Criteria, c => Assert.Equal(CriterionVerdictKind.CoveredPassing, c.Kind));
        Assert.Equal([TestIterationKind.Run, TestIterationKind.Fix, TestIterationKind.Run], ran.Iterations.Select(i => i.Kind));
        Assert.Equal(TestIterationStatus.Accepted, ran.Iterations[1].Status);
        Assert.Equal(2, ran.RunCount);
        Assert.Equal(1, ran.FixCount);
        session.ApproveStep();

        // 6-7. Skip the optional review and the final run, then apply: only the test file lands in the repo.
        session.SkipStep();
        session.SkipStep();
        Assert.Equal(CodeTaskSessionState.ReadyToApply, session.State);
        await session.ApplyAsync();
        Assert.Equal(CodeTaskSessionState.Completed, session.State);
        Assert.Equal([TestFile], session.ApplyResult!.AppliedFiles);
        Assert.Contains("new Calculator().Divide(1, 0)", _repo.Read(TestFile), StringComparison.Ordinal);
        Assert.Equal(ProductCode, Normalize(_repo.Read(ProductFile)));
        await executor.DiscardAsync(request);
    }

    [Fact]
    public async Task DiscardFix_PutsTheTestFileBack_AndLogsTheIteration()
    {
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request);
        _model.Replies.Enqueue(PlanReply);
        _model.Replies.Enqueue(TestsV1);
        _model.Replies.Enqueue(TestsV2);
        await session.PlanAsync();
        session.ApprovePlan();
        await session.RunNextStepAsync();
        session.ApproveStep();
        _runner.Runs.Enqueue([.. Passed("Add_ReturnsSum"), DivideCrashesInTest]);
        await session.RunNextStepAsync();
        await session.RedoStepAsync(TestWriterExecutor.FixTestsCommand);
        string fixedText = (await executor.SessionFor(request)!.ReadStagedTextAsync(TestFile))!;

        await session.RedoStepAsync(TestWriterExecutor.DiscardFixCommand);

        string restored = (await executor.SessionFor(request)!.ReadStagedTextAsync(TestFile))!;
        Assert.Contains("Calculator c = null!", restored, StringComparison.Ordinal);
        Assert.NotEqual(fixedText, restored);
        Assert.Empty(session.PendingResult!.Changes);                                              // the run step changed nothing now
        TestWriterSnapshot state = executor.StateFor(request)!;
        Assert.False(state.HasPendingFix);
        Assert.Equal(TestIterationStatus.Discarded, state.Iterations.Single(i => i.Kind == TestIterationKind.Fix).Status);
        Assert.Single(_runner.ReportsAtStart);
        await executor.DiscardAsync(request);
    }

    [Fact]
    public async Task AFailedTest_GivesAFailingVerdict_AndOnlyTheModelDecidesWhatToFix()
    {
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request);
        _model.Replies.Enqueue(PlanReply);
        _model.Replies.Enqueue(TestsV2);
        await session.PlanAsync();
        session.ApprovePlan();
        await session.RunNextStepAsync();
        session.ApproveStep();
        _runner.Runs.Enqueue([.. Passed("Add_ReturnsSum"),
            ("Calc.Tests.CalculatorTests.Divide_ByZero_Throws", "Failed", "Assert.Throws() Failure: No exception was thrown", null)]);
        await session.RunNextStepAsync();
        int requestsBefore = _model.Requests.Count;
        _model.Replies.Enqueue(TestsV1);

        await session.RedoStepAsync(TestWriterExecutor.FixTestsCommand);

        Assert.Equal(requestsBefore + 1, _model.Requests.Count);
        Assert.Contains("keep its expectation unchanged", _model.Requests[^1].SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("No exception was thrown", _model.Requests[^1].UserPrompt, StringComparison.Ordinal);
        TestVerdict verdict = executor.StateFor(request)!.Verdict!;
        Assert.Equal(CriterionVerdictKind.Failing, verdict.Criteria[1].Kind);
        Assert.Contains("No exception was thrown", verdict.Criteria[1].Evidence[0], StringComparison.Ordinal);
        await executor.DiscardAsync(request);
    }

    [Fact]
    public async Task EditedPlan_IsParsedWithoutAModel_AndRefusesProductPaths()
    {
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request);
        _model.Replies.Enqueue(PlanReply);
        await session.PlanAsync();
        int requests = _model.Requests.Count;

        await session.PlanAsync(TestWriterExecutor.EditedPlanPrefix + "\n" + """
            C1: Add(2, 3) returns 5
              - Adds_Two_Numbers @ tests/Calc.Tests/MathTests.cs
              - Hack @ src/Calc/Calculator.cs
            C2: Divide by zero throws DivideByZeroException
              ! not testable: decided by a person
            """);

        Assert.Equal(requests, _model.Requests.Count);
        Assert.Equal(["tests/Calc.Tests/MathTests.cs"], session.Plan!.Steps.Where(s => s.Kind == CodeTaskStepKind.WriteFile).SelectMany(s => s.TargetFiles));
        Assert.Contains(session.Plan.Risks, r => r.StartsWith("Refused: src/Calc/Calculator.cs", StringComparison.Ordinal));
        TestWriterSnapshot state = executor.StateFor(request)!;
        Assert.False(state.Plan.Criteria[1].IsTestable);
        Assert.Contains("! not testable: decided by a person", state.PlanText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProductCodeProtection_FileStepsReviewAndApplyRefuseNonTestFiles()
    {
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        _model.Replies.Enqueue(PlanReply);
        CodeTaskPlan plan = await executor.PlanAsync(request, null, null, CancellationToken.None);

        // A forged plan step that targets product code is refused (nothing is written, no model call).
        var forged = new CodeTaskPlan("forged", [new CodeTaskPlanStep("file-x", "Write product", "", CodeTaskStepKind.EditFile, [ProductFile]), .. plan.Steps], []);
        int requests = _model.Requests.Count;
        CodeTaskStepResult refused = await executor.ExecuteStepAsync(new CodeTaskStepContext(request, forged, forged.Steps[0], [], null, null), null, CancellationToken.None);
        Assert.False(refused.Succeeded);
        Assert.StartsWith("Refused:", refused.Summary, StringComparison.Ordinal);
        Assert.Equal(requests, _model.Requests.Count);
        Assert.Equal(ProductCode, Normalize((await executor.SessionFor(request)!.ReadStagedTextAsync(ProductFile))!));

        // Claude Code's review may change test files only: its product edit is put back.
        var host = new EditingReviewHost(root =>
        {
            // A real review takes seconds; staying past one file-time tick keeps P's "untouched since staging" check exact.
            Thread.Sleep(60);
            File.WriteAllText(Path.Combine(root, "src", "Calc", "Calculator.cs"), "// rewritten by the review\n");
            Directory.CreateDirectory(Path.Combine(root, "tests", "Calc.Tests"));
            File.WriteAllText(Path.Combine(root, "tests", "Calc.Tests", "ReviewTests.cs"), "public class ReviewTests { }\n");
        });
        CodeTaskPlanStep review = plan.Steps.Single(s => s.Kind == CodeTaskStepKind.Review);
        CodeTaskStepResult reviewed = await executor.ExecuteStepAsync(new CodeTaskStepContext(request, plan, review, [], null, host), null, CancellationToken.None);
        Assert.Equal(["tests/Calc.Tests/ReviewTests.cs"], reviewed.Changes.Select(c => c.RelativePath));
        Assert.Contains("Refused Claude Code's change to src/Calc/Calculator.cs", reviewed.Log, StringComparison.Ordinal);
        Assert.Equal(ProductCode, Normalize((await executor.SessionFor(request)!.ReadStagedTextAsync(ProductFile))!));
        Assert.Contains("never modify product code", Assert.Single(host.Prompts), StringComparison.Ordinal);

        // Apply holds back any non-test change that reached the approved results.
        var smuggled = new CodeTaskStepResult("x", true, "smuggled", [new CodeFileChange(ProductFile, CodeFileChangeKind.Modify, ProductCode, "// evil\n")]);
        CodeTaskApplyResult applied = await executor.ApplyAsync(new CodeTaskApplyContext(request, plan, [reviewed, smuggled], host), null, CancellationToken.None);
        Assert.True(applied.AppliedFiles.SequenceEqual(["tests/Calc.Tests/ReviewTests.cs"]), applied.Summary);
        Assert.Contains("held back", applied.Summary, StringComparison.Ordinal);
        Assert.Equal(ProductCode, Normalize(_repo.Read(ProductFile)));
        Assert.True(File.Exists(_repo.PathOf("tests/Calc.Tests/ReviewTests.cs")));
        Assert.NotEmpty(executor.StateFor(request)!.RefusedPaths);
        await executor.DiscardAsync(request);
    }

    [Fact]
    public async Task CantRun_PlansNoTests_SaysWhatIsMissing_AndTakesATypedPlan()
    {
        _model.CanRun = false;
        TestWriterExecutor executor = Executor();
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request);

        await session.PlanAsync();

        Assert.Empty(_model.Requests);
        Assert.Contains(session.Plan!.Risks, r => r.Contains("Can't run", StringComparison.Ordinal));
        TestWriterSnapshot state = executor.StateFor(request)!;
        Assert.Empty(state.Plan.Cases);
        Assert.Equal(2, state.Plan.Criteria.Count);
        Assert.DoesNotContain(session.Plan.Steps, s => s.Kind == CodeTaskStepKind.WriteFile);

        await session.PlanAsync(TestWriterExecutor.EditedPlanPrefix + "\nC1: a\n  - Add_ReturnsSum @ " + TestFile + ": typed\n");
        Assert.Equal("Add_ReturnsSum", Assert.Single(executor.StateFor(request)!.Plan.Cases).Name);
        session.ApprovePlan();
        await session.RunNextStepAsync();
        Assert.False(session.PendingResult!.Succeeded);
        Assert.Contains("Can't run", session.PendingResult.Summary, StringComparison.Ordinal);
        Assert.Contains("Skip this step", session.PendingResult.Log, StringComparison.Ordinal);
        Assert.Empty(_model.Requests);
        session.SkipStep();
        Assert.Equal(TestWriterExecutor.RunStepId, session.CurrentStep!.Id);
        await executor.DiscardAsync(request);
    }

    [Fact]
    public async Task Window_HostsTheTestWriter_WithItsPanel_LargeTierFirst_AndTheIterationButtons()
    {
        var factory = new ClaudeReviewLauncherTests.ScriptedPtyFactory();
        using var terminals = new TerminalSessionService(new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), factory, _ => null);
        TestWriterExecutor executor = Executor();
        var services = new StagedWriterServices(
            executor,
            _model,
            new ClaudeCodeReviewLauncher(terminals, () => null, ClaudeReviewLauncherTests.Fast),
            terminals,
            new ClaudeReviewLauncherTests.AlwaysYesDialogs(),
            new ClaudeReviewLauncherTests.SilentNotifications(),
            new FakeClipboardPort(),
            new FakeShellLauncher(),
            new NullStagedWriterBoardBridge(),
            new TestWriterPanelFactory(executor));
        using var vm = new StagedChangesViewModel(services, post: action => action(), runOnUi: work => work());
        vm.LoadRequest(new StagedWriterRequest(Packet(), ExecutorId: TestWriterExecutor.ExecutorId));
        var panel = Assert.IsType<TestWriterPanelViewModel>(vm.Panel);

        Assert.Equal("Write & run tests for this task", vm.WindowTitle);
        Assert.Equal(AiModelTier.Large, vm.SelectedTier.Tier);
        Assert.Equal([AiModelTier.Large, AiModelTier.Standard, AiModelTier.Tiny], vm.TierOptions.Select(t => t.Tier));
        vm.SelectedTier = vm.TierOptions.Single(t => t.Tier == AiModelTier.Tiny);
        Assert.Contains("Quality warning", vm.ReadinessText, StringComparison.Ordinal);

        _model.Replies.Enqueue(PlanReply);
        _model.Replies.Enqueue(TestsV1);
        await ((AsyncRelayCommand)vm.ProposePlanCommand).ExecuteAsync();
        Assert.True(panel.IsPlanStage);
        Assert.Contains("Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs", panel.PlanText, StringComparison.Ordinal);
        Assert.Contains("xUnit", panel.FrameworkText, StringComparison.Ordinal);
        Assert.False(panel.FixTestsCommand.CanExecute(null));

        vm.ApprovePlanCommand.Execute(null);
        await ((AsyncRelayCommand)vm.RunStepCommand).ExecuteAsync();
        vm.ApproveStepCommand.Execute(null);
        _runner.Runs.Enqueue([.. Passed("Add_ReturnsSum"), DivideCrashesInTest]);
        await ((AsyncRelayCommand)vm.RunStepCommand).ExecuteAsync();

        Assert.True(panel.HasVerdict);
        Assert.Equal(["✔", "✖"], panel.Verdicts.Select(v => v.Glyph));
        Assert.True(panel.IsRunStageAwaiting);
        Assert.True(panel.FixTestsCommand.CanExecute(null));
        Assert.False(panel.DiscardFixCommand.CanExecute(null));
        Assert.Contains("NullReference", panel.Failures.Single().Message, StringComparison.Ordinal);
        Assert.Contains("Runs: 1", panel.IterationSummary, StringComparison.Ordinal);
        Assert.Equal("Tests", panel.RecordTitlePrefix);
        Assert.Contains("## Verdict per acceptance criterion", panel.RecordAppendix, StringComparison.Ordinal);
        Assert.Contains("## Iterations", panel.RecordAppendix, StringComparison.Ordinal);
        Assert.Contains("Add_ReturnsSum @ tests/Calc.Tests/CalculatorTests.cs", panel.RecordAppendix, StringComparison.Ordinal);
        await executor.DiscardAsync(vm.Execution!.Request);
    }

    private sealed class EditingReviewHost(Action<string> edits) : ICodeTaskExecutionHost, IClaudeCodeReviewHost
    {
        public List<string> Prompts { get; } = [];

        public Task OpenTerminalAsync(string workingDirectory, string? commandLine, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);

        public Task<string> StartClaudeReviewAsync(string workingDirectory, string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            edits(workingDirectory);
            return Task.FromResult("Claude Code started (test).");
        }

        public Task<bool> WaitForReviewFinishedAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
}
