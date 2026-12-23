using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Token budget for the token pill (L1.06): counted with the chat model's own tokenizer when one is installed (a
/// heuristic otherwise), against the context a generation really gets (the tier's context length, 2048 at Tiny, capped by
/// the model's maximum), not the model's advertised maximum.
/// </summary>
public sealed class IdrakTokenCounterService : ITokenCounterPort
{
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _host;
    private readonly ILogger<IdrakTokenCounterService> _logger;
    private readonly Lock _cacheLock = new();

    private string? _cachedModelPath;
    private IPretrainedTokenizer? _cachedTokenizer;
    private int _cachedModelMax = int.MaxValue;
    private string? _cachedModelName;

    public IdrakTokenCounterService(IdrakModelLocator modelLocator, IdrakModelHost host, ILogger<IdrakTokenCounterService> logger)
    {
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public TokenBudgetEstimate EstimateTokens(IReadOnlyList<string> texts)
    {
        (IPretrainedTokenizer? tokenizer, int modelMax, string? modelName) = ResolveTokenizer();
        int limit = Math.Min(_host.ContextLength, modelMax);
        if (texts is null || texts.Count == 0)
        {
            return new TokenBudgetEstimate(0, limit, tokenizer is not null, modelName);
        }

        if (tokenizer is null)
        {
            return TokenBudgetEstimator.Estimate(texts, limit, modelName);
        }

        try
        {
            int total = texts.Where(t => !string.IsNullOrWhiteSpace(t)).Sum(t => tokenizer.Encode(t).Count + 4);
            return new TokenBudgetEstimate(total, limit, IsExactTokenizer: true, modelName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Tokenizer encode failed; using the estimate.");
            return TokenBudgetEstimator.Estimate(texts, limit, modelName);
        }
    }

    private (IPretrainedTokenizer? Tokenizer, int ModelMax, string? ModelName) ResolveTokenizer()
    {
        DiscoveredIdrakModel? model = _modelLocator.FindChatModel();
        if (model is null)
        {
            return (null, int.MaxValue, null);
        }

        lock (_cacheLock)
        {
            if (string.Equals(_cachedModelPath, model.Path, StringComparison.OrdinalIgnoreCase))
            {
                return (_cachedTokenizer, _cachedModelMax, _cachedModelName);
            }

            _cachedModelPath = model.Path;
            _cachedModelName = model.Name;
            _cachedModelMax = ReadMaxPositions(model);
            _cachedTokenizer = null;
            if (!model.IsGguf && Directory.Exists(model.Path))
            {
                try
                {
                    IdrakPluginBootstrapper.EnsureRegistered(_logger);
                    _cachedTokenizer = PretrainedTokenizers.TryLoad(model.Path);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogDebug(ex, "Could not load the tokenizer of {Model}; using the estimate.", model.Path);
                }
            }

            return (_cachedTokenizer, _cachedModelMax, _cachedModelName);
        }
    }

    private static int ReadMaxPositions(DiscoveredIdrakModel model)
    {
        try
        {
            string config = Path.Combine(model.Path, "config.json");
            if (File.Exists(config) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config)) is System.Text.Json.Nodes.JsonObject json
                && ((int?)json["max_position_embeddings"] ?? (int?)json["n_positions"]) is int max and > 128)
            {
                return max;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            // Unreadable config: no cap from the model.
        }

        return int.MaxValue;
    }
}
