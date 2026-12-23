using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Application.Models;

namespace Maswadda.Application.StagedWriting;

/// <summary>
/// Optional host capability (implemented by the app) for the Claude Code review step: start <c>claude</c> in a new terminal
/// tab with the review prompt typed in but NOT sent, then wait, without blocking the UI, until the user says the review
/// is finished. Hosts without it get the plain <see cref="ICodeTaskExecutionHost"/> fallback (the command line is typed for
/// the user to run, and a confirmation collects the result).
/// </summary>
public interface IClaudeCodeReviewHost
{
    /// <summary>Opens the tab in <paramref name="workingDirectory"/>, starts Claude Code and types <paramref name="prompt"/>; returns a status line.</summary>
    Task<string> StartClaudeReviewAsync(string workingDirectory, string prompt, CancellationToken ct = default);

    /// <summary>Completes with true when the user wants Claude Code's changes collected, false when they skip the review.</summary>
    Task<bool> WaitForReviewFinishedAsync(CancellationToken ct = default);
}

/// <summary>
/// The staged multi-file writer as an <see cref="ICodeTaskExecutor"/> (agent J's extension point), driven by
/// <see cref="CodeTaskExecutionSession"/>: plan (no side effects) → one step per file, written by the local model into an
/// isolated staging copy (agent L's workspace) → a Claude Code review step in a terminal tab → build/test steps through
/// L's validation runner → apply, the only call that writes the user's folder. Every result is a proposal: a step the
/// user redoes or skips is rolled back in the staging copy before the next one runs, and Apply writes exactly the
/// approved content (3-way merged with any edits the user made meanwhile; clashes only with the user's consent).
/// </summary>
public sealed partial class StagedWriterExecutor : ICodeTaskExecutor
{
    public const string ExecutorId = "staged-writer";
    public const string ReviewStepId = "review";
    public const string ValidateDraftStepId = "validate-draft";
    public const string ValidateFinalStepId = "validate-final";

    private readonly IIsolatedWorkspaceFactory _workspaces;
    private readonly ICodeCheckModelPort? _model;
    private readonly IValidationRunner? _validation;
    private readonly Func<DateTimeOffset>? _clock;
    private readonly ConditionalWeakTable<CodeTaskExecutionRequest, StagedRun> _runs = new();

    public StagedWriterExecutor(
        IIsolatedWorkspaceFactory workspaces,
        ICodeCheckModelPort? model = null,
        IValidationRunner? validation = null,
        Func<DateTimeOffset>? clock = null)
    {
        _workspaces = workspaces ?? throw new ArgumentNullException(nameof(workspaces));
        _model = model;
        _validation = validation;
        _clock = clock;
    }

    public string Id => ExecutorId;

    public string DisplayName => "Write code for this task…";

    public string Description =>
        "Plan the change, write it file by file in an isolated staging copy, let Claude Code review it in a terminal tab, build and test it, then apply only what you approve.";

    public CodeTaskExecutorKind Kind => CodeTaskExecutorKind.MultiFileWriter;

    public CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (string.IsNullOrWhiteSpace(packet.TargetRepoFolder))
        {
            return new CodeTaskExecutorAvailability(false, "No repository folder is linked to this task.",
                "Add a Folder card for the repository to the pad (or link a folder in the Checker) and pick it as the target.");
        }

        return Directory.Exists(packet.TargetRepoFolder)
            ? new CodeTaskExecutorAvailability(true, "Writes the change in a staging copy first; your folder changes only when you apply.")
            : new CodeTaskExecutorAvailability(false, $"The target folder does not exist: {packet.TargetRepoFolder}", "Pick another target folder.");
    }

    // ------------------------------------------------------------------ plan (no side effects)

    public async Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string root = request.TargetRepoFolder is { Length: > 0 } folder && Directory.Exists(folder)
            ? folder
            : throw new InvalidOperationException(GetAvailability(request.Packet).Reason);

        progress?.Report(new CodeTaskProgress("Reading the repository's file list (read-only)…", 5));
        IReadOnlyList<string> repoFiles = await Task.Run(() => StagedWritingSession.ListRepositoryFiles(root), ct).ConfigureAwait(false);
        var risks = new List<string>();
        List<PlannedFileChange> plan = [];

        AiModelReadiness? readiness = _model?.CheckReadiness(request.Tier, CodeModelPurpose.Analyze);
        if (_model is not null && readiness is { CanRun: true })
        {
            progress?.Report(new CodeTaskProgress($"Asking {readiness.ModelName ?? "the local model"} for a plan…", 30));
            (string system, string user) = StagedWriterPrompts.Plan(request.Packet, repoFiles, Path.GetFileName(root.TrimEnd('\\', '/')), feedback);
            AiResult<CodeModelReply> reply = await _model.GenerateAsync(new CodeModelRequest(request.Tier, CodeModelPurpose.Analyze, system, user, MaxTokens: 768, Temperature: 0.1f), ct).ConfigureAwait(false);
            if (reply is { IsSuccess: true, Value: { } value })
            {
                plan = [.. StagedPlanParser.Parse(value.Text)];
                if (plan.Count == 0)
                {
                    risks.Add($"{value.ModelName} gave no usable file list; the plan below comes from the files the task references.");
                }
            }
            else
            {
                risks.Add("The local model failed: " + (reply.Message ?? "no reply") + " The plan below comes from the files the task references.");
            }
        }
        else
        {
            risks.Add((readiness?.StatusLine ?? "No local model is set up.") + " The plan comes from the files the task references; Claude Code can write the rest in the review step.");
        }

        if (plan.Count == 0)
        {
            plan = [.. FromPacket(request.Packet)];
        }

        plan = [.. ApplyFeedbackEdits(plan, feedback)];
        plan = [.. StagedWritingSession.FixActions(plan, root)];

        var steps = new List<CodeTaskPlanStep>();
        int index = 1;
        foreach (PlannedFileChange file in plan)
        {
            CodeTaskStepKind kind = file.Action switch
            {
                PlannedChangeAction.Create => CodeTaskStepKind.WriteFile,
                PlannedChangeAction.Delete => CodeTaskStepKind.DeleteFile,
                _ => CodeTaskStepKind.EditFile
            };
            string verb = file.Action switch
            {
                PlannedChangeAction.Create => "Write",
                PlannedChangeAction.Delete => "Delete",
                _ => "Edit"
            };
            steps.Add(new CodeTaskPlanStep($"file-{index++}", $"{verb} {file.RelativePath}", file.Reason, kind, [file.RelativePath]));
        }

        IReadOnlyList<string> planned = plan.Select(p => p.RelativePath).ToList();
        if (_validation is not null)
        {
            steps.Add(new CodeTaskPlanStep(ValidateDraftStepId, "Build and test the draft",
                "Runs the project's build and tests in the staging copy; the result goes into Claude Code's review bundle.", CodeTaskStepKind.Validate, []));
        }

        steps.Add(new CodeTaskPlanStep(ReviewStepId, "Claude Code review",
            "Opens Claude Code in a terminal tab in the staging copy with the review prompt typed in (not sent): it audits the changes against the task and fixes them in place. You press Enter and drive it; then collect its changes here.",
            CodeTaskStepKind.Review, planned));
        if (_validation is not null)
        {
            steps.Add(new CodeTaskPlanStep(ValidateFinalStepId, "Build and test after the review",
                "Runs the build and tests again on the reviewed staging copy.", CodeTaskStepKind.Validate, []));
        }

        if (request.Tier == AiModelTier.Tiny)
        {
            risks.Add("A Tiny model drafts small, single-file edits well but often gets larger changes wrong: review every diff, and let Claude Code audit it before applying.");
        }

        risks.Add($"Files over {StagedWriterPrompts.MaxFileCharsForModel:N0} characters are not rewritten by the local model; skip their step and let Claude Code change them.");
        string summary = plan.Count == 0
            ? "No file steps: Claude Code writes the change in the review step, in a staging copy."
            : $"{plan.Count} file step(s) written into a staging copy, then a Claude Code review{(_validation is null ? string.Empty : " and build/test runs")}.";
        progress?.Report(new CodeTaskProgress("Plan ready.", 100));
        return new CodeTaskPlan(summary, steps, risks);
    }

    /// <summary>Files the packet references (resolved excerpts), as modify steps: the model-free plan.</summary>
    public static IReadOnlyList<PlannedFileChange> FromPacket(CodeTaskPacket packet) =>
        packet.Files
            .Where(f => f.IsResolved && f.RelativePath is not null)
            .Select(f => StagedPlanParser.NormalizePath(f.RelativePath))
            .Where(path => path is not null)
            .Select(path => new PlannedFileChange(path!, PlannedChangeAction.Modify, "Referenced by the task."))
            .DistinctBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Plan edits typed as feedback, one per line: "add path" / "create path", "edit path" / "modify path", "delete path",
    /// "drop path" (take the file out of the plan). Other text is only passed to the model.
    /// </summary>
    public static IReadOnlyList<PlannedFileChange> ApplyFeedbackEdits(IReadOnlyList<PlannedFileChange> plan, string? feedback)
    {
        if (string.IsNullOrWhiteSpace(feedback))
        {
            return plan;
        }

        var result = plan.ToList();
        foreach (string line in feedback.Split('\n'))
        {
            Match match = FeedbackEdit().Match(line.Trim());
            if (!match.Success || StagedPlanParser.NormalizePath(match.Groups["path"].Value) is not { } path)
            {
                continue;
            }

            string verb = match.Groups["verb"].Value.ToLowerInvariant();
            result.RemoveAll(p => p.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            PlannedChangeAction? action = verb switch
            {
                "add" or "create" or "new" => PlannedChangeAction.Create,
                "edit" or "modify" or "change" or "update" => PlannedChangeAction.Modify,
                "delete" or "remove" => PlannedChangeAction.Delete,
                _ => null // drop / skip
            };
            if (action is not null)
            {
                result.Add(new PlannedFileChange(path, action.Value, match.Groups["reason"].Value.Trim() is { Length: > 0 } reason ? reason : "Added by you."));
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ steps (staging only)

    public async Task<CodeTaskStepResult> ExecuteStepAsync(CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        StagedRun run = _runs.GetValue(context.Request, _ => new StagedRun(new StagedWritingSession(_workspaces, _model, _clock)));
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

        await SyncToApprovedAsync(run, context.ApprovedResults, ct).ConfigureAwait(false);
        CodeTaskPlanStep step = context.Step;
        return step.Kind switch
        {
            CodeTaskStepKind.WriteFile or CodeTaskStepKind.EditFile or CodeTaskStepKind.DeleteFile => await WriteStepAsync(run, context, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.Review => await ReviewStepAsync(run, context, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.Validate => await ValidateStepAsync(run, step, progress, ct).ConfigureAwait(false),
            CodeTaskStepKind.RunCommand => await RunCommandStepAsync(run, context, ct).ConfigureAwait(false),
            _ => new CodeTaskStepResult(step.Id, true, "Nothing to do for this step.", [])
        };
    }

    private static async Task<CodeTaskStepResult> WriteStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        CodeTaskPlanStep step = context.Step;
        string path = step.TargetFiles.FirstOrDefault() ?? throw new InvalidOperationException($"Step \"{step.Title}\" names no file.");
        StagedWritingSession session = run.Session;
        string? before = await session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
        progress?.Report(new CodeTaskProgress(step.Kind == CodeTaskStepKind.DeleteFile ? $"Deleting {path} in the staging copy…" : $"Writing {path} with the local model…"));
        AiModelTier? tier = step.Kind == CodeTaskStepKind.DeleteFile ? null : context.Request.Tier;
        AiResult<string> written = await session.WriteFileAsync(path, tier, context.Feedback, ct).ConfigureAwait(false);
        run.WritesByStep[step.Id] = [path];
        if (!written.IsSuccess)
        {
            return new CodeTaskStepResult(step.Id, false, written.Message ?? "Writing failed.", [], "Skip this step to leave the file to Claude Code's review, or Redo with an instruction.");
        }

        string? after = await session.ReadStagedTextAsync(path, ct).ConfigureAwait(false);
        CodeFileChange change = ToChange(path, before, after);
        string summary = step.Kind == CodeTaskStepKind.DeleteFile
            ? $"Deleted {path} in the staging copy."
            : $"Wrote {path} in the staging copy ({session.WrittenWith ?? "local model"}).";
        return new CodeTaskStepResult(step.Id, true, summary, [change]);
    }

    private static async Task<CodeTaskStepResult> ReviewStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        CodeTaskPlanStep step = context.Step;
        StagedWritingSession session = run.Session;
        progress?.Report(new CodeTaskProgress("Writing the review bundle (.maswadda/review.md)…"));
        ReviewBundleResult bundle = await session.WriteReviewBundleAsync(run.TestResultsMarkdown, ct).ConfigureAwait(false);
        await session.MarkReviewStartedAsync(ct).ConfigureAwait(false);
        string prompt = string.IsNullOrWhiteSpace(context.Feedback)
            ? bundle.Prompt
            : bundle.Prompt + " Also: " + ClaudeReviewPrompt.ToSingleLine(context.Feedback);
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
        var changes = new List<CodeFileChange>();
        foreach (StagedFileDiff diff in diffs.Where(d => d.ChangedSinceReview && !d.IsBinary))
        {
            changes.Add(ToChange(diff.RelativePath, session.TextBeforeReview(diff.RelativePath, diff.BaseText), diff.StagedText));
        }

        run.WritesByStep[step.Id] = [.. changes.Select(c => c.RelativePath)];
        string summary = changes.Count == 0
            ? "Claude Code changed nothing in the staging copy."
            : $"Claude Code changed {changes.Count} file(s): {string.Join(", ", changes.Select(c => c.RelativePath))}.";
        return new CodeTaskStepResult(step.Id, true, summary, changes, bundle.Warnings.Count > 0 ? string.Join(Environment.NewLine, bundle.Warnings) : null);
    }

    private async Task<CodeTaskStepResult> ValidateStepAsync(StagedRun run, CodeTaskPlanStep step, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        if (_validation is null)
        {
            return new CodeTaskStepResult(step.Id, false, "The build/test runner is not available.", []);
        }

        progress?.Report(new CodeTaskProgress("Building and testing the staging copy…"));
        ValidationResult result = await _validation.RunInWorkspaceAsync(
            run.Session.Workspace!,
            null,
            new InlineProgress<ValidationProgress>(p => progress?.Report(new CodeTaskProgress(p.Stage ?? p.Line ?? "Running…"))),
            ct).ConfigureAwait(false);
        string markdown = ValidationReportFormatter.ToMarkdown(result, "staging copy");
        run.TestResultsMarkdown = markdown;
        return new CodeTaskStepResult(step.Id, result.Status is ValidationStatus.Passed or ValidationStatus.CouldNotRun,
            ValidationReportFormatter.Headline(result), [], markdown, result);
    }

    private static async Task<CodeTaskStepResult> RunCommandStepAsync(StagedRun run, CodeTaskStepContext context, CancellationToken ct)
    {
        if (context.Host is null)
        {
            return new CodeTaskStepResult(context.Step.Id, false, "No terminal is available to run the command.", []);
        }

        await context.Host.OpenTerminalAsync(run.Session.Workspace!.RootPath, context.Step.Description, ct).ConfigureAwait(false);
        return new CodeTaskStepResult(context.Step.Id, true, "The command is typed in a terminal tab in the staging copy for you to run.", []);
    }

    // ------------------------------------------------------------------ apply (the only write to the user's folder)

    public async Task<CodeTaskApplyResult> ApplyAsync(CodeTaskApplyContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_runs.TryGetValue(context.Request, out StagedRun? run) || run.Session.Workspace is null)
        {
            return new CodeTaskApplyResult(false, "Nothing is staged for this task.", []);
        }

        await SyncToApprovedAsync(run, context.ApprovedResults, ct, exact: true).ConfigureAwait(false);
        List<string> paths = context.ApprovedResults.SelectMany(r => r.Changes).Select(c => c.RelativePath.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0)
        {
            return new CodeTaskApplyResult(true, "Nothing to apply: no approved step changed a file.", []);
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

    /// <summary>The staging session behind <paramref name="request"/> (null until its first step ran).</summary>
    public StagedWritingSession? SessionFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.Session : null;

    /// <summary>The last review prompt typed into Claude Code for <paramref name="request"/>.</summary>
    public string? ReviewPromptFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.LastReviewPrompt : null;

    /// <summary>What the last Apply did, per file.</summary>
    public IReadOnlyList<ApplyOutcome> OutcomesFor(CodeTaskExecutionRequest request) =>
        _runs.TryGetValue(request, out StagedRun? run) ? run.Outcomes : [];

    /// <summary>Removes the staging copy of <paramref name="request"/> (discard, or clean up after apply).</summary>
    public async Task DiscardAsync(CodeTaskExecutionRequest request, CancellationToken ct = default)
    {
        if (_runs.TryGetValue(request, out StagedRun? run))
        {
            _runs.Remove(request);
            await run.Session.DiscardAsync(ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static IReadOnlyList<PlannedFileChange> FileSteps(CodeTaskPlan plan) =>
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
    /// every approved file is also rewritten to its approved content (anything changed later is dropped).
    /// </summary>
    private static async Task SyncToApprovedAsync(StagedRun run, IReadOnlyList<CodeTaskStepResult> approved, CancellationToken ct, bool exact = false)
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
            if (!approvedIds.Contains(stepId))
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

    private static CodeFileChange ToChange(string path, string? before, string? after)
    {
        CodeFileChangeKind kind = before is null ? CodeFileChangeKind.Add : after is null ? CodeFileChangeKind.Delete : CodeFileChangeKind.Modify;
        return new CodeFileChange(path, kind, before, after);
    }

    // "add src/x.cs: why", "drop `old.cs`", "delete tmp.txt"
    [GeneratedRegex(@"^(?:[-*•]\s*)?(?<verb>add|create|new|edit|modify|change|update|delete|remove|drop|skip)\s+`?(?<path>[^\s`:]+)`?\s*(?::\s*(?<reason>.*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeedbackEdit();

    private sealed class StagedRun(StagedWritingSession session)
    {
        public StagedWritingSession Session { get; } = session;

        public CodeTaskPlan? SyncedPlan { get; set; }

        public Dictionary<string, List<string>> WritesByStep { get; } = new(StringComparer.Ordinal);

        public string? TestResultsMarkdown { get; set; }

        public string? LastReviewPrompt { get; set; }

        public IReadOnlyList<ApplyOutcome> Outcomes { get; set; } = [];
    }

    /// <summary>Synchronous IProgress (Progress&lt;T&gt; posts to a captured context and arrives late or never on a pool thread).</summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
