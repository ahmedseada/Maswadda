using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text.Retrieval;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// Sentence embeddings from the local multilingual encoder (paraphrase-multilingual-MiniLM-L12-v2 when installed), mean
/// pooled and unit length, through Idrak's <see cref="TextEncoder"/>. Used to compare a spoken answer with the expected
/// one (L4.13).
/// </summary>
// WAVE2-MERGE: E1's adapter base and model leases (IdrakModelHost.LeaseEncoderAsync) should own the encoder lifetime;
// fold this into the single embed port chosen on main (see ITextEmbeddingPort).
public sealed class IdrakTextEmbeddingService : ITextEmbeddingPort
{
    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakModelHost _host;
    private readonly ILogger<IdrakTextEmbeddingService> _logger;

    public IdrakTextEmbeddingService(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakModelHost host,
        ILogger<IdrakTextEmbeddingService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<AiResult<TextEmbeddings>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return AiResult<TextEmbeddings>.Ok(new TextEmbeddings([], string.Empty));
        }

        if (!_settings.Current.EnableAiFeatures)
        {
            return AiResult<TextEmbeddings>.NotConfigured("Idrak (AI features are off)");
        }

        DiscoveredIdrakModel? model = _locator.FindEmbeddingModel();
        if (model is null)
        {
            return AiResult<TextEmbeddings>.NotConfigured("Idrak (no local embedding model, e.g. paraphrase-multilingual-MiniLM-L12-v2)");
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            PretrainedEncoderModel encoderModel = await _host.GetOrLoadEncoderAsync(model.Path, ct).ConfigureAwait(false);
            if (encoderModel.Tokenizer is not IPretrainedTokenizer tokenizer)
            {
                return AiResult<TextEmbeddings>.Fail($"The embedding model {model.Name} has no usable tokenizer.");
            }

            int padId = tokenizer.IdOf("<pad>") ?? tokenizer.IdOf("[PAD]") ?? 0;
            int maxLength = Math.Min(128, encoderModel.Encoder.MaxPositions);
            var encoder = new TextEncoder(encoderModel.Encoder, tokenizer, maxLength, padId) { SpecialTokens = true };
            List<string> inputs = texts.Select(t => string.IsNullOrWhiteSpace(t) ? " " : t.Trim()).ToList();
            float[][] vectors = await Task.Run(async () => await encoder.EmbedAsync(inputs, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            return AiResult<TextEmbeddings>.Ok(new TextEmbeddings(vectors, model.Name));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Embedding with {Model} failed.", model.Name);
            return AiResult<TextEmbeddings>.Fail($"Embedding failed: {ex.Message}");
        }
    }
}
