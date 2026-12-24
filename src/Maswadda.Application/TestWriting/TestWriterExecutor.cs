using System.Text;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Application.TestWriting;

/// <summary>What happened in one iteration of a run step.</summary>
public enum TestIterationKind
{
    /// <summary>The tests ran in the sandbox.</summary>
    Run = 0,

    /// <summary>The model proposed fixes to failing tests.</summary>
    Fix = 1
}

/// <summary>Where a fix proposal stands.</summary>
public enum TestIterationStatus
{
    /// <summary>A run that finished.</summary>
    Done = 0,

    /// <summary>A fix written into the staging copy, waiting for the user.</summary>
    Proposed = 1,

    /// <summary>The user ran the fix (Run again), which approves it.</summary>
    Accepted = 2,

    /// <summary>The user discarded the fix; the files went back.</summary>
    Discarded = 3
}

/// <summary>One entry of the iteration log shown in the panel.</summary>
public sealed record TestIteration(int Number, TestIterationKind Kind, string StepId, DateTimeOffset At, string Summary, IReadOnlyList<string> Files, TestIterationStatus Status);

/// <summary>A read-only view of the test writer's state for one request (for the panel).</summary>
public sealed record TestWriterSnapshot(
    TestWriterAnalysis? Analysis,
    TestPlan Plan,
    string PlanText,
    IReadOnlyList<string> PlanNotes,
    IReadOnlyList<TestIteration> Iterations,
    TestVerdict? Verdict,
    ValidationResult? LastResult,
    bool HasPendingFix,
    IReadOnlyList<string> RefusedPaths)
{
    public int RunCount => Iterations.Count(i => i.Kind == TestIterationKind.Run);

    public int FixCount => Iterations.Count(i => i.Kind == TestIterationKind.Fix);
}

/// <summary>
/// The Large-tier test writer and task validator, agent Q's <see cref="ICodeTaskExecutor"/> beside agent P's code writer,
/// driven step by step by agent J's <see cref="CodeTaskExecutionSession"/>:
/// <list type="number">
/// <item>Plan (read-only): reads the codebase with the code index, detects the test framework, and proposes a test plan
/// that maps test cases to each acceptance criterion. The user edits the plan text and approves it.</item>
/// <item>One step per test file: the model writes it into the isolated staging copy; each is a diff the user approves,
/// redoes (regenerate, with an instruction) or skips (reject).</item>
/// <item>Run the tests: only when the user clicks Run, in L's sandbox; the result is a per-criterion verdict
/// (✔ covered and passing, ✖ failing: the code doesn't meet it, ⚠ not testable / not verified) with evidence, and each
/// failure is diagnosed as a test bug or a code problem.</item>
/// <item>Iterate on request: "Fix failing tests" proposes fixes to TEST files only (a diff), "Run again" approves and
/// runs them, "Discard fix" puts the files back. Nothing loops on its own.</item>
/// <item>Optional Claude Code review of the tests (P's interactive review step), then a final run and verdict.</item>
/// <item>Apply writes only the approved test files to the repo (P's 3-way merge and confirmations).</item>
/// </list>
/// Product code is never modified: non-test paths are refused when planning, writing, collecting the review and applying.
/// </summary>
public sealed class TestWriterExecutor : StagedCodeTaskExecutorBase
{
    public const string ExecutorId = "test-writer";
    public const string RunStepId = "run-tests";
    public const string ReviewStepId = "review-tests";
    public const string FinalRunStepId = "final-run";

    /// <summary>Redo feedback on a run step: ask the model to fix the failing tests (test files only).</summary>
    public const string FixTestsCommand = "@fix-tests";

    /// <summary>Redo feedback on a run step: approve the proposed fix and run the tests again.</summary>
    public const string RunAgainCommand = "@run-again";

    /// <summary>Redo feedback on a run step: discard the proposed fix (the files go back).</summary>
    public const string DiscardFixCommand = "@discard-fix";

    /// <summary>Prefix of plan feedback that carries the user's edited plan text (parsed without a model).</summary>
    public const string EditedPlanPrefix = "@plan";

    private readonly ICodeSearchIndexFactory _indexFactory;
    private readonly Func<DateTimeOffset> _now;

    public TestWriterExecutor(
        IIsolatedWorkspaceFactory workspaces,
        ICodeSearchIndexFactory indexFactory,
        ICodeCheckModelPort? model = null,
        IValidationRunner? validation = null,
        Func<DateTimeOffset>? clock = null)
        : base(workspaces, model, validation, clock)
    {
        _indexFactory = indexFactory ?? throw new ArgumentNullException(nameof(indexFactory));
        _now = clock ?? (() => DateTimeOffset.Now);
    }

    public override string Id => ExecutorId;

    public override string DisplayName => "Write & run tests for this task…";

    public override string Description =>
        "Read the code (read-only), plan tests per acceptance criterion, write them file by file in a staging copy, run them in the sandbox when you click Run, fix the TESTS on request, and give a verdict per criterion. Only test files are ever written.";

    public override CodeTaskExecutorKind Kind => CodeTaskExecutorKind.TestWriter;

    public override AiModelTier DefaultTier => TestWriterTiers.Default;

    protected override string StagingLabel => "tests";

    public override CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (string.IsNullOrWhiteSpace(packet.TargetRepoFolder))
        {
            return new CodeTaskExecutorAvailability(false, "No folder is chosen for this task.",
                "Choose a project folder (it need not be a git repository), or add a Folder card to the pad.");
        }

        if (!Directory.Exists(packet.TargetRepoFolder))
        {
            return new CodeTaskExecutorAvailability(false, $"The target folder does not exist: {packet.TargetRepoFolder}", "Pick another target folder.");
        }

        if (packet.AcceptanceCriteria.Count == 0 && string.IsNullOrWhiteSpace(packet.Goal))
        {
            return new CodeTaskExecutorAvailability(false, "The task has no goal and no acceptance criteria to test.",
                "Write the acceptance criteria (one per line) so each can get its tests and its verdict.");
        }

        return new CodeTaskExecutorAvailability(true, Validation is null
            ? "Writes tests in a staging copy; the sandbox runner is not available, so tests cannot be run here."
            : "Writes tests in a staging copy and runs them in the sandbox when you click Run; your repo changes only when you apply, and only test files.");
    }

    // ------------------------------------------------------------------ plan (read-only)

    public override async Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CodeTaskExecutorAvailability availability = GetAvailability(request.Packet);
        if (!availability.IsAvailable)
        {
            throw new InvalidOperationException(availability.Reason + (availability.Fix is null ? string.Empty : " " + availability.Fix));
        }

        string root = request.TargetRepoFolder!;
        var run = (TestRun)RunFor(request);
        if (run.Analysis is null)
        {
            progress?.Report(new CodeTaskProgress("Reading the codebase (read-only): test framework, relevant files…", 5));
            run.Analysis = await Task.Run(() => CodebaseReader.ReadAsync(root, request.Packet, _indexFactory, ct), ct).ConfigureAwait(false);
        }

        TestWriterAnalysis analysis = run.Analysis;
        var policy = new TestPathPolicy(analysis.Framework);
        run.Policy = policy;
        IReadOnlyList<string> criteria = CriteriaOf(request.Packet);
        var notes = new List<string>();
        if (request.Packet.AcceptanceCriteria.Count == 0)
        {
            notes.Add("The task has no acceptance criteria, so its goal is the only criterion. Add criteria for a sharper verdict.");
        }

        TestPlan plan;
        if (feedback is not null && feedback.TrimStart().StartsWith(EditedPlanPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var problems = new List<string>();
            plan = TestPlanText.Parse(feedback.TrimStart()[EditedPlanPrefix.Length..], criteria, problems);
            notes.AddRange(problems);
            plan = RefuseNonTestFiles(plan, policy, notes);
            notes.AddRange(plan.Uncovered.Select(c => $"{c.Label} has no test: its verdict will be ⚠ not testable."));
            notes.Add("Plan taken from your edits (no model was used).");
        }
        else
        {
            AiModelReadiness? readiness = Model?.CheckReadiness(request.Tier, CodeModelPurpose.WriteCode);
            plan = TestPlan.Empty;
            if (Model is not null && readiness is { CanRun: true })
            {
                progress?.Report(new CodeTaskProgress($"Asking {readiness.ModelName ?? "the local model"} for a test plan…", 35));
                (string system, string user) = TestWriterPrompts.Plan(request.Packet, analysis, criteria, feedback);
                AiResult<CodeModelReply> reply = await Model.GenerateAsync(new CodeModelRequest(request.Tier, CodeModelPurpose.WriteCode, system, user, MaxTokens: 900, Temperature: 0.1f), ct).ConfigureAwait(false);
                if (reply is { IsSuccess: true, Value: { } value })
                {
                    var problems = new List<string>();
                    plan = TestPlanText.Parse(value.Text, criteria, problems);
                    if (plan.Cases.Count == 0)
                    {
                        notes.Add($"{value.ModelName} gave no usable test plan; the plan below has one test per criterion.");
                    }
                    else
                    {
                        plan = TestPlanBuilder.Complete(plan, analysis.Framework, policy, analysis.Subject, notes);
                    }
                }
                else
                {
                    notes.Add("The local model failed: " + (reply.Message ?? "no reply") + " The plan below has one test per criterion.");
                }
            }
            else
            {
                notes.Add((readiness?.StatusLine ?? "No local model is set up.") + " The plan below has one test per criterion; edit it, then you or Claude Code can write the tests.");
                if (!string.IsNullOrWhiteSpace(feedback))
                {
                    notes.Add("Without a model, change the plan by editing its text and choosing \"Use my edited plan\".");
                }
            }

            if (plan.Cases.Count == 0)
            {
                plan = RefuseNonTestFiles(TestPlanBuilder.Default(criteria, analysis.Framework, analysis.Subject), policy, notes);
            }
        }

        plan = TestPlanBuilder.NormalizeNames(plan, analysis.Framework, notes);
        run.Plan = plan;
        run.PlanNotes = notes;
        run.ResetRunSteps();
        progress?.Report(new CodeTaskProgress("Test plan ready.", 100));
        return BuildCodePlan(plan, analysis, root, request.Tier, notes);
    }

    private CodeTaskPlan BuildCodePlan(TestPlan plan, TestWriterAnalysis analysis, string root, AiModelTier tier, IReadOnlyList<string> notes)
    {
        var steps = new List<CodeTaskPlanStep>();
        int index = 1;
        TestFrameworkInfo framework = analysis.Framework;
        if (framework.NewTestProjectPath is { } project && plan.Cases.Count > 0)
        {
            steps.Add(new CodeTaskPlanStep($"file-{index++}", $"Create test project {project}",
                $"A new {framework.DisplayName} project referencing {framework.ProductProjectPath ?? "the product project"} (written from a template, no model).",
                CodeTaskStepKind.WriteFile, [project]));
        }

        foreach (string file in plan.Files)
        {
            IReadOnlyList<TestPlanCase> cases = plan.CasesIn(file);
            bool exists = File.Exists(StagedWritingSession.ResolveInside(root, file));
            string description = string.Join("; ", cases.Select(c => $"{c.Name} ({string.Join(", ", c.Criteria.Select(n => "C" + n))})"));
            steps.Add(new CodeTaskPlanStep($"file-{index++}", $"{(exists ? "Add tests to" : "Write tests in")} {file}",
                $"{cases.Count} test(s): {description}", exists ? CodeTaskStepKind.EditFile : CodeTaskStepKind.WriteFile, [file]));
        }

        steps.Add(new CodeTaskPlanStep(RunStepId, "Run the tests (sandbox)",
            "Builds and runs the tests in the staging copy when you click Run, then gives the verdict per criterion. If tests fail for test reasons, \"Fix failing tests\" proposes fixes to the tests only; \"Run again\" approves and runs them.",
            CodeTaskStepKind.Validate, []));
        steps.Add(new CodeTaskPlanStep(ReviewStepId, "Claude Code review of the tests (optional)",
            "Opens Claude Code in a terminal tab in the staging copy with a review prompt typed in (not sent): it checks the tests against the criteria and may fix TEST files. You press Enter and drive it; changes to product files are refused. Skip it if you like.",
            CodeTaskStepKind.Review, plan.Files));
        steps.Add(new CodeTaskPlanStep(FinalRunStepId, "Run again and give the final verdict",
            "Runs the tests once more (after the review) and gives the final verdict per criterion. Skip it if nothing changed since the last run.",
            CodeTaskStepKind.Validate, []));

        var risks = new List<string>();
        if (TestWriterTiers.QualityWarning(tier) is { } warning)
        {
            risks.Add(warning);
        }

        if (!framework.IsKnown)
        {
            risks.Add("No test framework was detected: the tests may not run until the project has one.");
        }

        if (framework.NewTestProjectPath is { } newProject)
        {
            risks.Add($"The repo has no test project: the plan creates {newProject}. It is run directly (it is not added to the solution, which is never changed).");
        }

        if (Validation is null)
        {
            risks.Add("The sandbox runner is not available here: the run steps cannot run.");
        }

        risks.AddRange(notes);
        risks.Add("Only test files are written; product code, project files and configuration are refused at every step.");
        int testable = plan.Criteria.Count(c => c.IsTestable);
        string summary = $"{plan.Cases.Count} test(s) in {plan.Files.Count} file(s) for {testable} of {plan.Criteria.Count} criteria · {framework.Headline}.";
        return new CodeTaskPlan(summary, steps, risks);
    }

    private static TestPlan RefuseNonTestFiles(TestPlan plan, TestPathPolicy policy, List<string> notes)
    {
        foreach (string file in plan.Files.Where(f => !policy.IsTestPath(f)))
        {
            notes.Add("Refused: " + policy.Explain(file));
        }

        return plan.WhereFiles(policy.IsTestPath);
    }

    private static IReadOnlyList<string> CriteriaOf(CodeTaskPacket packet) =>
        packet.AcceptanceCriteria.Count > 0
            ? packet.AcceptanceCriteria
            : [packet.Goal.Trim().Split('\n')[0].Trim()];

    // ------------------------------------------------------------------ file steps (staging copy only)

    protected override async Task<CodeTaskStepResult> ExecuteFileStepAsync(StagedRun stagedRun, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        var run = (TestRun)stagedRun;
        CodeTaskPlanStep step = context.Step;
        string path = step.TargetFiles.FirstOrDefault() ?? throw new InvalidOperationException($"Step \"{step.Title}\" names no file.");
        string? why = step.Kind == CodeTaskStepKind.DeleteFile ? $"The test writer never deletes files ({path})." : run.PolicyOrDefault.Explain(path);
        if (why is not null)
        {
            run.Refused.Add(why);
            return new CodeTaskStepResult(step.Id, false, "Refused: " + why, [], "Skip this step.");
        }

        StagedWritingSession session = run.Session;
        string? before = await session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
        TestFrameworkInfo framework = run.Analysis?.Framework ?? new TestFrameworkInfo();
        string content;
        string writer;
        if (path.Equals(framework.NewTestProjectPath, StringComparison.OrdinalIgnoreCase))
        {
            content = TestWriterPrompts.DotNetTestProject(framework);
            writer = "a template";
        }
        else
        {
            AiModelReadiness? readiness = Model?.CheckReadiness(context.Request.Tier, CodeModelPurpose.WriteCode);
            if (Model is null || readiness is not { CanRun: true })
            {
                return new CodeTaskStepResult(step.Id, false,
                    (readiness?.StatusLine ?? "No local model is set up.") + " The tests were not written.",
                    [],
                    "Switch to a tier that can run, or Skip this step and write the file yourself (or let Claude Code write it in the review step).");
            }

            progress?.Report(new CodeTaskProgress($"Writing {path} with {readiness.ModelName ?? "the local model"}…"));
            (string system, string user) = TestWriterPrompts.WriteTestFile(context.Request.Packet, run.Analysis!, run.Plan, path, before, context.Feedback);
            AiResult<CodeModelReply> reply = await Model.GenerateAsync(new CodeModelRequest(context.Request.Tier, CodeModelPurpose.WriteCode, system, user, MaxTokens: 2048, Temperature: 0.1f), ct).ConfigureAwait(false);
            if (reply is not { IsSuccess: true, Value: { } value } || string.IsNullOrWhiteSpace(value.Text))
            {
                return new CodeTaskStepResult(step.Id, false, reply.Message ?? "The model returned nothing.", [], "Redo it (optionally with an instruction), or Skip it.");
            }

            content = StagedWriterPrompts.ExtractCode(value.Text);
            if (string.IsNullOrWhiteSpace(content))
            {
                return new CodeTaskStepResult(step.Id, false, "The model's reply had no code.", [], "Redo it, or Skip it.");
            }

            writer = value.ModelName;
        }

        await session.WriteGeneratedAsync(path, content, writer, ct).ConfigureAwait(false);
        run.WritesByStep[step.Id] = [path];
        string? after = await session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
        int cases = run.Plan.CasesIn(path).Count;
        return new CodeTaskStepResult(step.Id, true,
            $"Wrote {path} in the staging copy ({writer}{(cases > 0 ? $", {cases} planned test(s)" : string.Empty)}).",
            [ToChange(path, before, after)]);
    }

    // ------------------------------------------------------------------ run steps (sandbox; iterate on request)

    protected override async Task<CodeTaskStepResult> ValidateStepAsync(StagedRun stagedRun, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        var run = (TestRun)stagedRun;
        string stepId = context.Step.Id;
        run.EnsureStepStart(stepId, run.Plan.Files);
        foreach (string path in run.StepStart[stepId].Keys.ToList().Where(p => !run.StepStartTextsKnown.Contains(stepId + "|" + p)))
        {
            run.StepStart[stepId][path] = await run.Session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
            run.StepStartTextsKnown.Add(stepId + "|" + path);
        }

        string? feedback = context.Feedback?.Trim();
        if (string.Equals(feedback, DiscardFixCommand, StringComparison.OrdinalIgnoreCase))
        {
            return await DiscardFixAsync(run, stepId, ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(feedback) && !string.Equals(feedback, RunAgainCommand, StringComparison.OrdinalIgnoreCase))
        {
            string? instruction = feedback.StartsWith(FixTestsCommand, StringComparison.OrdinalIgnoreCase) ? feedback[FixTestsCommand.Length..].Trim() : feedback;
            return await ProposeFixAsync(run, context, string.IsNullOrWhiteSpace(instruction) ? null : instruction, progress, ct).ConfigureAwait(false);
        }

        if (run.PendingFix is { } pending)
        {
            run.MarkIteration(pending.IterationNumber, TestIterationStatus.Accepted);
            run.PendingFix = null;
        }

        return await RunTestsAsync(run, context, progress, ct).ConfigureAwait(false);
    }

    private async Task<CodeTaskStepResult> RunTestsAsync(TestRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        string stepId = context.Step.Id;
        if (Validation is null)
        {
            return new CodeTaskStepResult(stepId, false, "The sandbox runner is not available: the tests cannot run here.", await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false));
        }

        TestFrameworkInfo framework = run.Analysis?.Framework ?? new TestFrameworkInfo();
        ValidationRunOptions? options = framework.NewTestProjectPath is { } project
            ? new ValidationRunOptions
            {
                Override = new ValidationOverride
                {
                    FolderPath = context.Request.TargetRepoFolder ?? string.Empty,
                    Ecosystem = ValidationEcosystem.DotNet,
                    Executable = "dotnet",
                    Arguments = ["test", project, "--nologo"]
                }
            }
            : null;

        ValidationResult result = await RunValidationAsync(run, options, progress, ct).ConfigureAwait(false);
        IIsolatedWorkspace workspace = run.Session.Workspace!;
        progress?.Report(new CodeTaskProgress("Reading the results and computing the verdict…"));
        // The runner reports places in the user's folder; the verdict tells test files from product files by relative path.
        ValidationResult relative = result with
        {
            Failures = result.Failures.Select(f => FailureClassifier.Relative(f.FilePath, workspace.SourceFolder) is { } path ? f with { FilePath = path } : f).ToList()
        };
        IReadOnlyList<TestOutcome> outcomes = TestOutcomeReader.Read(ReportsDirectory(workspace), relative);
        TestVerdict verdict = TestVerdictCalculator.Compute(run.Plan, relative, outcomes, run.PolicyOrDefault, workspace.RootPath);
        run.LastResult = result;
        run.Verdict = verdict;
        run.TestResultsMarkdown = verdict.ToMarkdown() + Environment.NewLine + ValidationReportFormatter.ToMarkdown(result, "staging copy");
        run.AddIteration(TestIterationKind.Run, stepId, _now(), verdict.Headline, [], TestIterationStatus.Done);

        var log = new StringBuilder(verdict.ToMarkdown());
        if (verdict.FixableByTests.Count > 0)
        {
            log.AppendLine().AppendLine($"{verdict.FixableByTests.Count} failure(s) look like test bugs (or are unclear): \"Fix failing tests\" asks the model to fix the TESTS only; you review the diff, then \"Run again\".");
        }

        if (verdict.Failing > 0)
        {
            log.AppendLine().AppendLine($"{verdict.Failing} criterion/criteria fail because the code doesn't meet them: that is the finding. The test writer does not change product code.");
        }

        bool ran = result.Status is ValidationStatus.Passed or ValidationStatus.Failed or ValidationStatus.CouldNotRun;
        return new CodeTaskStepResult(stepId, ran, verdict.Headline, await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false), log.ToString(), result);
    }

    private async Task<CodeTaskStepResult> ProposeFixAsync(TestRun run, CodeTaskStepContext context, string? instruction, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        string stepId = context.Step.Id;
        if (run.Verdict is not { } verdict)
        {
            return new CodeTaskStepResult(stepId, false, "Run the tests first: there are no failures to fix yet.", await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false));
        }

        if (run.PendingFix is not null)
        {
            return new CodeTaskStepResult(stepId, false, "A fix is already proposed: Run again (to approve and run it) or Discard fix first.",
                await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false));
        }

        TestPathPolicy policy = run.PolicyOrDefault;
        IReadOnlyList<FailureDiagnosis> targets = instruction is null ? verdict.FixableByTests : verdict.Diagnoses.Where(d => d.Cause != FailureCause.ProductBuild).ToList();
        Dictionary<string, List<FailureDiagnosis>> byFile = GroupByTestFile(run, targets, policy);
        if (byFile.Count == 0)
        {
            string message = verdict.Diagnoses.Count == 0
                ? "Nothing to fix: no test failed."
                : "Nothing to fix in the tests: the failures say the code doesn't meet the task (or the product doesn't build). That is the finding; the test writer never changes product code. To fix a test anyway, use Redo with an instruction.";
            return new CodeTaskStepResult(stepId, true, message, await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false), verdict.ToMarkdown(), run.LastResult);
        }

        AiModelReadiness? readiness = Model?.CheckReadiness(context.Request.Tier, CodeModelPurpose.WriteCode);
        if (Model is null || readiness is not { CanRun: true })
        {
            return new CodeTaskStepResult(stepId, false, (readiness?.StatusLine ?? "No local model is set up.") + " No fix was written.",
                await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false), "Fix the tests yourself in the staging copy (Open staging folder), then Run again; or switch tier.");
        }

        var before = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var written = new List<string>();
        var problems = new List<string>();
        foreach ((string file, List<FailureDiagnosis> failures) in byFile)
        {
            ct.ThrowIfCancellationRequested();
            string? current = await run.Session.ReadStagedTextAsync(file, ct).ConfigureAwait(false);
            if (current is null)
            {
                problems.Add($"{file}: not found in the staging copy.");
                continue;
            }

            progress?.Report(new CodeTaskProgress($"Fixing the tests in {file} with {readiness.ModelName ?? "the local model"}…"));
            (string system, string user) = TestWriterPrompts.FixTests(context.Request.Packet, run.Analysis!, file, current, failures, instruction);
            AiResult<CodeModelReply> reply = await Model.GenerateAsync(new CodeModelRequest(context.Request.Tier, CodeModelPurpose.WriteCode, system, user, MaxTokens: 2048, Temperature: 0.1f), ct).ConfigureAwait(false);
            string code = reply is { IsSuccess: true, Value: { } value } ? StagedWriterPrompts.ExtractCode(value.Text) : string.Empty;
            if (string.IsNullOrWhiteSpace(code))
            {
                problems.Add($"{file}: {reply.Message ?? "the model's reply had no code"}.");
                continue;
            }

            if (!run.StepStart[stepId].ContainsKey(file))
            {
                run.StepStart[stepId][file] = current;
                run.StepStartTextsKnown.Add(stepId + "|" + file);
            }

            before[file] = current;
            await run.Session.WriteGeneratedAsync(file, code, reply.Value!.ModelName + " (fix)", ct).ConfigureAwait(false);
            written.Add(file);
        }

        if (written.Count == 0)
        {
            return new CodeTaskStepResult(stepId, false, "No fix was written: " + string.Join(" ", problems), await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false));
        }

        if (!run.WritesByStep.TryGetValue(stepId, out List<string>? writes))
        {
            writes = [];
            run.WritesByStep[stepId] = writes;
        }

        writes.AddRange(written.Where(w => !writes.Contains(w, StringComparer.OrdinalIgnoreCase)));
        int number = run.AddIteration(TestIterationKind.Fix, stepId, _now(),
            $"Proposed fixes to {written.Count} test file(s) for {byFile.Values.Sum(v => v.Count)} failure(s).", written, TestIterationStatus.Proposed);
        run.PendingFix = new PendingFix(number, before);

        var log = new StringBuilder();
        log.AppendLine("Failures addressed (test files only):");
        foreach ((string file, List<FailureDiagnosis> failures) in byFile.Where(kv => written.Contains(kv.Key)))
        {
            foreach (FailureDiagnosis failure in failures)
            {
                log.Append("- ").Append(file).Append(": `").Append(failure.TestName).Append("` (").Append(TestVerdict.CauseLabel(failure.Cause)).AppendLine(")");
            }
        }

        if (problems.Count > 0)
        {
            log.AppendLine().AppendLine(string.Join(Environment.NewLine, problems));
        }

        return new CodeTaskStepResult(stepId, false,
            $"Fix proposed for {written.Count} test file(s) (iteration {number}), not run yet: check the diff, then Run again to approve and run it, or Discard fix.",
            await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false), log.ToString());
    }

    private async Task<CodeTaskStepResult> DiscardFixAsync(TestRun run, string stepId, CancellationToken ct)
    {
        if (run.PendingFix is { } pending)
        {
            foreach ((string path, string? text) in pending.Before)
            {
                await run.Session.RestoreAsync(path, text, ct).ConfigureAwait(false);
            }

            run.MarkIteration(pending.IterationNumber, TestIterationStatus.Discarded);
            run.PendingFix = null;
        }

        IReadOnlyList<CodeFileChange> changes = await CumulativeChangesAsync(run, stepId, ct).ConfigureAwait(false);
        return run.Verdict is { } verdict
            ? new CodeTaskStepResult(stepId, true, "Fix discarded. " + verdict.Headline, changes, verdict.ToMarkdown(), run.LastResult)
            : new CodeTaskStepResult(stepId, false, "Fix discarded. Run the tests to get a verdict.", changes);
    }

    /// <summary>Test files for the failures: the failure's own file when it is a test file, else the planned case's file.</summary>
    private static Dictionary<string, List<FailureDiagnosis>> GroupByTestFile(TestRun run, IReadOnlyList<FailureDiagnosis> failures, TestPathPolicy policy)
    {
        var byFile = new Dictionary<string, List<FailureDiagnosis>>(StringComparer.OrdinalIgnoreCase);
        foreach (FailureDiagnosis failure in failures)
        {
            string? file = failure.FilePath is { } f && policy.IsTestPath(f)
                ? f
                : run.Plan.Cases.FirstOrDefault(c => TestOutcomeReader.SameTest(failure.TestName, c.Name))?.FilePath;
            if (file is null || !policy.IsTestPath(file))
            {
                continue;
            }

            if (!byFile.TryGetValue(file, out List<FailureDiagnosis>? list))
            {
                list = [];
                byFile[file] = list;
            }

            list.Add(failure);
        }

        return byFile;
    }

    /// <summary>What this run step changed so far (its fixes), relative to the staged text when the step started.</summary>
    private static async Task<IReadOnlyList<CodeFileChange>> CumulativeChangesAsync(TestRun run, string stepId, CancellationToken ct)
    {
        var changes = new List<CodeFileChange>();
        if (!run.StepStart.TryGetValue(stepId, out Dictionary<string, string?>? start))
        {
            return changes;
        }

        foreach ((string path, string? before) in start)
        {
            string? now = await run.Session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
            if (!string.Equals(before, now, StringComparison.Ordinal))
            {
                changes.Add(ToChange(path, before, now));
            }
        }

        return changes;
    }

    // ------------------------------------------------------------------ review (P's step, tests only) and apply

    protected override string? ReviewTestResults(StagedRun run) =>
        "The staged files are TESTS for the task. Rules for the review: change test files only; never modify product code, project or configuration files; if the code does not meet a criterion, report it instead of changing it."
        + Environment.NewLine + Environment.NewLine + (run.TestResultsMarkdown ?? "The tests have not been run yet.");

    protected override string BuildReviewPrompt(StagedRun run, ReviewBundleResult bundle, string? feedback)
    {
        string prompt = TestWriterPrompts.ReviewPrompt(ReviewBundleBuilder.BundleRelativePath);
        return string.IsNullOrWhiteSpace(feedback) ? prompt : prompt + " Also: " + ClaudeReviewPrompt.ToSingleLine(feedback);
    }

    protected override async Task<IReadOnlyList<CodeFileChange>> AcceptReviewChangesAsync(StagedRun stagedRun, IReadOnlyList<CodeFileChange> changes, List<string> notes, CancellationToken ct)
    {
        var run = (TestRun)stagedRun;
        var kept = new List<CodeFileChange>();
        foreach (CodeFileChange change in changes)
        {
            if (run.PolicyOrDefault.Explain(change.RelativePath) is { } refused)
            {
                await run.Session.RejectAsync(change.RelativePath, ct).ConfigureAwait(false);
                run.Refused.Add(refused);
                notes.Add($"Refused Claude Code's change to {change.RelativePath}: {refused} The staging copy holds the original again.");
                continue;
            }

            kept.Add(change);
        }

        return kept;
    }

    protected override IReadOnlyList<string> SelectPathsToApply(StagedRun stagedRun, IReadOnlyList<string> paths, List<string> refused)
    {
        var run = (TestRun)stagedRun;
        (IReadOnlyList<string> allowed, IReadOnlyList<string> denied) = run.PolicyOrDefault.Partition(paths);
        refused.AddRange(denied);
        run.Refused.AddRange(denied);
        return allowed;
    }

    protected override StagedRun CreateRun(StagedWritingSession session) => new TestRun(session);

    // ------------------------------------------------------------------ for the panel

    /// <summary>The test writer's state for <paramref name="request"/> (null before its plan).</summary>
    public TestWriterSnapshot? StateFor(CodeTaskExecutionRequest request)
    {
        if (FindRun(request) is not TestRun run || run.Analysis is null)
        {
            return null;
        }

        return new TestWriterSnapshot(run.Analysis, run.Plan, TestPlanText.Render(run.Plan), run.PlanNotes, run.Iterations.ToList(), run.Verdict, run.LastResult,
            run.PendingFix is not null, run.Refused.Distinct(StringComparer.Ordinal).ToList());
    }

    private sealed record PendingFix(int IterationNumber, IReadOnlyDictionary<string, string?> Before);

    private sealed class TestRun(StagedWritingSession session) : StagedRun(session)
    {
        public TestWriterAnalysis? Analysis { get; set; }

        public TestPathPolicy? Policy { get; set; }

        public TestPathPolicy PolicyOrDefault => Policy ??= new TestPathPolicy(Analysis?.Framework ?? new TestFrameworkInfo());

        public TestPlan Plan { get; set; } = TestPlan.Empty;

        public IReadOnlyList<string> PlanNotes { get; set; } = [];

        public List<TestIteration> Iterations { get; } = [];

        public TestVerdict? Verdict { get; set; }

        public ValidationResult? LastResult { get; set; }

        public PendingFix? PendingFix { get; set; }

        public List<string> Refused { get; } = [];

        /// <summary>Per run step: each file's staged text when the step started (the base of its cumulative fix diff).</summary>
        public Dictionary<string, Dictionary<string, string?>> StepStart { get; } = new(StringComparer.Ordinal);

        public HashSet<string> StepStartTextsKnown { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Run steps iterate in place: their fixes survive a redo of the same step.</summary>
        public override bool KeepsWrites(string stepId) => stepId is RunStepId or FinalRunStepId;

        /// <summary>A new plan starts the run steps over (their bases, pending fix and verdict); the log is kept.</summary>
        public void ResetRunSteps()
        {
            StepStart.Clear();
            StepStartTextsKnown.Clear();
            PendingFix = null;
            Verdict = null;
            LastResult = null;
        }

        public void EnsureStepStart(string stepId, IReadOnlyList<string> files)
        {
            if (!StepStart.TryGetValue(stepId, out Dictionary<string, string?>? start))
            {
                start = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                StepStart[stepId] = start;
            }

            foreach (string file in files)
            {
                start.TryAdd(file, null);
            }
        }

        public int AddIteration(TestIterationKind kind, string stepId, DateTimeOffset at, string summary, IReadOnlyList<string> files, TestIterationStatus status)
        {
            int number = Iterations.Count + 1;
            Iterations.Add(new TestIteration(number, kind, stepId, at, summary, files, status));
            return number;
        }

        public void MarkIteration(int number, TestIterationStatus status)
        {
            int index = Iterations.FindIndex(i => i.Number == number);
            if (index >= 0)
            {
                Iterations[index] = Iterations[index] with { Status = status };
            }
        }
    }
}
