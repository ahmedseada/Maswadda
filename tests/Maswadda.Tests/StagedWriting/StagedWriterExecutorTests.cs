using Maswadda.Ai.Idrak;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.StagedWriting;
using Maswadda.Tests.CodeCheck;
using Xunit;
using Maswadda.Application.Models;

namespace Maswadda.Tests.StagedWriting;

/// <summary>The staged writer as agent J's ICodeTaskExecutor, driven by J's CodeTaskExecutionSession on a throwaway repo.</summary>
[Trait("Category", "Integration")]
public sealed class StagedWriterExecutorTests : IDisposable
{
    private const string CalcOriginal = "class Calc\n{\n    int Add(int a, int b) => a + b;\n}\n";
    private readonly TempRepo _repo = new();
    private readonly QueuedCodeModel _model = new();

    public StagedWriterExecutorTests()
    {
        _repo.Write("src/Calc.cs", CalcOriginal);
        _repo.Write("README.md", "# Demo\n");
        _repo.Commit("initial");
    }

    public void Dispose() => _repo.Dispose();

    private CodeTaskPacket Packet(string? target = "repo") => new()
    {
        Goal = "Add a Sub method to Calc.",
        AcceptanceCriteria = ["Sub(5, 3) returns 2"],
        TargetRepoFolder = target is null ? null : _repo.RepoFolder,
        LinkedFolders = target is null ? [] : [_repo.RepoFolder]
    };

    private static CodeTaskExecutionRequest Request(CodeTaskPacket packet) =>
        new(packet, null, ClaudeCodePromptRenderer.Render(packet), AiModelTier.Tiny);

    [Fact]
    public void Availability_NeedsAnExistingTargetFolder_AndTheRegistryOffersIt()
    {
        var executor = new StagedWriterExecutor(_repo.CreateWorkspaces(), _model);
        var registry = new CodeTaskExecutorRegistry([executor]);

        CodeTaskExecutorAvailability missing = executor.GetAvailability(Packet(target: null));

        Assert.False(missing.IsAvailable);
        Assert.NotNull(missing.Fix);
        Assert.True(executor.GetAvailability(Packet()).IsAvailable);
        Assert.Same(executor, Assert.Single(registry.AvailableFor(Packet())));
        Assert.Empty(registry.AvailableFor(Packet(target: null)));
        Assert.Equal(StagedWriterExecutor.ExecutorId, registry.Find("staged-writer")!.Id);
        Assert.Equal(CodeTaskExecutorKind.MultiFileWriter, executor.Kind);
    }

    [Fact]
    public async Task Plan_HasNoSideEffects_FixesActions_AndEndsWithReviewAndBuildSteps()
    {
        var executor = new StagedWriterExecutor(_repo.CreateWorkspaces(), _model, new FakeValidationRunner(), repoFiles: new IdrakRepoFileList());
        _model.Replies.Enqueue("[{\"path\":\"src/Calc.cs\",\"action\":\"create\",\"reason\":\"add Sub\"},{\"path\":\"tests/CalcTests.cs\",\"action\":\"modify\",\"reason\":\"test it\"}]");
        string statusBefore = _repo.Git("status", "--porcelain");

        var seen = new Seen();
        CodeTaskPlan plan = await executor.PlanAsync(Request(Packet()), null, seen, CancellationToken.None);

        Assert.False(Directory.Exists(_repo.StagingRoot));                        // no staging copy yet
        Assert.Equal(statusBefore, _repo.Git("status", "--porcelain"));
        Assert.Equal(CodeModelPurpose.Analyze, Assert.Single(_model.Requests).Purpose);
        Assert.Contains("src/Calc.cs", _model.Requests[0].UserPrompt);           // the repository listing is in the prompt
        Assert.Equal(new[] { CodeTaskStepKind.EditFile, CodeTaskStepKind.WriteFile, CodeTaskStepKind.Validate, CodeTaskStepKind.Review, CodeTaskStepKind.Validate },
            plan.Steps.Select(s => s.Kind));
        Assert.Equal(new[] { "src/Calc.cs" }, plan.Steps[0].TargetFiles);                  // exists, so "create" became an edit
        Assert.Equal(new[] { "tests/CalcTests.cs" }, plan.Steps[1].TargetFiles);           // missing, so "modify" became a write
        Assert.Contains(seen.All, p => p.Reasoning == "Let me see.");
        Assert.DoesNotContain(seen.All, p => p.Text is not null);                          // the plan is JSON: nobody reads that
    }

    private sealed class Seen : IProgress<CodeTaskProgress>
    {
        public List<CodeTaskProgress> All { get; } = [];

        public void Report(CodeTaskProgress value) => All.Add(value);
    }

    [Fact]
    public void RepoFileList_SkipsTheGivenFolders_AndStopsAtTheLimit()
    {
        _repo.Write("src/bin/Calc.dll", "x");
        var files = new IdrakRepoFileList();

        Assert.Equal(new[] { "README.md", "src/Calc.cs" }, files.List(_repo.RepoFolder, [".git", "bin"], 10).Where(f => !f.StartsWith(".git", StringComparison.Ordinal)));
        Assert.Single(files.List(_repo.RepoFolder, [".git", "bin"], 1));
        Assert.Empty(files.List(Directory.CreateDirectory(Path.Combine(_repo.RepoFolder, "empty")).FullName, [], 10));
    }

    [Fact]
    public void RepoFileList_NeverFollowsALinkOutOfTheRepository()
    {
        string outside = Directory.CreateTempSubdirectory("maswadda-outside").FullName;
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "x");
            using var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/c mklink /J \"{Path.Combine(_repo.RepoFolder, "linked")}\" \"{outside}\"") { CreateNoWindow = true })!;
            link.WaitForExit();
            Assert.True(Directory.Exists(Path.Combine(_repo.RepoFolder, "linked")));

            Assert.DoesNotContain(new IdrakRepoFileList().List(_repo.RepoFolder, [".git"], 100), f => f.Contains("secret", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(Path.Combine(_repo.RepoFolder, "linked"));
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Plan_WithoutAModel_ProposesNoFileSteps_AndTypedEditsWork()
    {
        _model.CanRun = false;
        var executor = new StagedWriterExecutor(_repo.CreateWorkspaces(), _model);
        CodeTaskPacket packet = Packet() with
        {
            Files = [new ResolvedFileExcerpt("src/Calc.cs", _repo.PathOf("src/Calc.cs"), "src/Calc.cs", 3, 1, ["class Calc"], "csharp", null)]
        };

        CodeTaskPlan plan = await executor.PlanAsync(Request(packet), null, null, CancellationToken.None);
        CodeTaskPlan revised = await executor.PlanAsync(Request(packet), "add docs/notes.md: explain it", null, CancellationToken.None);

        Assert.Empty(_model.Requests);
        Assert.DoesNotContain(plan.Steps, s => s.Kind is CodeTaskStepKind.WriteFile or CodeTaskStepKind.EditFile or CodeTaskStepKind.DeleteFile);
        Assert.Equal(CodeTaskStepKind.Review, plan.Steps[^1].Kind);
        Assert.Contains(plan.Risks, r => r.Contains("Can't run", StringComparison.Ordinal));
        CodeTaskPlanStep only = Assert.Single(revised.Steps, s => s.Kind is CodeTaskStepKind.WriteFile or CodeTaskStepKind.EditFile);
        Assert.Equal(new[] { "docs/notes.md" }, only.TargetFiles);
        Assert.Equal("explain it", only.Description);
    }

    [Fact]
    public async Task Session_StagesEachStep_RollsBackSkippedOnes_CollectsTheClaudeReview_AndAppliesOnlyApprovedChanges()
    {
        _model.Replies.Enqueue("[{\"path\":\"src/Calc.cs\",\"action\":\"modify\",\"reason\":\"add Sub\"},{\"path\":\"README.md\",\"action\":\"modify\",\"reason\":\"docs\"}]");
        _model.Replies.Enqueue("```csharp\nclass Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a + b;\n}\n```");
        _model.Replies.Enqueue("```markdown\n# Demo\nchanged by the model\n```");
        var executor = new StagedWriterExecutor(_repo.CreateWorkspaces(), _model);
        var host = new FakeReviewHost(root => File.WriteAllText(Path.Combine(root, "src", "Calc.cs"),
            "class Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a - b;\n}\n"));
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request, host);

        await session.PlanAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingPlanApproval, session.State);
        session.ApprovePlan();

        // Step 1: the model edits Calc.cs in the staging copy only, and it is shown while it is written.
        var live = new List<string?>();
        session.ProgressReported += p => live.Add(p.Text);
        await session.RunNextStepAsync();
        Assert.Contains(live, t => t?.Contains("int Sub", StringComparison.Ordinal) == true);
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, session.State);
        CodeFileChange edit = Assert.Single(session.PendingResult!.Changes);
        Assert.Equal(("src/Calc.cs", CodeFileChangeKind.Modify), (edit.RelativePath, edit.Kind));
        Assert.Contains("+    int Sub(int a, int b) => a + b;", edit.UnifiedDiff);
        Assert.Equal(CodeModelPurpose.WriteCode, _model.Requests[^1].Purpose);
        Assert.Equal(CalcOriginal, _repo.Read("src/Calc.cs"));
        session.ApproveStep();

        // Step 2: README is written, then skipped: it must be rolled back before the review.
        await session.RunNextStepAsync();
        string stagingRoot = executor.SessionFor(request)!.Workspace!.RootPath;
        Assert.Contains("changed by the model", File.ReadAllText(Path.Combine(stagingRoot, "README.md")));
        session.SkipStep();

        // Step 3: Claude Code review (simulated edit in the staging copy), collected as the step's changes.
        await session.RunNextStepAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, session.State);
        Assert.Equal("# Demo\n", File.ReadAllText(Path.Combine(stagingRoot, "README.md")));
        Assert.Contains(".maswadda/review.md", Assert.Single(host.Prompts));
        Assert.True(File.Exists(Path.Combine(stagingRoot, ".maswadda", "review.md")));
        CodeFileChange review = Assert.Single(session.PendingResult!.Changes);
        Assert.Contains("a + b;\n}", review.OriginalText);
        Assert.Contains("a - b;", review.ProposedText);
        session.ApproveStep();
        Assert.Equal(CodeTaskSessionState.ReadyToApply, session.State);

        // Apply: the only write to the user's folder, approved content only.
        await session.ApplyAsync();
        Assert.Equal(CodeTaskSessionState.Completed, session.State);
        Assert.Equal(new[] { "src/Calc.cs" }, session.ApplyResult!.AppliedFiles);
        Assert.Contains("int Sub(int a, int b) => a - b;", _repo.Read("src/Calc.cs"));
        Assert.Equal("# Demo\n", _repo.Read("README.md"));

        await executor.DiscardAsync(request);
        Assert.False(Directory.Exists(stagingRoot));
    }

    [Fact]
    public async Task FailedWrite_IsReportedAndCanBeSkipped_LeavingTheFileToTheReview()
    {
        _model.Replies.Enqueue("[{\"path\":\"src/Calc.cs\",\"action\":\"modify\",\"reason\":\"add Sub\"}]");
        // no reply queued for the write step: the model "fails"
        var executor = new StagedWriterExecutor(_repo.CreateWorkspaces(), _model);
        CodeTaskExecutionRequest request = Request(Packet());
        var session = new CodeTaskExecutionSession(executor, request, new FakeReviewHost(_ => { }));
        await session.PlanAsync();
        session.ApprovePlan();

        await session.RunNextStepAsync();

        Assert.False(session.PendingResult!.Succeeded);
        Assert.Empty(session.PendingResult.Changes);
        session.SkipStep();
        Assert.Equal(CodeTaskSessionState.ReadyForStep, session.State);
        Assert.Equal(CodeTaskStepKind.Review, session.CurrentStep!.Kind);
        await executor.DiscardAsync(request);
    }

    private sealed class FakeReviewHost(Action<string> claudeEdits) : ICodeTaskExecutionHost, IClaudeCodeReviewHost
    {
        public List<string> Prompts { get; } = [];

        public Task OpenTerminalAsync(string workingDirectory, string? commandLine, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);

        public Task<string> StartClaudeReviewAsync(string workingDirectory, string prompt, CancellationToken ct = default)
        {
            Prompts.Add(prompt);
            Assert.DoesNotContain('\n', prompt);
            claudeEdits(workingDirectory);
            return Task.FromResult("Claude Code started (test).");
        }

        public Task<bool> WaitForReviewFinishedAsync(CancellationToken ct = default) => Task.FromResult(true);
    }
}
