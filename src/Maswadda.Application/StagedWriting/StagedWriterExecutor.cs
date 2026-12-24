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
public sealed partial class StagedWriterExecutor : StagedCodeTaskExecutorBase
{
    public const string ExecutorId = "staged-writer";
    public const string ReviewStepId = "review";
    public const string ValidateDraftStepId = "validate-draft";
    public const string ValidateFinalStepId = "validate-final";
    private const int MaxListedFiles = 2000;

    // Build output and tool folders left out of the plan prompt's file list.
    private static readonly string[] SkippedFolders =
    [
        ".git", ".vs", ".idea", ".vscode", ".maswadda", "bin", "obj", "node_modules", "packages", "__pycache__", ".venv", "venv", "dist", "TestResults", "artifacts"
    ];

    private readonly IRepoFileList? _repoFiles;

    public StagedWriterExecutor(
        IIsolatedWorkspaceFactory workspaces,
        ICodeCheckModelPort? model = null,
        IValidationRunner? validation = null,
        Func<DateTimeOffset>? clock = null,
        IRepoFileList? repoFiles = null)
        : base(workspaces, model, validation, clock)
    {
        _repoFiles = repoFiles;
    }

    public override string Id => ExecutorId;

    public override string DisplayName => "Write code for this task…";

    public override string Description =>
        "Plan the change, write it file by file in an isolated staging copy, let Claude Code review it in a terminal tab, build and test it, then apply only what you approve.";

    public override CodeTaskExecutorKind Kind => CodeTaskExecutorKind.MultiFileWriter;

    public override CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet)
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

    public override async Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string root = request.TargetRepoFolder is { Length: > 0 } folder && Directory.Exists(folder)
            ? folder
            : throw new InvalidOperationException(GetAvailability(request.Packet).Reason);

        progress?.Report(new CodeTaskProgress("Reading the repository's file list (read-only)…", 5));
        IReadOnlyList<string> repoFiles = await Task.Run(() => _repoFiles?.List(root, SkippedFolders, MaxListedFiles) ?? [], ct).ConfigureAwait(false);
        repoFiles = [.. repoFiles.OrderBy(f => f.Count(c => c == '/'))]; // top folders first: the prompt shows only the first ones
        var risks = new List<string>();
        List<PlannedFileChange> plan = [];

        AiModelReadiness? readiness = Model?.CheckReadiness(request.Tier, CodeModelPurpose.Analyze);
        if (Model is not null && readiness is { CanRun: true })
        {
            progress?.Report(new CodeTaskProgress($"Asking {readiness.ModelName ?? "the local model"} for a plan…", 30));
            (string system, string user) = StagedWriterPrompts.Plan(request.Packet, repoFiles, Path.GetFileName(root.TrimEnd('\\', '/')), feedback);
            AiResult<CodeModelReply> reply = await Model.GenerateAsync(new CodeModelRequest(request.Tier, CodeModelPurpose.Analyze, system, user, MaxTokens: 768, Temperature: 0.1f), ct).ConfigureAwait(false);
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
        if (Validation is not null)
        {
            steps.Add(new CodeTaskPlanStep(ValidateDraftStepId, "Build and test the draft",
                "Runs the project's build and tests in the staging copy; the result goes into Claude Code's review bundle.", CodeTaskStepKind.Validate, []));
        }

        steps.Add(new CodeTaskPlanStep(ReviewStepId, "Claude Code review",
            "Opens Claude Code in a terminal tab in the staging copy with the review prompt typed in (not sent): it audits the changes against the task and fixes them in place. You press Enter and drive it; then collect its changes here.",
            CodeTaskStepKind.Review, planned));
        if (Validation is not null)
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
            : $"{plan.Count} file step(s) written into a staging copy, then a Claude Code review{(Validation is null ? string.Empty : " and build/test runs")}.";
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

    // ------------------------------------------------------------------ steps (staging only; review, validate and apply come from the base)

    protected override async Task<CodeTaskStepResult> ExecuteFileStepAsync(StagedRun run, CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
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

    // "add src/x.cs: why", "drop `old.cs`", "delete tmp.txt"
    [GeneratedRegex(@"^(?:[-*•]\s*)?(?<verb>add|create|new|edit|modify|change|update|delete|remove|drop|skip)\s+`?(?<path>[^\s`:]+)`?\s*(?::\s*(?<reason>.*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeedbackEdit();
}
