using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.AgenticCode;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.AgenticCode;

/// <summary>Lends the model for one turn: loads it, hands it to <paramref name="work"/> with its sampling, and gives it back.</summary>
/// <exception cref="CodeRunException">It could not be loaded or it failed.</exception>
public delegate Task CodeModelLoan(Func<IChatModel, GenerationOptions, Task> work, Action<string> status, CancellationToken ct);

/// <summary><see cref="ICodeModelWorkers"/> (C12): Idrak loads the model the user chose and runs its coding agent (<see cref="IdrakCodeWorker"/>).</summary>
public sealed class IdrakCodeModelWorkers(IdrakAiContext ai) : IdrakAiServiceBase(ai), ICodeModelWorkers
{
    /// <summary>As in our test of the models: with Idrak's 4,096 the instructions, the tools and one or two files fill the context.</summary>
    public const int Context = 8192;

    // What Idrak's own "agent" command starts from, as in the test; what the model recommends goes over it.
    private static readonly GenerationOptions Baseline = new() { Temperature = 0.6f, TopK = 20, TopP = 0.95f, RepeatPenalty = 1f };

    /// <inheritdoc />
    public ICodeWorker Create(string modelPath, string name) => new IdrakCodeWorker(name, (work, status, ct) => LendAsync(modelPath, work, status, ct));

    private async Task LendAsync(string modelPath, Func<IChatModel, GenerationOptions, Task> work, Action<string> status, CancellationToken ct)
    {
        if (IdrakChatCardService.IsGone(modelPath))
        {
            throw new CodeRunException("The model chosen for this card is not installed any more. Choose another one here, or download it in Settings → AI & Models.");
        }

        AiResult<bool> done = await RunAsync(AiFeatureId.AgenticCode, null, async run =>
        {
            await Ai.Host.UnloadForAsync(modelPath, Context, run.Token).ConfigureAwait(false);
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(modelPath, Context).ConfigureAwait(false);
            TextGenerator generator = lease.Model.CreateGenerator();
            using var watching = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
            Task watch = IdrakPadAgentService.WatchPreparingAsync(stage => { if (stage is not null) { status(stage); } }, watching.Token);
            try
            {
                run.Report(45, "Working on the job");
                GenerationOptions sampling = SamplingSettings.Resolve(Baseline with { NumCtx = Math.Min(Context, lease.Model.MaxPositions) }, null, lease.Model.RecommendedSampling).Options;
                await work(new ChatGenerator(generator, lease.Model.ChatTemplate ?? new ChatMLTemplate()), sampling).ConfigureAwait(false);
                return AiResult<bool>.Ok(true);
            }
            finally
            {
                await watching.CancelAsync().ConfigureAwait(false);
                await watch.ConfigureAwait(false);
                generator.ReleaseCache();
            }
        }, ct, hasOwnModel: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!done.IsSuccess)
        {
            throw new CodeRunException(done.Message!);
        }
    }
}
