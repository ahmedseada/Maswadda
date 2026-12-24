using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Models;

namespace Maswadda.Ai.Idrak;

/// <summary>The adapters' one chat path (<see cref="IdrakAiServiceBase.GenerateGuardedAsync"/>) as the pipeline's model.</summary>
internal sealed class GuardedChat(IdrakAiServiceBase owner, ModelLease<PretrainedModel> lease, IProgress<string>? preview = null) : IChatModel
{
    public const int ReplyTokens = 512;

    public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string user = request.Messages[^1].Content;
        string reply = await owner.GenerateGuardedAsync(
            lease.Model, lease.Name, request.Messages[0].Content, user, user, expectedScript: null, ReplyTokens, 0.25f, cancellationToken, preview: preview).ConfigureAwait(false);
        yield return new ChatChunk(new ChatDelta(reply, string.Empty, []), Done: true, "stop", new ChatMessage("assistant", reply));
    }
}
