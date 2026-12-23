using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Models;
using Idrak.Text.Retrieval;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The ONE sentence-embedding path: leases the tier's encoder from <see cref="IdrakModelHost"/> for each call (released
/// afterwards, so the host's idle policy owns its lifetime) and returns unit-length mean-pooled vectors. Used by hybrid
/// search (L3.08) and by <see cref="Voice.IdrakTextEmbeddingService"/> (flashcard answers, the MCP model "embed" mode).
/// </summary>
internal sealed class LeasingEmbedder(IdrakModelHost host, string modelPath) : IEmbedder
{
    public async ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        using ModelLease<PretrainedEncoderModel> lease = await host.LeaseEncoderAsync(modelPath, cancellationToken).ConfigureAwait(false);
        PretrainedEncoderModel model = lease.Model;
        IPretrainedTokenizer tokenizer = model.Tokenizer ?? throw new InvalidOperationException($"{lease.Name} has no tokenizer.");
        int padId = tokenizer.IdOf("<pad>") ?? tokenizer.IdOf("[PAD]") ?? 0;
        var encoder = new TextEncoder(model.Encoder, tokenizer, Math.Min(256, model.Encoder.MaxPositions), padId) { SpecialTokens = true };
        return await Task.Run(() => encoder.Encode([.. texts]), cancellationToken).ConfigureAwait(false);
    }
}
