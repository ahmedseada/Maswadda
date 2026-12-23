using System.Runtime.CompilerServices;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Application.StagedWriting;

/// <summary>
/// An <see cref="ICodeTaskExecutor"/> that stages its work in a <see cref="StagedWritingSession"/> (agent L's isolated
/// workspace). The staged-changes window hosts any of them: it shows the staging copy's diffs, the Claude Code review
/// and Apply through these members.
/// </summary>
public interface IStagedCodeTaskExecutor : ICodeTaskExecutor
{
    /// <summary>The model tier the window selects first for this executor.</summary>
    AiModelTier DefaultTier { get; }

    /// <summary>The staging session behind <paramref name="request"/> (null until its first step ran).</summary>
    StagedWritingSession? SessionFor(CodeTaskExecutionRequest request);

    /// <summary>The last review prompt typed into Claude Code for <paramref name="request"/>.</summary>
    string? ReviewPromptFor(CodeTaskExecutionRequest request);

    /// <summary>What the last Apply did, per file.</summary>
    IReadOnlyList<ApplyOutcome> OutcomesFor(CodeTaskExecutionRequest request);

    /// <summary>Removes the staging copy of <paramref name="request"/> (discard, or clean up after apply).</summary>
    Task DiscardAsync(CodeTaskExecutionRequest request, CancellationToken ct = default);
}

/// <summary>
/// Shared base of the staged executors (agent P's code writer, agent Q's test writer): one staging copy per request,
/// file steps that write only into it, a Claude Code review step in a terminal tab, build/test steps through L's
/// validation runner, and Apply, the only call that writes the user's folder (3-way merged with the user's own edits;
/// clashes and credential-looking files only with the user's consent). A step the user redoes or skips is rolled back
/// in the staging copy before the next one runs. Subclasses plan and write their files; the rest has defaults to
/// extend or override.
/// </summary>
public abstract class StagedCodeTaskExecutorBase : IStagedCodeTaskExecutor
{
    private readonly ConditionalWeakTable<CodeTaskExecutionRequest, StagedRun> _runs = new();

    protected StagedCodeTaskExecutorBase(
        IIsolatedWorkspaceFactory workspaces,
        ICodeCheckModelPort? model,
        IValidationRunner? validation,
        Func<DateTimeOffset>? clock)
    {
        Workspaces = workspaces ?? throw new ArgumentNullException(nameof(workspaces));
        Model = model;
        Validation = validation;
        Clock = clock;
    }

    protected IIsolatedWorkspaceFactory Workspaces { get; }

    protected ICodeCheckModelPort? Model { get; }

    protected IValidationRunner? Validation { get; }

    protected Func<DateTimeOffset>? Clock { get; }

    public abstract string Id { get; }

    public abstract string DisplayName { get; }

    public abstract string Description { get; }

    public abstract CodeTaskExecutorKind Kind { get; }

    public virtual AiModelTier DefaultTier => AiModelTier.Tiny;

    /// <summary>Workspace purpose and branch label of the staging copy, e.g. "staged" → maswadda/staged-1a2b3c4d-….</summary>
    protected virtual string StagingLabel => "staged";

    public abstract CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet);

    public abstract Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct);

    // ------------------------------------------------------------------ steps (staging only)

    public async Task<CodeTaskStepResult> ExecuteStepAsync(CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        StagedRun run = RunFor(context.Request);
        StagedWritingSession session = run.Session;
        session.Packet = context.Request.Packet;
        session.Findings = context.Request.Findings;
        if (session.Workspace is null)
        {
            string target = context.Request.TargetRepoFolder ?? throw new InvalidOperationException(GetAvailability(context.Request.Packet).Reason);
            progress?.Report(new CodeTaskProgress("Creating the staging copy (your folder is only read)…"));
            await session.StageAsync(target, new InlineProgress<string>(m => progress?.Report(new CodeTaskProgress(m))), ct).ConfigureAwait(false);
        }

        if (!ReferenceEquals(run.SyncedPlan, context.Plan))
        {
            await session.ApprovePlanAsync(FileSteps(context.Plan), ct).ConfigureAwait(false);
            run.SyncedPlan = context.Plan;
        }

        await SyncToApprovedAsync(run, context.ApprovedResults, ct, currentStepId: context.Step.Id).ConfigureAwait(false);
        CodeTaskPlanStep step = context.Step;
        return step.Kind switch
        {
            CodeTaskStepKind.WriteFile or CodeTaskStepKind.EditFile or CodeTaskStepKind.DeleteFile => await ExecuteFileStepAsync(run, context, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.Review => await ReviewStepAsync(run, context, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.Validate => await ValidateStepAsync(run, context, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.RunCommand => await RunCommandStepAsync(run, context, ct).ConfigureAwait(false),
            _ => await ExecuteOtherStepAsync(run, context, progress, ct).ConfigureAwait(false)
        };
    }

    /// <summary>Writes, edits or deletes the step's file in the staging copy and returns its change.</summary>
    protected abstract Task<CodeTaskStepResult> ExecuteFileStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct);

    /// <summary>Steps of kind <see cref="CodeTaskStepKind.Other"/>: nothing to do by default.</summary>
    protected virtual Task<CodeTaskStepResult> ExecuteOtherStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct) =>
        Task.FromResult(new CodeTaskStepResult(context.Step.Id, true, "Nothing to do for this step.", []));

    /// <summary>The test results added to the Claude Code review bundle (the last validate step's report by default).</summary>
    protected virtual string? ReviewTestResults(StagedRun run) => run.TestResultsMarkdown;

    /// <summary>The prompt typed into Claude Code: the bundle's prompt plus the user's redo instruction.</summary>
    protected virtual string BuildReviewPrompt(StagedRun run, ReviewBundleResult bundle, string? feedback) =>
        string.IsNullOrWhiteSpace(feedback) ? bundle.Prompt : bundle.Prompt + " Also: " + ClaudeReviewPrompt.ToSingleLine(feedback);

    /// <summary>
    /// The review's changes the executor accepts. The default keeps all; an override may refuse some (it must put those
    /// files back in the staging copy itself and say so in <paramref name="notes"/>).
    /// </summary>
    protected virtual Task<IReadOnlyList<CodeFileChange>> AcceptReviewChangesAsync(StagedRun run, IReadOnlyList<CodeFileChange> changes, List<string> notes, CancellationToken ct) =>
        Task.FromResult(changes);

    /// <summary>The Claude Code review: bundle → terminal tab with the prompt typed in (not sent) → collect its changes.</summary>
    protected virtual async Task<CodeTaskStepResult> ReviewStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        CodeTaskPlanStep step = context.Step;
        StagedWritingSession session = run.Session;
        progress?.Report(new CodeTaskProgress("Writing the review bundle (.maswadda/review.md)…"));
        ReviewBundleResult bundle = await session.WriteReviewBundleAsync(ReviewTestResults(run), ct).ConfigureAwait(false);
        await session.MarkReviewStartedAsync(ct).ConfigureAwait(false);
        string prompt = BuildReviewPrompt(run, bundle, context.Feedback);
        string work = session.Workspace!.RootPath;
        run.LastReviewPrompt = prompt;

        bool collect;
        if (context.Host is IClaudeCodeReviewHost reviewHost)
        {
            string status = await reviewHost.StartClaudeReviewAsync(work, prompt, ct).ConfigureAwait(false);
            progress?.Report(new CodeTaskProgress(status));
            collect = await reviewHost.WaitForReviewFinishedAsync(ct).ConfigureAwait(false);
        }
        else if (context.Host is { } host)
        {
            await host.OpenTerminalAsync(work, "claude \"" + prompt.Replace("\"", "'", StringComparison.Ordinal) + "\"", ct).ConfigureAwait(false);
            collect = await host.ConfirmAsync("Claude Code review",
                "Claude Code's command is typed in a terminal tab in the staging copy (not run). Press Enter there and let it finish, then choose Yes to collect its changes (No skips the review).", ct).ConfigureAwait(false);
        }
        else
        {
            return new CodeTaskStepResult(step.Id, false, $"No terminal is available here. Run claude in {work} and paste: {prompt}", []);
        }

        if (!collect)
        {
            return new CodeTaskStepResult(step.Id, true, "Review skipped: nothing collected.", []);
        }

        progress?.Report(new CodeTaskProgress("Collecting Claude Code's changes…"));
        IReadOnlyList<StagedFileDiff> diffs = await session.ComputeDiffsAsync(ct).ConfigureAwait(false);
        var collected = new List<CodeFileChange>();
        foreach (StagedFileDiff diff in diffs.Where(d => d.ChangedSinceReview && !d.IsBinary))
        {
            collected.Add(ToChange(diff.RelativePath, session.TextBeforeReview(diff.RelativePath, diff.BaseText), diff.StagedText));
        }

        var notes = new List<string>(bundle.Warnings);
        IReadOnlyList<CodeFileChange> changes = await AcceptReviewChangesAsync(run, collected, notes, ct).ConfigureAwait(false);
        run.WritesByStep[step.Id] = [.. changes.Select(c => c.RelativePath)];
        string summary = changes.Count == 0
            ? "Claude Code changed nothing in the staging copy" + (collected.Count > 0 ? " that could be kept." : ".")
            : $"Claude Code changed {changes.Count} file(s): {string.Join(", ", changes.Select(c => c.RelativePath))}.";
        return new CodeTaskStepResult(step.Id, true, summary, changes, notes.Count > 0 ? string.Join(Environment.NewLine, notes) : null);
    }

    /// <summary>Builds and tests the staging copy through L's runner; the report feeds the review bundle.</summary>
    protected virtual async Task<CodeTaskStepResult> ValidateStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        CodeTaskPlanStep step = context.Step;
        if (Validation is null)
        {
            return new CodeTaskStepResult(step.Id, false, "The build/test runner is not available.", []);
        }

        ValidationResult result = await RunValidationAsync(run, null, progress, ct).ConfigureAwait(false);
        string markdown = ValidationReportFormatter.ToMarkdown(result, "staging copy");
        run.TestResultsMarkdown = markdown;
        return new CodeTaskStepResult(step.Id, result.Status is ValidationStatus.Passed or ValidationStatus.CouldNotRun,
            ValidationReportFormatter.Headline(result), [], markdown, result);
    }

    /// <summary>
    /// One build/test run of the staging copy. Reports of earlier runs in the same workspace are removed first, so a
    /// run never counts the tests of the previous one.
    /// </summary>
    protected async Task<ValidationResult> RunValidationAsync(StagedRun run, ValidationRunOptions? options, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        IValidationRunner runner = Validation ?? throw new InvalidOperationException("The build/test runner is not available.");
        IIsolatedWorkspace workspace = run.Session.Workspace ?? throw new InvalidOperationException("Create the staging copy first.");
        ClearReports(workspace);
        progress?.Report(new CodeTaskProgress("Building and testing the staging copy…"));
        return await runner.RunInWorkspaceAsync(
            workspace,
            options,
            new InlineProgress<ValidationProgress>(p => progress?.Report(new CodeTaskProgress(p.Stage ?? p.Line ?? "Running…"))),
            ct).ConfigureAwait(false);
    }

    /// <summary>The folder the runner writes TRX/JUnit reports into for <paramref name="workspace"/>.</summary>
    public static string ReportsDirectory(IIsolatedWorkspace workspace) => Path.Combine(workspace.ArtifactsDirectory, "reports");

    private static void ClearReports(IIsolatedWorkspace workspace)
    {
        string reports = ReportsDirectory(workspace);
        try
        {
            if (Directory.Exists(reports))
            {
                Directory.Delete(reports, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked report stays; the run still writes its own new file.
        }
    }

    protected static async Task<CodeTaskStepResult> RunCommandStepAsync(StagedRun run, CodeTaskStepContext context, CancellationToken ct)
    {
        if (context.Host is null)
        {
            return new CodeTaskStepResult(context.Step.Id, false, "No terminal is available to run the command.", []);
        }

        await context.Host.OpenTerminalAsync(run.Session.Workspace!.RootPath, context.Step.Description, ct).ConfigureAwait(false);
        return new CodeTaskStepResult(context.Step.Id, true, "The command is typed in a terminal tab in the staging copy for you to run.", []);
    }

    // ------------------------------------------------------------------ apply (the only write to the user's folder)

    /// <summary>
    /// The approved paths that Apply may write. The default keeps all; an override may hold some back and say why in
    /// <paramref name="refused"/> (they stay unchanged in the user's folder).
    /// </summary>
    protected virtual IReadOnlyList<string> SelectPathsToApply(StagedRun run, IReadOnlyList<string> paths, List<string> refused) => paths;

    public async Task<CodeTaskApplyResult> ApplyAsync(CodeTaskApplyContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_runs.TryGetValue(context.Request, out StagedRun? run) || run.Session.Workspace is null)
        {
            return new CodeTaskApplyResult(false, "Nothing is staged for this task.", []);
        }

        await SyncToApprovedAsync(run, context.ApprovedResults, ct, exact: true).ConfigureAwait(false);
        List<string> approvedPaths = context.ApprovedResults.SelectMany(r => r.Changes).Select(c => c.RelativePath.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var refused = new List<string>();
        List<string> paths = [.. SelectPathsToApply(run, approvedPaths, refused)];
        if (paths.Count == 0)
        {
            return new CodeTaskApplyResult(refused.Count == 0,
                refused.Count == 0 ? "Nothing to apply: no approved step changed a file." : "Nothing applied: " + string.Join("; ", refused),
                []);
        }

        progress?.Report(new CodeTaskProgress("Comparing the approved changes with your folder…"));
        IReadOnlyList<ApplyCheck> checks = await run.Session.CheckApplyAsync(paths, ct).ConfigureAwait(false);
        List<ApplyCheck> conflicts = checks.Where(c => c.State == ApplyState.Conflict).ToList();
        List<ApplyCheck> credentials = checks.Where(c => c.NeedsWrite && c.CredentialReason is not null).ToList();

        bool writeMarkers = false;
        if (conflicts.Count > 0 && context.Host is { } host)
        {
            writeMarkers = await host.ConfirmAsync("Conflicts with your folder",
                $"{conflicts.Count} file(s) changed in your folder since staging in a way that clashes with the approved change:\n"
                + string.Join("\n", conflicts.Select(c => "• " + c.RelativePath + ": " + c.Message))
                + "\n\nYes: write them with conflict markers for you to resolve. No: leave those files unchanged.", ct).ConfigureAwait(false);
        }

        bool includeCredentials = credentials.Count == 0
            || (context.Host is not null && await context.Host.ConfirmAsync("Files that look like credentials",
                "These approved files look like they hold credentials:\n" + string.Join("\n", credentials.Select(c => "• " + c.RelativePath + " (" + c.CredentialReason + ")"))
                + "\n\nWrite them to your folder too?", ct).ConfigureAwait(false));

        List<ApplyDecision> decisions = checks.Select(c => new ApplyDecision(c, Choose(c, writeMarkers, includeCredentials))).ToList();
        progress?.Report(new CodeTaskProgress("Writing the approved changes to your folder…"));
        IReadOnlyList<ApplyOutcome> outcomes = await run.Session.ApplyAsync(decisions, ct).ConfigureAwait(false);
        run.Outcomes = outcomes;

        List<string> applied = outcomes.Where(o => o.Applied).Select(o => o.RelativePath).ToList();
        List<ApplyOutcome> failed = outcomes.Where(o => !o.Applied && decisions.First(d => d.Check.RelativePath == o.RelativePath).Choice != ApplyChoice.Skip).ToList();
        int skipped = outcomes.Count - applied.Count - failed.Count;
        string summary = $"Applied {applied.Count} file(s)"
            + (skipped > 0 ? $", left {skipped} unchanged" : string.Empty)
            + (failed.Count > 0 ? $"; {failed.Count} not written: " + string.Join("; ", failed.Select(f => f.RelativePath + " (" + f.Message + ")")) : string.Empty)
            + (refused.Count > 0 ? "; held back: " + string.Join("; ", refused) : string.Empty)
            + ".";
        return new CodeTaskApplyResult(failed.Count == 0, summary, applied);
    }

    private static ApplyChoice Choose(ApplyCheck check, bool writeMarkers, bool includeCredentials)
    {
        if (check.CredentialReason is not null && !includeCredentials)
        {
            return ApplyChoice.Skip;
        }

        return check.State switch
        {
            ApplyState.Clean or ApplyState.MergedCleanly => ApplyChoice.Apply,
            ApplyState.Conflict when writeMarkers && check.MergedText is not null => ApplyChoice.WriteWithConflictMarkers,
            _ => ApplyChoice.Skip
        };
    }

    // ------------------------------------------------------------------ for the UI

    public StagedWritingSession? SessionFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.Session : null;

    public string? ReviewPromptFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.LastReviewPrompt : null;

    public IReadOnlyList<ApplyOutcome> OutcomesFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.Outcomes : [];

    public async Task DiscardAsync(CodeTaskExecutionRequest request, CancellationToken ct = default)
    {
        if (_runs.TryGetValue(request, out StagedRun? run))
        {
            _runs.Remove(request);
            await run.Session.DiscardAsync(ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ helpers for subclasses

    /// <summary>The run state of <paramref name="request"/>, created on first use (no staging copy yet).</summary>
    protected StagedRun RunFor(CodeTaskExecutionRequest request) =>
        _runs.GetValue(request, _ => CreateRun(new StagedWritingSession(Workspaces, Model, Clock) { StagingLabel = StagingLabel }));

    /// <summary>The run state of <paramref name="request"/>, or null when nothing ran for it.</summary>
    protected StagedRun? FindRun(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run : null;

    /// <summary>Creates the per-request state; subclasses return their own <see cref="StagedRun"/> subtype.</summary>
    protected virtual StagedRun CreateRun(StagedWritingSession session) => new(session);

    /// <summary>The plan's file steps as the session's per-file list.</summary>
    protected virtual IReadOnlyList<PlannedFileChange> FileSteps(CodeTaskPlan plan) =>
        plan.Steps
            .Where(s => s.Kind is CodeTaskStepKind.WriteFile or CodeTaskStepKind.EditFile or CodeTaskStepKind.DeleteFile && s.TargetFiles.Count > 0)
            .Select(s => new PlannedFileChange(
                s.TargetFiles[0],
                s.Kind switch
                {
                    CodeTaskStepKind.WriteFile => PlannedChangeAction.Create,
                    CodeTaskStepKind.DeleteFile => PlannedChangeAction.Delete,
                    _ => PlannedChangeAction.Modify
                },
                s.Description))
            .ToList();

    /// <summary>
    /// Brings the staging copy back to "approved results only": files written by a step that was redone, skipped or is
    /// about to run again get the content of the last approved change (or their original). With <paramref name="exact"/>,
    /// every approved file is also rewritten to its approved content (anything changed later is dropped). The writes of
    /// <paramref name="currentStepId"/> are kept when the run says that step iterates in place (<see cref="StagedRun.KeepsWrites"/>).
    /// </summary>
    protected static async Task SyncToApprovedAsync(StagedRun run, IReadOnlyList<CodeTaskStepResult> approved, CancellationToken ct, bool exact = false, string? currentStepId = null)
    {
        var expected = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (CodeFileChange change in approved.SelectMany(r => r.Changes))
        {
            expected[change.RelativePath.Replace('\\', '/')] = change.Kind == CodeFileChangeKind.Delete ? null : change.ProposedText;
        }

        var approvedIds = approved.Select(r => r.StepId).ToHashSet(StringComparer.Ordinal);
        var toRestore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string stepId, List<string> paths) in run.WritesByStep.ToList())
        {
            bool keep = currentStepId is not null && stepId == currentStepId && run.KeepsWrites(stepId);
            if (!approvedIds.Contains(stepId) && !keep)
            {
                toRestore.UnionWith(paths);
                run.WritesByStep.Remove(stepId);
            }
        }

        if (exact)
        {
            toRestore.UnionWith(expected.Keys);
        }

        foreach (string path in toRestore)
        {
            if (expected.TryGetValue(path, out string? content))
            {
                await run.Session.RestoreAsync(path, content, ct).ConfigureAwait(false);
            }
            else
            {
                await run.Session.RejectAsync(path, ct).ConfigureAwait(false);
            }
        }
    }

    protected static CodeFileChange ToChange(string path, string? before, string? after)
    {
        CodeFileChangeKind kind = before is null ? CodeFileChangeKind.Add : after is null ? CodeFileChangeKind.Delete : CodeFileChangeKind.Modify;
        return new CodeFileChange(path, kind, before, after);
    }

    /// <summary>Per-request state: the staging session and what each step wrote.</summary>
    protected class StagedRun(StagedWritingSession session)
    {
        public StagedWritingSession Session { get; } = session;

        public CodeTaskPlan? SyncedPlan { get; set; }

        /// <summary>Files each step wrote into the staging copy (rolled back when the step is redone or skipped).</summary>
        public Dictionary<string, List<string>> WritesByStep { get; } = new(StringComparer.Ordinal);

        public string? TestResultsMarkdown { get; set; }

        public string? LastReviewPrompt { get; set; }

        public IReadOnlyList<ApplyOutcome> Outcomes { get; set; } = [];

        /// <summary>
        /// True for a step whose staged writes must survive a redo of that same step (a step that iterates in place,
        /// such as the test writer's run step); false by default. Skipped or later steps still roll them back.
        /// </summary>
        public virtual bool KeepsWrites(string stepId) => false;
    }

    /// <summary>Synchronous IProgress (Progress&lt;T&gt; posts to a captured context and arrives late or never on a pool thread).</summary>
    protected sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
