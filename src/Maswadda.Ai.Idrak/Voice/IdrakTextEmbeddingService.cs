using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// The app's one <see cref="ITextEmbeddingPort"/>: sentence vectors from the user's local multilingual encoder (e.g.
/// paraphrase-multilingual-MiniLM-L12-v2), on the shared adapter base: the same readiness gate, model resolution and
/// leased encoder (<see cref="LeasingEmbedder"/>) as search by meaning. Used to compare a spoken answer with the expected
/// one (L4.13) and by the MCP <c>maswadda_model</c> "embed" mode.
/// </summary>
public sealed class IdrakTextEmbeddingService : IdrakAiServiceBase, ITextEmbeddingPort
{
    public IdrakTextEmbeddingService(IdrakAiContext ai)
        : base(ai)
    {
    }

    public async Task<AiResult<TextEmbeddings>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return AiResult<TextEmbeddings>.Ok(new TextEmbeddings([], string.Empty));
        }

        // The embedding slot is the one hybrid search uses; "ready with fallback" there means keyword-only, so no encoder.
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.HybridSearch);
        if (readiness.State != AiReadinessState.Ready || Ai.Readiness.ResolveModel(AiFeatureId.HybridSearch) is not { } model)
        {
            return NotReady<TextEmbeddings>(readiness);
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            List<string> inputs = texts.Select(t => string.IsNullOrWhiteSpace(t) ? " " : t.Trim()).ToList();
            float[][] vectors = await new LeasingEmbedder(Ai.Host, model.Path).EmbedAsync(inputs, ct).ConfigureAwait(false);
            return AiResult<TextEmbeddings>.Ok(new TextEmbeddings(vectors, model.Name));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InsufficientMemoryException or not OutOfMemoryException)
        {
            Logger.LogWarning(ex, "Embedding with {Model} failed.", model.Name);
            return AiResult<TextEmbeddings>.Fail($"Embedding failed: {IdrakErrors.Reason(ex)}");
        }
    }
}
