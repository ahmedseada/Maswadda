using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Xunit;

namespace Maswadda.Tests.StagedWriting;

[Trait("Category", "Integration")]
public sealed class StagedWritingSessionTests : IAsyncLifetime
{
    private readonly TempRepo _repo = new();
    private readonly FakeStagedCodeModel _model = new();
    private readonly List<StagedWritingSession> _sessions = [];

    public StagedWritingSessionTests()
    {
        _repo.Write("src/Calc.cs", "class Calc\n{\n    int Add(int a, int b) => a + b;\n}\n");
        _repo.Write("README.md", "# Demo\n");
        _repo.Commit("initial");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (StagedWritingSession session in _sessions)
        {
            await session.DiscardAsync();
        }

        _repo.Dispose();
    }

    private async Task<StagedWritingSession> StageAsync(CodeTaskPacket? packet = null)
    {
        var session = new StagedWritingSession(_repo.CreateWorkspaces(), _model, () => new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero))
        {
            Packet = packet ?? new CodeTaskPacket("Add Sub", "Add a Sub method to Calc.", ["Sub(5,3) returns 2"], [])
        };
        await session.StageAsync(_repo.RepoFolder);
        _sessions.Add(session);
        return session;
    }

    [Fact]
    public async Task Staging_UsesTheSharedWorkspace_OnAStagedBranch_WithUncommittedChanges_AndDiscardRemovesIt()
    {
        _repo.Write("README.md", "# Demo\nlocal edit\n");   // uncommitted
        string statusBefore = _repo.Git("status", "--porcelain");
        var session = new StagedWritingSession(_repo.CreateWorkspaces(), _model) { Packet = new CodeTaskPacket("My Task!", "x", [], []) };

        await session.StageAsync(_repo.RepoFolder);
        string branch = session.Workspace!.BranchName!;
        string root = session.Workspace.RootPath;

        Assert.StartsWith("maswadda/staged-", branch);
        Assert.EndsWith("-my-task", branch);
        Assert.Contains(branch, _repo.Git("branch", "--list"));
        Assert.Equal("# Demo\nlocal edit\n", File.ReadAllText(Path.Combine(root, "README.md")));
        Assert.Contains("git worktree on branch " + branch, session.WorkspaceDescription);
        Assert.Empty(await session.ComputeDiffsAsync());

        await session.DiscardAsync();

        Assert.Null(session.Workspace);
        Assert.False(Directory.Exists(root));
        Assert.DoesNotContain(branch, _repo.Git("branch", "--list"));
        Assert.Equal(statusBefore, _repo.Git("status", "--porcelain"));
        Assert.Equal("# Demo\nlocal edit\n", _repo.Read("README.md"));
    }

    [Fact]
    public async Task FileChangedOnlyInStaging_UsesTheUntouchedUserFileAsOriginal_AndAppliesCleanly()
    {
        StagedWritingSession session = await StageAsync();
        await Task.Delay(50);
        File.WriteAllText(Path.Combine(session.Workspace!.RootPath, "README.md"), "# Demo\nby Claude Code\n");   // not in the plan

        StagedFileDiff diff = Assert.Single(await session.ComputeDiffsAsync());
        Assert.True(diff.OriginalKept);
        Assert.False(Assert.Single(session.Files).InPlan);

        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["README.md"]));
        Assert.Equal(ApplyState.Clean, check.State);
    }

    [Fact]
    public async Task FileChangedOnBothSidesWithoutAKeptOriginal_IsAConflict_NeverAMerge()
    {
        StagedWritingSession session = await StageAsync();
        await Task.Delay(50);
        File.WriteAllText(Path.Combine(session.Workspace!.RootPath, "README.md"), "# Demo\nstaged\n");   // not in the plan
        _repo.Write("README.md", "# Demo\nmine\n");

        StagedFileDiff diff = Assert.Single(await session.ComputeDiffsAsync());
        Assert.False(diff.OriginalKept);
        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["README.md"]));
        Assert.Equal(ApplyState.Conflict, check.State);
        Assert.Contains("original was not kept", check.Message);

        ApplyOutcome outcome = Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.Apply)]));
        Assert.False(outcome.Applied);
        Assert.Equal("# Demo\nmine\n", _repo.Read("README.md"));
    }

    [Fact]
    public async Task Plan_IsParsedFromTheModel_AndActionsAreFixedAgainstTheStagingCopy()
    {
        StagedWritingSession session = await StageAsync();
        _model.Replies.Enqueue("[{\"path\":\"src/Calc.cs\",\"action\":\"create\",\"reason\":\"add Sub\"},{\"path\":\"tests/CalcTests.cs\",\"action\":\"modify\",\"reason\":\"test it\"}]");

        AiResult<IReadOnlyList<PlannedFileChange>> plan = await session.ProposePlanAsync(FakeStagedCodeModel.Tiny);

        Assert.True(plan.IsSuccess);
        Assert.Equal(PlannedChangeAction.Modify, plan.Value![0].Action);   // exists, so "create" became "modify"
        Assert.Equal(PlannedChangeAction.Create, plan.Value![1].Action);   // missing, so "modify" became "create"
        Assert.Contains("src/Calc.cs", _model.Prompts[0].User);            // the repository listing is in the prompt
    }

    [Fact]
    public async Task PerFileBookkeeping_WriteApproveRejectEdit()
    {
        StagedWritingSession session = await StageAsync();
        IReadOnlyList<string> problems = await session.ApprovePlanAsync(
        [
            new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "add Sub"),
            new PlannedFileChange("docs/notes.md", PlannedChangeAction.Create, "notes"),
            new PlannedFileChange("missing.txt", PlannedChangeAction.Delete, "nope"),
            new PlannedFileChange("../escape.txt", PlannedChangeAction.Create, "nope")
        ]);
        Assert.Equal(2, problems.Count);
        Assert.Equal(2, session.Files.Count);
        Assert.All(session.Files, f => Assert.Equal(StagedFileStatus.Planned, f.Status));

        _model.Replies.Enqueue("Sure:\n```csharp\nclass Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a - b;\n}\n```");
        AiResult<string> written = await session.WriteFileAsync("src/Calc.cs", FakeStagedCodeModel.Tiny);
        Assert.True(written.IsSuccess);
        StagedFileEntry calc = session.Files.Single(f => f.RelativePath == "src/Calc.cs");
        Assert.Equal(StagedFileStatus.Written, calc.Status);
        string staged = File.ReadAllText(Path.Combine(session.Workspace!.RootPath, "src", "Calc.cs"));
        Assert.Contains("Sub(int a, int b) => a - b;", staged);
        Assert.DoesNotContain("Sub", _repo.Read("src/Calc.cs"));   // the real folder is untouched

        session.Approve("src/Calc.cs");
        Assert.Equal(StagedFileStatus.Approved, calc.Status);

        await session.RejectAsync("src/Calc.cs");
        Assert.Equal(StagedFileStatus.Rejected, calc.Status);
        Assert.Equal(_repo.Read("src/Calc.cs"), File.ReadAllText(Path.Combine(session.Workspace.RootPath, "src", "Calc.cs")));

        await session.SaveEditAsync("docs/notes.md", "hand written\n");
        StagedFileEntry notes = session.Files.Single(f => f.RelativePath == "docs/notes.md");
        Assert.Equal(StagedFileStatus.Edited, notes.Status);

        IReadOnlyList<StagedFileDiff> diffs = await session.ComputeDiffsAsync();
        StagedFileDiff notesDiff = Assert.Single(diffs);
        Assert.Equal(StagedChangeKind.Added, notesDiff.Kind);
        Assert.Contains("+hand written", notesDiff.UnifiedDiff);
    }

    [Fact]
    public async Task ReviewBundle_HasTheFullDiff_AndNoSecrets()
    {
        var packet = new CodeTaskPacket(
            "Add Sub",
            "Add a Sub method to Calc.",
            ["Sub(5,3) returns 2"],
            [
                new CodeTaskContextItem("Design note", "Text", "Use expression bodies."),
                new CodeTaskContextItem("Prod password", "Secret", "hunter2-very-secret", IsSecret: true)
            ]);
        StagedWritingSession session = await StageAsync(packet);
        await session.ApprovePlanAsync([new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "add Sub")]);
        string longBody = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"    // line {i}"));
        await session.SaveEditAsync("src/Calc.cs", "class Calc\n{\n" + longBody + "\n}\n");
        File.WriteAllText(Path.Combine(session.Workspace!.RootPath, ".env"), "API_KEY=abcdefghijklmnop\n");

        ReviewBundleResult bundle = await session.WriteReviewBundleAsync();

        Assert.Equal(Path.Combine(session.Workspace.RootPath, ".maswadda", "review.md"), bundle.BundlePath);
        Assert.Equal(bundle.Markdown, File.ReadAllText(bundle.BundlePath));
        Assert.Contains("## Task", bundle.Markdown);
        Assert.Contains("- Sub(5,3) returns 2", bundle.Markdown);
        Assert.Contains("Use expression bodies.", bundle.Markdown);
        Assert.Contains("1 Secret card was left out", bundle.Markdown);
        Assert.DoesNotContain("hunter2", bundle.Markdown);
        Assert.Contains("+    // line 1\n", bundle.Markdown);
        Assert.Contains("+    // line 120\n", bundle.Markdown);         // full diff, nothing truncated
        Assert.Contains("```diff\ndiff --git a/src/Calc.cs b/src/Calc.cs", bundle.Markdown);
        Assert.Contains("### `.env` (added)", bundle.Markdown);
        Assert.DoesNotContain("abcdefghijklmnop", bundle.Markdown);      // credential file content withheld
        Assert.Contains(bundle.Warnings, w => w.StartsWith(".env", StringComparison.Ordinal));
        Assert.DoesNotContain("review.md` (added)", bundle.Markdown);    // the bundle never lists itself
        Assert.DoesNotContain('\n', bundle.Prompt);
    }

    [Fact]
    public async Task Watcher_SeesChangesAndTheDiffMarksLinesChangedAfterTheReviewStarted()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "add Sub")]);
        await session.SaveEditAsync("src/Calc.cs", "class Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a + b;\n}\n");
        await session.MarkReviewStartedAsync();

        using var watcher = new StagingFolderWatcher(session.Workspace!.RootPath, TimeSpan.FromMilliseconds(150));
        var seen = new TaskCompletionSource<IReadOnlyCollection<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, paths) => seen.TrySetResult(paths);
        watcher.Start();

        // "Claude Code" fixes the bug in place.
        File.WriteAllText(Path.Combine(session.Workspace.RootPath, "src", "Calc.cs"), "class Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a - b;\n}\n");
        Task finished = await Task.WhenAny(seen.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(seen.Task, finished);
        Assert.Contains("src/Calc.cs", await seen.Task);

        StagedFileDiff diff = Assert.Single(await session.ComputeDiffsAsync());
        Assert.True(diff.ChangedSinceReview);
        Assert.Equal(new[] { 4 }, diff.ReviewChangedLines.OrderBy(l => l));
        Assert.Contains("+    int Sub(int a, int b) => a - b;", diff.UnifiedDiff);
    }

    [Fact]
    public void Watcher_IgnoresGitInternalsBundleFolderAndBuildOutput()
    {
        Assert.True(StagingFolderWatcher.IsIgnored(".git/index"));
        Assert.True(StagingFolderWatcher.IsIgnored(".maswadda/review.md"));
        Assert.True(StagingFolderWatcher.IsIgnored("src/bin/Debug/app.dll"));
        Assert.False(StagingFolderWatcher.IsIgnored("src/Calc.cs"));
    }

    [Fact]
    public async Task Apply_WithoutUpstreamChanges_WritesTheStagedFiles()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync(
        [
            new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "add Sub"),
            new PlannedFileChange("docs/new.md", PlannedChangeAction.Create, "doc"),
            new PlannedFileChange("README.md", PlannedChangeAction.Delete, "obsolete")
        ]);
        await session.SaveEditAsync("src/Calc.cs", "class Calc { }\n");
        await session.SaveEditAsync("docs/new.md", "new doc\n");
        await session.WriteFileAsync("README.md", model: null);

        IReadOnlyList<ApplyCheck> checks = await session.CheckApplyAsync(["src/Calc.cs", "docs/new.md", "README.md"]);
        Assert.All(checks, c => Assert.Equal(ApplyState.Clean, c.State));

        IReadOnlyList<ApplyOutcome> outcomes = await session.ApplyAsync(checks.Select(c => new ApplyDecision(c, ApplyChoice.Apply)));

        Assert.All(outcomes, o => Assert.True(o.Applied, o.Message));
        Assert.Equal("class Calc { }\n", _repo.Read("src/Calc.cs"));
        Assert.Equal("new doc\n", _repo.Read("docs/new.md"));
        Assert.False(File.Exists(_repo.PathOf("README.md")));
    }

    [Fact]
    public async Task Apply_WithNonOverlappingUpstreamChange_MergesAndKeepsBoth()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "add Sub")]);
        await session.SaveEditAsync("src/Calc.cs", "class Calc\n{\n    int Add(int a, int b) => a + b;\n    int Sub(int a, int b) => a - b;\n}\n");
        _repo.Write("src/Calc.cs", "// header added by the user\nclass Calc\n{\n    int Add(int a, int b) => a + b;\n}\n");

        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["src/Calc.cs"]));
        Assert.Equal(ApplyState.MergedCleanly, check.State);

        ApplyOutcome outcome = Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.Apply)]));

        Assert.True(outcome.Applied);
        string merged = _repo.Read("src/Calc.cs");
        Assert.StartsWith("// header added by the user\n", merged);
        Assert.Contains("int Sub(int a, int b) => a - b;", merged);
    }

    [Fact]
    public async Task Apply_WithClashingUpstreamChange_IsAConflict_NeverOverwrittenSilently()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("src/Calc.cs", PlannedChangeAction.Modify, "change Add")]);
        await session.SaveEditAsync("src/Calc.cs", "class Calc\n{\n    int Add(int a, int b) => checked(a + b);\n}\n");
        _repo.Write("src/Calc.cs", "class Calc\n{\n    long Add(long a, long b) => a + b;\n}\n");
        string userVersion = _repo.Read("src/Calc.cs");

        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["src/Calc.cs"]));
        Assert.Equal(ApplyState.Conflict, check.State);
        Assert.Equal(1, check.ConflictCount);

        // "Apply" is refused for a conflict: the user's file is not touched.
        ApplyOutcome refused = Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.Apply)]));
        Assert.False(refused.Applied);
        Assert.Equal(userVersion, _repo.Read("src/Calc.cs"));

        // Only an explicit choice writes it.
        ApplyOutcome markers = Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.WriteWithConflictMarkers)]));
        Assert.True(markers.Applied);
        string written = _repo.Read("src/Calc.cs");
        Assert.Contains("<<<<<<< ", written);
        Assert.Contains("long Add(long a, long b)", written);
        Assert.Contains("checked(a + b)", written);
    }

    [Fact]
    public async Task Apply_WhenOnlyLineEndingsDiffer_IsCleanAndKeepsTheUsersLineEndings()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("README.md", PlannedChangeAction.Modify, "docs")]);
        await session.SaveEditAsync("README.md", "# Demo\nMore.\n");
        _repo.Write("README.md", "# Demo\r\n");   // e.g. git autocrlf: same text, Windows line breaks

        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["README.md"]));
        Assert.Equal(ApplyState.Clean, check.State);
        Assert.True(Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.Apply)])).Applied);

        Assert.Equal("# Demo\r\nMore.\r\n", _repo.Read("README.md"));
    }

    [Fact]
    public async Task Apply_RefusesAFileThatChangedAgainAfterTheCheck()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("README.md", PlannedChangeAction.Modify, "docs")]);
        await session.SaveEditAsync("README.md", "# Demo\nMore.\n");
        ApplyCheck check = Assert.Single(await session.CheckApplyAsync(["README.md"]));
        Assert.Equal(ApplyState.Clean, check.State);

        _repo.Write("README.md", "# Demo (edited meanwhile)\n");
        ApplyOutcome outcome = Assert.Single(await session.ApplyAsync([new ApplyDecision(check, ApplyChoice.Apply)]));

        Assert.False(outcome.Applied);
        Assert.Equal("# Demo (edited meanwhile)\n", _repo.Read("README.md"));
    }

    [Fact]
    public async Task RecordMarkdown_ListsTaskPlanAppliedFilesAndDiffs()
    {
        StagedWritingSession session = await StageAsync();
        await session.ApprovePlanAsync([new PlannedFileChange("README.md", PlannedChangeAction.Modify, "docs")]);
        await session.SaveEditAsync("README.md", "# Demo\nMore.\n");
        IReadOnlyList<StagedFileDiff> diffs = await session.ComputeDiffsAsync();

        string record = session.BuildRecordMarkdown(diffs, [new ApplyOutcome("README.md", true, "Applied.")], "Applied 1 of 1");

        Assert.Contains("# Staged change: Add Sub", record);
        Assert.Contains("- modify `README.md`: docs", record);
        Assert.Contains("- [x] `README.md`: Applied.", record);
        Assert.Contains("+More.", record);
    }
}
