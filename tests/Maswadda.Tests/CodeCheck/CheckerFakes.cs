using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Application.Models;

namespace Maswadda.Tests.CodeCheck;

/// <summary>Text assistant that returns a canned rewrite (or fails when the reply is null).</summary>
public sealed class FakeTextAssistant(string? reply) : IAiTextAssistant
{
    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.Fail("not used"));

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) =>
        Task.FromResult(reply is null ? AiResult<string>.NotConfigured() : AiResult<string>.Ok(reply));
}

/// <summary>Code model that can (or can't) run and replies with a canned text; records the prompts it got.</summary>
public sealed class FakeCodeModel(string reply, bool canRun = true, bool analyzeCanRun = true) : ICodeCheckModelPort
{
    public List<CodeModelRequest> Requests { get; } = [];

    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        canRun && (purpose == CodeModelPurpose.WriteCode || analyzeCanRun)
        ? new AiModelReadiness(tier, true, "Qwen2.5-Coder-0.5B", 988_000_000, 2_300_000_000, 8_000_000_000, 4096, "CPU", "Qwen2.5-Coder-0.5B (0.92 GB) on CPU.", null)
        : AiModelReadiness.Unavailable(tier, "no tiny chat or coder model (≤ 2.4 GB) is installed.", "Download Qwen2.5-Coder-0.5B.");

    public Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        request.Preview?.Report(reply[..(reply.Length / 2)]);
        request.Preview?.Report(reply);
        return Task.FromResult(canRun
            ? AiResult<CodeModelReply>.Ok(new CodeModelReply(reply, "Qwen2.5-Coder-0.5B", request.Tier, 12))
            : AiResult<CodeModelReply>.Fail("can't run"));
    }
}

/// <summary>Validation runner double (agent L's contract) that records requests and reports a passing build.</summary>
public sealed class FakeValidationRunner : IValidationRunner
{
    public List<ValidationRequest> Requests { get; } = [];

    public Task<ValidationResult> RunAsync(ValidationRequest request, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default)
    {
        Requests.Add(request);
        progress?.Report(new ValidationProgress(null, "Build: dotnet build"));
        return Task.FromResult(new ValidationResult { Status = ValidationStatus.Passed, BuildOnly = true, Target = request.Display });
    }

    public Task<ValidationResult> RunInWorkspaceAsync(IIsolatedWorkspace workspace, ValidationRunOptions? options = null, IProgress<ValidationProgress>? progress = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public ValidationPlan Preview(string folder, ValidationOverride? userOverride = null) => throw new NotSupportedException();
}

/// <summary>Executor that records calls and returns one step per planned file.</summary>
public sealed class FakeExecutor : ICodeTaskExecutor
{
    public List<string> Calls { get; } = [];

    public TaskCompletionSource? BlockStep { get; set; }

    public string Id => "fake";

    public string DisplayName => "Fake executor";

    public string Description => "Test double";

    public CodeTaskExecutorKind Kind => CodeTaskExecutorKind.MultiFileWriter;

    public CodeTaskExecutorAvailability GetAvailability(CodeTaskPacket packet) => new(true, "ok");

    public Task<CodeTaskPlan> PlanAsync(CodeTaskExecutionRequest request, string? feedback, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        Calls.Add($"plan:{feedback}");
        progress?.Report(new CodeTaskProgress("planning"));
        return Task.FromResult(new CodeTaskPlan("Two files",
        [
            new CodeTaskPlanStep("s1", "Edit OrderService", "Guard null customer", CodeTaskStepKind.EditFile, ["src/OrderService.cs"]),
            new CodeTaskPlanStep("s2", "Add test", "Unknown customer test", CodeTaskStepKind.WriteFile, ["tests/OrderServiceTests.cs"])
        ], []));
    }

    public async Task<CodeTaskStepResult> ExecuteStepAsync(CodeTaskStepContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        Calls.Add($"step:{context.Step.Id}:{context.Feedback}:{context.ApprovedResults.Count}");
        if (BlockStep is not null)
        {
            await BlockStep.Task.WaitAsync(ct);
        }

        return new CodeTaskStepResult(context.Step.Id, true, "done",
            [new CodeFileChange(context.Step.TargetFiles[0], CodeFileChangeKind.Modify, "a\nb\n", "a\nc\n")]);
    }

    public Task<CodeTaskApplyResult> ApplyAsync(CodeTaskApplyContext context, IProgress<CodeTaskProgress>? progress, CancellationToken ct)
    {
        Calls.Add($"apply:{context.ApprovedResults.Count}");
        return Task.FromResult(new CodeTaskApplyResult(true, "applied", context.ApprovedResults.SelectMany(r => r.Changes).Select(c => c.RelativePath).ToList()));
    }
}
