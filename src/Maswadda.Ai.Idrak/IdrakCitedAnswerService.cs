using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="ICitedAnswerPort"/> on Idrak's <see cref="Rag"/> pipeline, with the user's chat model behind the shared
/// readiness gate, persona, loop stop and script guard (<see cref="IdrakAiServiceBase"/>).
/// </summary>
public sealed class IdrakCitedAnswerService(IdrakAiContext ai) : IdrakAiServiceBase(ai), ICitedAnswerPort
{
    private const int ReplyTokens = 512;

    // Room for the pipeline's own prompt text, the question and the persona.
    private const int PromptReserve = 256;

    /// <inheritdoc />
    public Task<AiResult<string>> AnswerAsync(string question, IReadOnlyList<AnswerSource> sources, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || string.IsNullOrWhiteSpace(question))
        {
            return Task.FromResult(AiResult<string>.Fail("There is nothing to answer from."));
        }

        return RunAsync(AiFeatureId.Summarize, question, async run =>
        {
            RagAnswer answer = await AnswerAsync(this, run, question, sources, preview: null).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(answer.Text)
                ? AiResult<string>.Fail("The model returned an empty answer.")
                : AiResult<string>.Ok(answer.Text);
        }, ct);
    }

    /// <summary>
    /// Answers with the run's model, each source cut to its share of the context. <paramref name="preview"/> gets the answer so far.
    /// </summary>
    internal static async Task<RagAnswer> AnswerAsync(
        IdrakAiServiceBase owner, AiRun run, string question, IReadOnlyList<AnswerSource> sources, IProgress<string>? preview)
    {
        using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync().ConfigureAwait(false);
        run.Report(50, "Answering");
        int context = Math.Min(IdrakModelHost.ContextLength, lease.Model.MaxPositions);
        int share = (context - ReplyTokens - PromptReserve) / sources.Count;
        AnswerSource[] fitted = [.. sources.Select(s => s with { Text = IdrakChat.FitPrompt(lease.Model.CreateGenerator().Tokenizer, string.Empty, s.Text, share, 0) })];
        return await AskAsync(new GuardedChat(owner, lease, preview), question, fitted, run.Token).ConfigureAwait(false);
    }

    /// <summary>Asks <paramref name="model"/> through <see cref="Rag.For"/>; citation [n] is the n-th source.</summary>
    public static Task<RagAnswer> AskAsync(IChatModel model, string question, IReadOnlyList<AnswerSource> sources, CancellationToken ct) =>
        Rag.For(model)
            .Retrieve(new GivenSources(sources), sources.Count)
            .System("You are a concise, accurate assistant. Answer in the question's language (Arabic or English).")
            .Think(false)
            .Build()
            .AskAsync(question, ct);

    /// <summary>The sources the user chose, all of them in their order (so the numbers match the listed sources).</summary>
    private sealed class GivenSources(IReadOnlyList<AnswerSource> sources) : IRetriever
    {
        public ValueTask<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, int top, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<RetrievedChunk>>(
                [.. sources.Take(top).Select((s, i) => new RetrievedChunk(new Chunk(i, s.Label, 0, s.Text), 0, null, null))]);
    }

    /// <summary>The adapters' one chat path (<see cref="IdrakAiServiceBase.GenerateGuardedAsync"/>) as the pipeline's model.</summary>
    private sealed class GuardedChat(IdrakAiServiceBase owner, ModelLease<PretrainedModel> lease, IProgress<string>? preview) : IChatModel
    {
        public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string user = request.Messages[^1].Content;
            string reply = await owner.GenerateGuardedAsync(
                lease.Model, lease.Name, request.Messages[0].Content, user, user, expectedScript: null, ReplyTokens, 0.25f, cancellationToken, preview: preview).ConfigureAwait(false);
            yield return new ChatChunk(new ChatDelta(reply, string.Empty, []), Done: true, "stop", new ChatMessage("assistant", reply));
        }
    }
}
