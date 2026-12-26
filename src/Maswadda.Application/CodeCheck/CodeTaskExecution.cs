using Maswadda.Application.Validation;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Application.CodeCheck;

/// <summary>Families of executors that plug into the Checker later (each needs the user's permission to be built).</summary>
public enum CodeTaskExecutorKind
{
    /// <summary>Hands the task to an external coding agent (Claude Code first).</summary>
    AdapterAgent = 0,

    /// <summary>Writes several files (into a staging copy first).</summary>
    MultiFileWriter = 1,

    /// <summary>Writes tests for the task (usually with a larger model).</summary>
    TestWriter = 2,

    Other = 3
}

/// <summary>Whether an executor can run for a packet, why not, and how to fix it.</summary>
public sealed record CodeTaskExecutorAvailability(bool IsAvailable, string Reason, string? Fix = null);

/// <summary>What the user hands to an executor: the packet, optional checker findings and the rendered Claude Code prompt.</summary>
public sealed record CodeTaskExecutionRequest(
    CodeTaskPacket Packet,
    CheckerResult? Findings,
    string ClaudeCodePrompt,
    AiModelTier Tier)
{
    /// <summary>The repo the task targets (<see cref="CodeTaskPacket.TargetRepoFolder"/>); null when no folder is linked.</summary>
    public string? TargetRepoFolder => Packet.TargetRepoFolder;
}

/// <summary>What a plan step does.</summary>
public enum CodeTaskStepKind
{
    WriteFile = 0,
    EditFile = 1,
    DeleteFile = 2,

    /// <summary>A review step (e.g. an interactive Claude Code session over the staged changes in a terminal tab).</summary>
    Review = 3,

    /// <summary>Build/test or another command, run visibly (terminal) with the user's approval.</summary>
    RunCommand = 4,

    Other = 5,

    /// <summary>
    /// Build and run the tests in an isolated workspace through agent L's <see cref="IValidationRunner"/>: a staging
    /// workspace via <see cref="IValidationRunner.RunInWorkspaceAsync"/>, or the target repo with the staged changes as
    /// overlays via <see cref="IValidationRunner.RunAsync"/> and <see cref="CodeTaskValidation.ForPacket"/>. The result goes
    /// in <see cref="CodeTaskStepResult.Validation"/>.
    /// </summary>
    Validate = 6
}

/// <summary>One step of a plan. <see cref="TargetFiles"/> are relative to the target repo folder.</summary>
public sealed record CodeTaskPlanStep(
    string Id,
    string Title,
    string Description,
    CodeTaskStepKind Kind,
    IReadOnlyList<string> TargetFiles);

/// <summary>An executor's proposal: what it will do, step by step. Producing a plan has no side effects.</summary>
public sealed record CodeTaskPlan(string Summary, IReadOnlyList<CodeTaskPlanStep> Steps, IReadOnlyList<string> Risks);

/// <summary>How a proposed change touches a file.</summary>
public enum CodeFileChangeKind
{
    Add = 0,
    Modify = 1,
    Delete = 2
}

/// <summary>A proposed (not yet applied) change to one file, relative to the target repo folder.</summary>
public sealed record CodeFileChange(string RelativePath, CodeFileChangeKind Kind, string? OriginalText, string? ProposedText)
{
    /// <summary>Unified diff of the change, for the approval view.</summary>
    public string UnifiedDiff => TextDiff.Unified(
        RelativePath,
        Kind == CodeFileChangeKind.Add ? null : OriginalText ?? string.Empty,
        Kind == CodeFileChangeKind.Delete ? null : ProposedText ?? string.Empty);
}

/// <summary>
/// Result of one executed step: proposed changes (with diffs), a summary and a log, plus the build/test result of a
/// <see cref="CodeTaskStepKind.Validate"/> step. A result is a proposal until the user approves it; executors stage changes
/// (e.g. in a staging workspace from <c>IIsolatedWorkspaceFactory</c>) and never write into the repo before
/// <see cref="ICodeTaskExecutor.ApplyAsync"/>.
/// </summary>
public sealed record CodeTaskStepResult(
    string StepId,
    bool Succeeded,
    string Summary,
    IReadOnlyList<CodeFileChange> Changes,
    string? Log = null,
    ValidationResult? Validation = null);

/// <summary>Progress line for the visible progress indicator (rule 8: long work is always visible and cancellable).</summary>
public sealed record CodeTaskProgress(string Message, double? Percent = null)
{
    /// <summary>What the model has written so far; null when this step writes nothing.</summary>
    public string? Text { get; init; }

    /// <summary>What the model reasoned so far.</summary>
    public string? Reasoning { get; init; }

    /// <summary>A preview that reports <paramref name="message"/> with the text so far to <paramref name="progress"/>.</summary>
    public static IAnswerPreview? Live(IProgress<CodeTaskProgress>? progress, string message) => progress is null ? null : new LiveText(progress, message);

    private sealed class LiveText(IProgress<CodeTaskProgress> progress, string message) : IAnswerPreview
    {
        private string? _reasoning;

        public void Report(string value) => progress.Report(new CodeTaskProgress(message) { Text = value, Reasoning = _reasoning });

        public void ReportReasoning(string value)
        {
            _reasoning = value;
            progress.Report(new CodeTaskProgress(message) { Reasoning = value });
        }
    }
}

/// <summary>Everything an executor gets for one step.</summary>
public sealed record CodeTaskStepContext(
    CodeTaskExecutionRequest Request,
    CodeTaskPlan Plan,
    CodeTaskPlanStep Step,
    IReadOnlyList<CodeTaskStepResult> ApprovedResults,
    string? Feedback,
    ICodeTaskExecutionHost? Host)
{
    /// <summary>All file changes approved so far (staged, not applied), in order; a validate step overlays them.</summary>
    public IReadOnlyList<CodeFileChange> StagedChanges => ApprovedResults.SelectMany(r => r.Changes).ToList();
}

/// <summary>Everything an executor gets to apply the approved results.</summary>
public sealed record CodeTaskApplyContext(
    CodeTaskExecutionRequest Request,
    CodeTaskPlan Plan,
    IReadOnlyList<CodeTaskStepResult> ApprovedResults,
    ICodeTaskExecutionHost? Host);

/// <summary>What applying did.</summary>
public sealed record CodeTaskApplyResult(bool Succeeded, string Summary, IReadOnlyList<string> AppliedFiles);

/// <summary>
/// UI services an interactive executor may use (implemented by the app): a visible terminal tab and confirmations.
/// </summary>
/// <remarks>WAVE2-MERGE: implement in the App on top of the integrated terminal (TerminalCommands / TerminalSessionService) and IDialogService.</remarks>
public interface ICodeTaskExecutionHost
{
    /// <summary>Opens a visible terminal tab in <paramref name="workingDirectory"/>, optionally typing <paramref name="commandLine"/> for the user to run.</summary>
    Task OpenTerminalAsync(string workingDirectory, string? commandLine, CancellationToken ct = default);

    /// <summary>Asks the user a yes/no question.</summary>
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);
}

/// <summary>
/// Extension point for the later, permission-gated agents (adapter agent / Claude Code, staged multi-file writer, test
/// writer). Executors are INTERACTIVE and STEP-APPROVED, driven only by <see cref="CodeTaskExecutionSession"/>:
/// plan → user approves → execute one step → show its diff → user approves (or redoes/skips) → … → user applies.
/// Rules for implementations: no side effects in <see cref="PlanAsync"/>; <see cref="ExecuteStepAsync"/> returns proposed
/// changes and may only write into its own staging area; only <see cref="ApplyAsync"/> touches the target repo, and only
/// with approved results; everything honours cancellation and reports progress.
/// </summary>
public interface ICodeTaskExecutor
{
    string Id { get; }

    string DisplayName { get; }

    string Description { get; }

    CodeTaskExecutorKind Kind { get; }

    /// <summary>Can this executor run for <paramref name="packet"/>? Cheap; no work is done.</summary>
    CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet);

    /// <summary>Proposes a plan. <paramref name="feedback"/> is the user's comment when they asked for a revised plan.</summary>
    Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct);

    /// <summary>Executes ONE approved step and returns its proposed changes (staged, not applied).</summary>
    Task<CodeTaskStepResult> ExecuteStepAsync(CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct);

    /// <summary>Applies the approved results to the target repo (called only after the user's explicit Apply).</summary>
    Task<CodeTaskApplyResult> ApplyAsync(CodeTaskApplyContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct);
}

/// <summary>States of a <see cref="CodeTaskExecutionSession"/>. "Awaiting…" states wait for the user.</summary>
public enum CodeTaskSessionState
{
    NotStarted = 0,
    Planning = 1,
    AwaitingPlanApproval = 2,
    ReadyForStep = 3,
    RunningStep = 4,
    AwaitingStepApproval = 5,
    ReadyToApply = 6,
    Applying = 7,
    Completed = 8,
    Cancelled = 9,
    Failed = 10
}

/// <summary>
/// Drives one executor through the approval-gated flow. Every transition is a user action; nothing chains automatically and
/// nothing runs in the background. Invalid transitions throw <see cref="InvalidOperationException"/>. <see cref="Cancel"/>
/// stops a running plan/step/apply at any time.
/// </summary>
public sealed class CodeTaskExecutionSession
{
    private readonly ICodeTaskExecutor _executor;
    private readonly ICodeTaskExecutionHost? _host;
    private readonly List<CodeTaskStepResult> _approved = [];
    private readonly List<string> _skipped = [];
    private CancellationTokenSource? _running;

    public CodeTaskExecutionSession(ICodeTaskExecutor executor, CodeTaskExecutionRequest request, ICodeTaskExecutionHost? host = null)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        Request = request ?? throw new ArgumentNullException(nameof(request));
        _host = host;
    }

    /// <summary>Raised after every state change (on the caller's thread).</summary>
    public event Action<CodeTaskExecutionSession>? Changed;

    /// <summary>Progress from the executor while planning, running a step or applying.</summary>
    public event Action<CodeTaskProgress>? ProgressReported;

    public CodeTaskExecutionRequest Request { get; }

    public CodeTaskSessionState State { get; private set; } = CodeTaskSessionState.NotStarted;

    public CodeTaskPlan? Plan { get; private set; }

    /// <summary>Index of the next (or current) step in <see cref="Plan"/>.</summary>
    public int StepIndex { get; private set; }

    public CodeTaskPlanStep? CurrentStep => Plan is not null && StepIndex < Plan.Steps.Count ? Plan.Steps[StepIndex] : null;

    /// <summary>The step result waiting for approval.</summary>
    public CodeTaskStepResult? PendingResult { get; private set; }

    public IReadOnlyList<CodeTaskStepResult> ApprovedResults => _approved;

    public IReadOnlyList<string> SkippedStepIds => _skipped;

    public CodeTaskApplyResult? ApplyResult { get; private set; }

    public string? LastError { get; private set; }

    public bool IsBusy => State is CodeTaskSessionState.Planning or CodeTaskSessionState.RunningStep or CodeTaskSessionState.Applying;

    public bool IsFinished => State is CodeTaskSessionState.Completed or CodeTaskSessionState.Cancelled or CodeTaskSessionState.Failed;

    /// <summary>Asks the executor for a plan (first time, or a revision with <paramref name="feedback"/>).</summary>
    public Task PlanAsync(string? feedback = null, CancellationToken ct = default)
    {
        Require(CodeTaskSessionState.NotStarted, CodeTaskSessionState.AwaitingPlanApproval);
        return RunAsync(CodeTaskSessionState.Planning, async token =>
        {
            CodeTaskPlan plan = await _executor.PlanAsync(Request, feedback, Progress(), token).ConfigureAwait(false);
            Plan = plan ?? throw new InvalidOperationException("The executor returned no plan.");
            StepIndex = 0;
            _approved.Clear();
            _skipped.Clear();
            return CodeTaskSessionState.AwaitingPlanApproval;
        }, ct);
    }

    /// <summary>The user accepts the plan.</summary>
    public void ApprovePlan()
    {
        Require(CodeTaskSessionState.AwaitingPlanApproval);
        SetState(NextStepState());
    }

    /// <summary>Runs the current step (only after the plan and all earlier steps were approved or skipped).</summary>
    public Task RunNextStepAsync(CancellationToken ct = default)
    {
        Require(CodeTaskSessionState.ReadyForStep);
        return RunStepAsync(feedback: null, ct);
    }

    /// <summary>The user rejects the pending result and asks for it again with <paramref name="feedback"/>.</summary>
    public Task RedoStepAsync(string feedback, CancellationToken ct = default)
    {
        Require(CodeTaskSessionState.AwaitingStepApproval);
        PendingResult = null;
        return RunStepAsync(feedback, ct);
    }

    /// <summary>The user approves the pending step result (its changes stay staged until Apply).</summary>
    public void ApproveStep()
    {
        Require(CodeTaskSessionState.AwaitingStepApproval);
        _approved.Add(PendingResult!);
        PendingResult = null;
        StepIndex++;
        SetState(NextStepState());
    }

    /// <summary>The user skips the current step (before running it, or instead of approving its result).</summary>
    public void SkipStep()
    {
        Require(CodeTaskSessionState.ReadyForStep, CodeTaskSessionState.AwaitingStepApproval);
        _skipped.Add(CurrentStep!.Id);
        PendingResult = null;
        StepIndex++;
        SetState(NextStepState());
    }

    /// <summary>Applies the approved results to the target repo: the only operation that changes the user's files.</summary>
    public Task ApplyAsync(CancellationToken ct = default)
    {
        Require(CodeTaskSessionState.ReadyToApply);
        return RunAsync(CodeTaskSessionState.Applying, async token =>
        {
            ApplyResult = await _executor.ApplyAsync(new CodeTaskApplyContext(Request, Plan!, _approved.ToList(), _host), Progress(), token).ConfigureAwait(false);
            if (!ApplyResult.Succeeded)
            {
                LastError = ApplyResult.Summary;
                return CodeTaskSessionState.Failed;
            }

            return CodeTaskSessionState.Completed;
        }, ct);
    }

    /// <summary>Stops whatever is running and ends the session. Staged work is left for the executor to discard.</summary>
    public void Cancel()
    {
        if (IsFinished)
        {
            return;
        }

        try
        {
            _running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The operation finished while cancelling.
        }

        PendingResult = null;
        SetState(CodeTaskSessionState.Cancelled);
    }

    private Task RunStepAsync(string? feedback, CancellationToken ct) =>
        RunAsync(CodeTaskSessionState.RunningStep, async token =>
        {
            var context = new CodeTaskStepContext(Request, Plan!, CurrentStep!, _approved.ToList(), feedback, _host);
            CodeTaskStepResult result = await _executor.ExecuteStepAsync(context, Progress(), token).ConfigureAwait(false);
            PendingResult = result ?? throw new InvalidOperationException("The executor returned no step result.");
            return CodeTaskSessionState.AwaitingStepApproval;
        }, ct);

    private async Task RunAsync(CodeTaskSessionState busyState, Func<CancellationToken, Task<CodeTaskSessionState>> work, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        LastError = null;
        SetState(busyState);
        try
        {
            CodeTaskSessionState next = await work(cts.Token).ConfigureAwait(false);
            if (State == busyState)
            {
                SetState(next);
            }
        }
        catch (OperationCanceledException)
        {
            if (State != CodeTaskSessionState.Cancelled)
            {
                SetState(CodeTaskSessionState.Cancelled);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            SetState(CodeTaskSessionState.Failed);
        }
        finally
        {
            _running = null;
        }
    }

    private CodeTaskSessionState NextStepState() =>
        Plan is not null && StepIndex < Plan.Steps.Count ? CodeTaskSessionState.ReadyForStep : CodeTaskSessionState.ReadyToApply;

    private IProgress<CodeTaskProgress> Progress() => new InlineProgress(p => ProgressReported?.Invoke(p));

    private void Require(params CodeTaskSessionState[] allowed)
    {
        if (!allowed.Contains(State))
        {
            throw new InvalidOperationException($"Not allowed while the session is {State} (needs {string.Join(" or ", allowed)}).");
        }
    }

    private void SetState(CodeTaskSessionState state)
    {
        State = state;
        Changed?.Invoke(this);
    }

    /// <summary>Synchronous IProgress (Progress&lt;T&gt; would post to a captured context and arrive late).</summary>
    private sealed class InlineProgress(Action<CodeTaskProgress> report) : IProgress<CodeTaskProgress>
    {
        public void Report(CodeTaskProgress value) => report(value);
    }
}

/// <summary>All registered executors (from DI). Only a placeholder is registered until the user approves building one.</summary>
public sealed class CodeTaskExecutorRegistry
{
    public CodeTaskExecutorRegistry(IEnumerable<ICodeTaskExecutor> executors)
    {
        All = (executors ?? []).ToList();
    }

    public IReadOnlyList<ICodeTaskExecutor> All { get; }

    /// <summary>Executors that can run for <paramref name="packet"/> right now.</summary>
    public IReadOnlyList<ICodeTaskExecutor> AvailableFor(CodeTaskPacket packet) =>
        All.Where(e => e.GetAvailability(packet).IsAvailable).ToList();

    public ICodeTaskExecutor? Find(string id) => All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The only executor registered today: a placeholder for the adapter-agent hand-off (Claude Code), which needs the user's
/// permission to build. It is never available and does nothing; the Checker hides unavailable executors.
/// </summary>
public sealed class PlannedAdapterAgentExecutor : ICodeTaskExecutor
{
    public string Id => "adapter-agent.claude-code";

    public string DisplayName => "Hand off to Claude Code (planned)";

    public string Description => "Step-approved hand-off of the task packet to Claude Code. Planned; needs your permission to build.";

    public CodeTaskExecutorKind Kind => CodeTaskExecutorKind.AdapterAgent;

    public CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet) =>
        new(false, "The adapter-agent hand-off is planned for a later step and needs your permission.", "Use \"Copy Claude Code prompt\" for now.");

    public Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct) =>
        throw new NotSupportedException(GetAvailability(request.Packet).Reason);

    public Task<CodeTaskStepResult> ExecuteStepAsync(CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct) =>
        throw new NotSupportedException(GetAvailability(context.Request.Packet).Reason);

    public Task<CodeTaskApplyResult> ApplyAsync(CodeTaskApplyContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct) =>
        throw new NotSupportedException(GetAvailability(context.Request.Packet).Reason);
}
